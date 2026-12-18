using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalCharacterRenameState(uint PendingSource,long GrantedAt,long NextAllowedAt,long LastChangedAt)
{
    public static LocalCharacterRenameState Empty {get;}=new(0,0,0,0);
    public bool Pending=>PendingSource!=0;
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalCharacterRenameState? CharacterRename {get;init;}
}
public sealed record LocalCharacterRenameSource(LocalItemTemplate Template,bool PurchaseOnly);
public interface ILocalCharacterRenameCatalog
{
    LocalCharacterRenameSource? Source(uint id);
    LocalCashOffer? Purchase {get;}
}
public interface ILocalCharacterRenameStore
{
    ValueTask<IPreparedLocalEntryWrite> PrepareCharacterRenameAsync(LocalAccountSnapshot expected,LocalCharacterRenameCommand request,long now,CancellationToken token);
}
public sealed record LocalCharacterRenameActivateCommand(ushort Sequence,ushort SourceSlot):SessionCommand;
public sealed record LocalCharacterRenameCommand(ushort Sequence,byte DisplayIndex,string OldName,string NewName,byte Reason):SessionCommand;
public sealed record LocalCharacterRenameGrantPlan(ushort? SourceSlot,LocalCashBuyCommand? Purchase,long UsedAt,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalCharacterRenameCatalog Catalog);
public enum LocalCharacterRenameStatus { Activated,Changed,Rejected,NameTaken,LeaseLost,PersistenceFailure }
public sealed record LocalCharacterRenameOutcome(LocalCharacterRenameStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    string? Reason=null,bool Apply=false):IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalCharacterRenameReplay? Replay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]:Replay is null?(Assets is null?[Account]:[Account,Assets])
        :Assets is null?[Account,Replay]:[Account,Assets,Replay];
}
public static class LocalCharacterRenameRules
{
    public const uint BagSource=2660698,PurchaseSource=2682290,Commodity=100902;
    // PVF states days; UTC durations are the explicit local boundary policy.
    public const long CooldownSeconds=90L*86400,ReservationSeconds=180L*86400;
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static bool ValidNewName(string name)
    {try{return LocalEntryRules.ValidName(name)&&Encoding.GetByteCount(name)<=12;}catch(EncoderFallbackException){return false;}}
    public static LocalCharacterRenameState State(LocalCharacter character)
    {
        var state=character.Gameplay.CharacterRename??LocalCharacterRenameState.Empty;
        if(state.PendingSource is not (0 or BagSource or PurchaseSource)||state.GrantedAt<0||state.NextAllowedAt<0||state.LastChangedAt<0
            ||state.Pending!=(state.GrantedAt>0)||state.NextAllowedAt>253402300799L||state.LastChangedAt>253402300799L)
            throw new InvalidDataException("Saved character rename state is invalid");
        return state;
    }
    public static LocalCharacter Restore(LocalCharacter next,LocalCharacter before)=>next with
        {Gameplay=next.Gameplay with {CharacterRename=before.Gameplay.CharacterRename}};
    public static void RequireUnchanged(LocalCharacter before,LocalCharacter next)
    {_=State(before);_=State(next);if(before.Gameplay.CharacterRename!=next.Gameplay.CharacterRename)throw new InvalidDataException("Character rename entitlement requires its dedicated proof");}
    public static LocalCharacterRenameGrantPlan Grant(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort? sourceSlot,
        LocalCashBuyCommand? purchase,ILocalCharacterRenameCatalog catalog,long now)
    {
        LocalAssetsRules.Validate(before,account);LocalEquipmentCraftRules.RequireTown(account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected!;var state=State(character);
        if(now<=0||now>253402300799L-CooldownSeconds||state.Pending||now<state.NextAllowedAt||sourceSlot.HasValue==(purchase is not null))
            throw new InvalidDataException("Character rename is pending, cooling down or has an invalid source");
        uint id=purchase is null?BagSource:PurchaseSource;
        var source=catalog.Source(id)??throw new InvalidDataException("Character rename source is unavailable");
        if(source.Template.TemplateId!=id||source.PurchaseOnly!=(purchase is not null)||character.Level<source.Template.MinimumLevel
            ||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template) is {} end&&end<=now)
            throw new InvalidDataException("Character rename source qualification changed");
        LocalAssetsSnapshot next;
        if(purchase is not null)
        {
            var offer=catalog.Purchase??throw new InvalidDataException("Rename purchase quote is unavailable");
            var lines=purchase.Lines;
            if(purchase.Commodities.IsDefault||purchase.Commodities.Length!=1||purchase.Commodity!=Commodity||lines.Length!=1
                ||lines[0].Commodity!=Commodity||!lines[0].Ordinary||lines[0].CouponTemplate!=0||lines[0].CouponSlot!=0
                ||offer!=new LocalCashOffer(Commodity,PurchaseSource,1,8800))
                throw new InvalidDataException("Rename requires its verified single ordinary purchase without coupons or bonuses");
            next=LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:-checked((long)offer.Cera)));
        }
        else
        {
            var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==sourceSlot)
                ??throw new InvalidDataException("Character rename card is absent");
            if(row.InstanceId==Guid.Empty||!LocalItemRules.SameBoxSourceTemplate(row.Template,source.Template)||!LocalItemRules.OrdinaryNew(row)
                ||!LocalItemQuickSlots.OpenInventory(row,before)||row.Count==0||LocalFixedExpirationPolicy.IsExpired(row,now))
                throw new InvalidDataException("Character rename card identity, expiration or container changed");
            next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(row.InstanceId,1,row));
        }
        var changed=character with {Gameplay=character.Gameplay with {CharacterRename=state with {PendingSource=id,GrantedAt=now}}};
        return new(sourceSlot,purchase,now,changed,next,catalog);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacterRenameGrantPlan plan)
    {
        var expected=Grant(account,before,plan.SourceSlot,plan.Purchase,plan.Catalog,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Character rename plan changes unrelated facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,Restore(plan.Character,account.Selected!),plan.Assets);
    }
    public static LocalCharacter Complete(LocalAccountSnapshot account,LocalCharacterRenameCommand request,long now)
    {
        if(!LocalEntryRules.CanManageRoster(account)||request.DisplayIndex>=account.Characters.Length||request.Reason is not (1 or 2)
            ||!ValidNewName(request.NewName)||now<=0||now>253402300799L-ReservationSeconds)
            throw new InvalidDataException("Character rename requires a valid selector request");
        var character=account.Characters[request.DisplayIndex];var state=State(character);
        if(character.Name!=request.OldName||!state.Pending||now<state.NextAllowedAt||now<state.GrantedAt
            ||LocalEntryRules.NameKey(character.Name)==LocalEntryRules.NameKey(request.NewName))
            throw new InvalidDataException("Character rename pending identity or cooldown changed");
        return character with {Name=request.NewName,Revision=checked(character.Revision+1),Gameplay=character.Gameplay with
            {CharacterRename=state with {PendingSource=0,GrantedAt=0,LastChangedAt=now,
                NextAllowedAt=state.PendingSource==PurchaseSource?checked(now+CooldownSeconds):state.NextAllowedAt}}};
    }
}

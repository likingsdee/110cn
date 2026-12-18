using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public sealed record LocalPetRenameDefinition(LocalItemTemplate Source,byte MinimumPetLevel,uint CooldownMilliseconds);
public sealed record LocalPetRenameTarget(uint TemplateId,string ResourceHash,string DefaultName);
public interface ILocalPetRenameCatalog
{
    LocalPetRenameDefinition? GetCard(uint template);
    LocalPetRenameTarget? GetPet(uint template);
}
public sealed record LocalPetRenameCommand(ushort Sequence,ushort SourceSlot,byte Kind,string Name):SessionCommand;
public sealed record LocalPetRenamePlan(LocalPetRenameCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalPetRenameCatalog Catalog,LocalChannelTownScene? TownScene=null);
public enum LocalPetRenameStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPetRenameReplay(Guid Owner,long Epoch,int CharacterId,LocalPetRenameCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalPetRenameOutcome(LocalPetRenameStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalPetRenameReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalPetRenameStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalPetRenameRules
{
    public static void RequireName(string name)
    {
        // N101 has a 20-byte buffer, including its terminator. The client's UI
        // owns its additional word filter; this is the server's wire safety policy.
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))throw new InvalidDataException("Pet name is empty or contains control characters");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            if(Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(name)>19)
                throw new InvalidDataException("Pet name exceeds the native notification capacity");
        }
        catch(EncoderFallbackException){throw new InvalidDataException("Pet name is not encodable");}
    }
    public static LocalPetRenamePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetRenameCommand request,
        ILocalPetRenameCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Rename requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0||request.Kind!=7)
            throw new InvalidDataException("Rename requires a living town character and native creature action");
        RequireName(request.Name);
        // 039FFB50/03B20AD0 takes the card's owning inventory index. 04C44200
        // fixes list7; ACK consumer033B6F23 uses that list to debit the same slot.
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==LocalItemRules.PetConsumableLocation&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Rename card slot is empty");
        var definition=catalog.GetCard(source.Template.TemplateId)??throw new InvalidDataException("Rename card resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||!source.Template.PetConsumable||!LocalItemRules.Position(source,before)
            ||source.Count==0||source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
            ||LocalFixedExpirationPolicy.IsExpired(source,now/1000)
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job)
            ||definition.MinimumPetLevel is <1 or >100||definition.CooldownMilliseconds>int.MaxValue)
            throw new InvalidDataException("Rename card identity, lifetime or qualification changed");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var target=state.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26)
            ??throw new InvalidDataException("Rename requires an equipped pet");
        var petRule=catalog.GetPet(target.Template.TemplateId)??throw new InvalidDataException("Active pet resource is unavailable");
        if(target.Template.Kind!=LocalSpecialItemKind.Pet||target.Pet is not {} detail||target.Attributes.Locked||target.Attributes.Binding!=0
            ||LocalFixedExpirationPolicy.IsExpired(target,now/1000)
            ||target.Template.ResourceHash!=petRule.ResourceHash||target.Template.TemplateId!=petRule.TemplateId||detail.Level<definition.MinimumPetLevel)
            throw new InvalidDataException("Equipped pet identity, lifetime or qualification changed");
        string name=request.Name=="没有名字"?petRule.DefaultName:request.Name;RequireName(name);
        if(name==detail.Name)throw new InvalidDataException("Pet already has this name");
        string key=$"item:{source.Template.TemplateId}";var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0)||cooldowns.GetValueOrDefault(key)>now)
            throw new InvalidDataException("Rename card cooldown has not elapsed or is invalid");
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        var changed=target with {Pet=detail with {Name=name}};
        var nextCharacter=character with {Gameplay=character.Gameplay with {PotionCooldowns=cooldowns,SpecialAssets=state with
            {Items=state.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}}};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog,townScene);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetRenamePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Rename plan changes unrelated assets or pet identity");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets,townScene:plan.TownScene);
    }
}
public sealed class LocalPetRenameExecutor(ILocalAssetsStore store,ILocalPetRenameCatalog catalog,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPetRenameCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPetRenameStatus status,string? reason=null)=>new("LocalPetRename",new LocalPetRenameOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPetRenameStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))return Reject(LocalPetRenameStatus.Rejected,"Rename requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalPetRenameReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPetRenameStatus.Replay,"Rename already committed");
            var plan=LocalPetRenameRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),townScene);
            var write=await store.PreparePetRenameAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);var next=write.ProposedAccount;var saved=write.ProposedAssets;
                var success=new CommandEffect("LocalPetRename",new LocalPetRenameOutcome(LocalPetRenameStatus.Used,next,saved,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,saved.Revision,saved.AccountRevision)));
                return new("LocalPetRename",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalPetRenameStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPetRenameStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPetRenameStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPetRenameStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalPetRenameStatus.Rejected,"Rename values exceed supported bounds");}
    }
}

using System.Collections.Immutable;
namespace Serve100.Game;

public static class LocalHpMpRecoveryService
{
    public const byte Slot=4,PurchaseType=104;
    public const uint Commodity=100537,Template=2681929,Price=160;
    public const string SourceHash="1B416763E39EB77386A9ADB798C33A4482CB829FD0C22240DED7EA0246F6CF60";
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash)||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Recovery entitlement differs from its verified source");
        // Explicit shared90CN renewal policy; the client owns the HP threshold.
        var next=before with {Services=before.Services.With(Slot,checked(Math.Max(before.Services.Get(Slot),now.ToUnixTimeSeconds())+offer.Seconds))};
        LocalPremiumRules.Validate(next);return next;
    }
}
public sealed record LocalHpMpRecoveryCommand:SessionCommand
{
    public bool AllowCleared {get;init;}
}
public sealed record LocalHpMpRecoveryReceipt(Guid Owner,long Epoch,ushort Character,Guid Run):IModuleState
{
    public bool Current(LocalAccountSnapshot account,LocalDungeonState? run)=>run is not null&&run.Current(account)
        &&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready&&Run!=Guid.Empty&&Run==run.RunId
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected?.Id;
    public static byte Used(LocalAccountSnapshot account,LocalDungeonState? run,LocalHpMpRecoveryReceipt? receipt)
        =>receipt?.Current(account,run)==true?(byte)1:(byte)0;
}
public sealed record LocalHpMpRecoveryPlan(LocalDungeonState Run,DateTimeOffset At,LocalCharacter Character,LocalAssetsSnapshot Assets)
{
    public bool AllowCleared {get;init;}
}
public enum LocalHpMpRecoveryStatus { Recovered,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalHpMpRecoveryOutcome(LocalHpMpRecoveryStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalHpMpRecoveryReceipt? Receipt=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalHpMpRecoveryStatus.Recovered&&Assets is not null&&Receipt is not null?[Account,Assets,Receipt]:[];
}
public static class LocalHpMpRecoveryRules
{
    public static LocalHpMpRecoveryPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonState run,DateTimeOffset now,bool allowCleared=false)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Recovery needs a selected character");
        if(!before.Current(account)||!run.Current(account)
            ||account.Phase==LocalEntryPhase.Selected&&!run.CurrentSharedRoom(account)&&!run.Client110SpecialLobbyEntry
            ||run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||run.RunId==Guid.Empty
            ||run.Definition is not {Tournament:null}||run.Room is null||(!allowCleared&&run.DungeonCleared)||run.Death is not null
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||account.Premium.Services.Slot4<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Recovery report needs an active entitlement and a living ordinary dungeon owner");
        long hp=character.Stats.Get("hp_max"),mp=character.Stats.Get("mp_max");
        if(hp is <=0 or >uint.MaxValue||mp is <0 or >int.MaxValue)
            throw new InvalidDataException("Recovery maxima exceed the established health model");
        // The matched client already added one maximum HP and MP locally.
        // Ordinary damage is delegated, so saved HP is not the trigger sample.
        // Persist the final known maxima without applying another client effect.
        var next=character with {Gameplay=character.Gameplay with
            {Progression=character.Gameplay.Progression with {Hp=(uint)hp,Mp=(uint)mp}}};
        return new(run,now,next,before){AllowCleared=allowCleared};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalHpMpRecoveryPlan plan)
    {
        var expected=Plan(account,before,plan.Run,plan.At,plan.AllowCleared);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Recovery must preserve every fact except exact HP/MP maxima");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
    }
}
public sealed class LocalHpMpRecoveryExecutor(ILocalAssetsStore store,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalHpMpRecoveryCommand recoveryCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        CommandEffect Reject(LocalHpMpRecoveryStatus status,string? reason=null)=>new("LocalHpMpRecovery",new LocalHpMpRecoveryOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalHpMpRecoveryStatus.LeaseLost);
        if(run is null||context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account))return Reject(LocalHpMpRecoveryStatus.Rejected,"No ordinary dungeon owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var plan=LocalHpMpRecoveryRules.Plan(account,assets,run,(clock??(()=>DateTimeOffset.UtcNow))(),recoveryCommand.AllowCleared);
            if(context.Snapshot.Get<LocalHpMpRecoveryReceipt>()?.Current(account,run)==true)return Reject(LocalHpMpRecoveryStatus.Replay);
            var write=await store.PrepareHpMpRecoveryAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var saved=write.ProposedAccount;
                var success=new CommandEffect("LocalHpMpRecovery",new LocalHpMpRecoveryOutcome(LocalHpMpRecoveryStatus.Recovered,saved,write.ProposedAssets,
                    new(saved.OwnerGuid,saved.Epoch,saved.Selected!.Id,run.RunId)));
                return new("LocalHpMpRecovery",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalHpMpRecoveryStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalHpMpRecoveryStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalHpMpRecoveryStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalHpMpRecoveryStatus.Rejected,error.Message);}
    }
}

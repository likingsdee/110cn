using System.Collections.Immutable;
namespace Serve100.Game;

// Buff parameters and their application belong to the matched client. The
// server owns the purchased deadline and one character-day use per run.
public static class LocalSevenBuffService
{
    public const byte Slot=3,PurchaseType=103,DailyLimit=10;
    public const uint Commodity=100541,Template=2681933,Price=200;
    public const string SourceHash="398B331838EC18FD4E85A9412EA316C2EA1782CACD500D4B7C09AFF4DDAF066D";
    public static bool Matches(LocalCashOffer offer)=>offer.Commodity==Commodity&&offer.TemplateId==Template&&offer.Gold==0&&offer.Cera==Price
        &&offer.Premium==new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash);
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer!=new LocalPremiumOffer(PurchaseType,LocalPremiumRules.Duration,SourceHash)||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Seven-buff entitlement differs from its verified source");
        var next=before with {Services=before.Services.With(Slot,checked(Math.Max(before.Services.Get(Slot),now.ToUnixTimeSeconds())+offer.Seconds))};
        LocalPremiumRules.Validate(next);return next;
    }
}
public sealed record LocalSevenBuffCommand:SessionCommand;
public sealed record LocalSevenBuffReceipt(Guid Owner,long Epoch,ushort Character,Guid Run):IModuleState
{
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&Character==account.Selected?.Id&&Run==run.RunId;
}
public sealed record LocalSevenBuffPlan(LocalDungeonState Run,DateTimeOffset At,LocalCharacter Character,LocalAssetsSnapshot Assets);
public enum LocalSevenBuffStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalSevenBuffOutcome(LocalSevenBuffStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalSevenBuffReceipt? Receipt=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalSevenBuffStatus.Used&&Assets is not null&&Receipt is not null?[Account,Assets,Receipt]:[];
}
public static class LocalSevenBuffRules
{
    public static LocalSevenBuffPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonState run,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Seven buffs need a selected character");
        // Native scene2 ->3 reports before/around load confirmation. Both
        // states already have the server-qualified run, never a town selector.
        if(!before.Current(account)||!run.Current(account)
            ||account.Phase==LocalEntryPhase.Selected&&!run.CurrentSharedRoom(account)&&!run.Client110SpecialLobbyEntry&&run.WeiyangEntry is null
            ||run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||run.RunId==Guid.Empty
            ||run.Definition is not {Tournament:null}||run.Room is null||run.DungeonCleared
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Seven-buff use needs the current ordinary dungeon entry");
        var usage=LocalCharacterServiceRules.Consume(account,character,LocalSevenBuffService.Slot,LocalSevenBuffService.DailyLimit,now);
        return new(run,now,character with {Gameplay=character.Gameplay with {CharacterServices=usage}},before);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSevenBuffPlan plan)
    {
        var expected=Plan(account,before,plan.Run,plan.At);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Seven-buff use must change only its exact character-day counter");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalCharacterServiceRules.RestoreUsage(plan.Character,account.Selected!),plan.Assets);
    }
}
public sealed class LocalSevenBuffExecutor(ILocalAssetsStore store,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSevenBuffCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        CommandEffect Reject(LocalSevenBuffStatus status,string? reason=null)=>new("LocalSevenBuff",new LocalSevenBuffOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalSevenBuffStatus.LeaseLost);
        if(run is null||context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account))return Reject(LocalSevenBuffStatus.Rejected,"No ordinary dungeon owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalSevenBuffReceipt>()?.Current(account,run)==true)return Reject(LocalSevenBuffStatus.Replay);
            var plan=LocalSevenBuffRules.Plan(account,assets,run,(clock??(()=>DateTimeOffset.UtcNow))());
            var write=await store.PrepareSevenBuffAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var saved=write.ProposedAccount;
                var success=new CommandEffect("LocalSevenBuff",new LocalSevenBuffOutcome(LocalSevenBuffStatus.Used,saved,write.ProposedAssets,
                    new(saved.OwnerGuid,saved.Epoch,saved.Selected!.Id,run.RunId)));
                return new("LocalSevenBuff",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalSevenBuffStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalSevenBuffStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalSevenBuffStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalSevenBuffStatus.Rejected,error.Message);}
    }
}

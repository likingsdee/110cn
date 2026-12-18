using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidPreyReturnStatus {Returned,Replay,Rejected}
public sealed class LocalRaidPreyReturnOutcome:IModuleOutcome
{
    private LocalRaidPreyReturnOutcome(LocalRaidPreyReturnStatus result,LocalRevivalOutcome returned,
        LocalRaidExecutionState? execution,string? reason,ImmutableArray<IModuleState> changes,ImmutableArray<StageExecutionPlan> plans)
    {Result=result;Return=returned;Execution=execution;Reason=reason;StateChanges=changes;Plans=plans;}
    public LocalRaidPreyReturnStatus Result {get;}
    public LocalRevivalOutcome Return {get;}
    public LocalRaidExecutionState? Execution {get;}
    public string? Reason {get;}
    public ImmutableArray<StageExecutionPlan> Plans {get;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges {get;}
    internal static LocalRaidPreyReturnOutcome Rejected(LocalAccountSnapshot account,LocalAssetsSnapshot? assets,LocalDungeonState run,string reason)
        =>new(LocalRaidPreyReturnStatus.Rejected,new(LocalRevivalStatus.Rejected,account,assets,run,Reason:reason),null,reason,[],[]);
    internal static LocalRaidPreyReturnOutcome Replayed(LocalRevivalOutcome returned,LocalRaidExecutionState execution)
        =>new(LocalRaidPreyReturnStatus.Replay,returned,execution,null,[],[]);
    internal static LocalRaidPreyReturnOutcome Returned(LocalRevivalOutcome returned,LocalRaidExecutionState execution,
        LocalRaidDungeonState retired,LocalRaidPreyReturnRecovery recovery,ImmutableArray<StageExecutionPlan> plans)
        =>new(LocalRaidPreyReturnStatus.Returned,returned,execution,null,returned.StateChanges.AddRange(ImmutableArray.Create<IModuleState>(execution,retired,recovery)),plans);
}

/// <summary>Private-factory, same-owner recovery consistency data. It grants no
/// run, kill or phase authority. Its C35 marker is another immutable instance.</summary>
public sealed class LocalRaidPreyReturnRecovery:IModuleState
{
    public const string Policy="RestoreMaxHpMpNoExtraCostV1";
    private readonly Guid owner;
    private readonly long epoch,revision,selection,stageVersion;
    private readonly ushort character,partyIndex;
    private readonly byte group;
    private readonly Guid party;
    private readonly string lobbySource,resourceHash,layoutHash;
    private readonly LocalRaidDungeonState retired;
    private readonly LocalRaidRuntimeOrigin origin;
    private LocalRaidPreyReturnRecovery(LocalRaidOwnerWitness witness,LocalRaidRunWitness run,
        LocalRevivalOutcome returned,LocalRaidExecutionState execution,LocalRaidDungeonState retired,
        Guid evidence,Guid operation,string? clearReceiptHash,LocalTownPoint point)
    {
        owner=witness.Scope.Owner;epoch=witness.Scope.Epoch;character=witness.CharacterId;
        revision=returned.Account.Selected!.Revision;selection=witness.SelectionGeneration;Scope=witness.Scope;
        party=witness.PartyId;partyIndex=witness.PartyIndex;group=witness.GroupNumber;stageVersion=execution.Stage.Version;
        lobbySource=witness.Raid.SourceHash;resourceHash=run.SourceHash;layoutHash=run.LayoutHash;
        this.retired=retired;origin=witness.Execution.Origin!;RunId=run.RunId;EvidenceId=evidence;OperationId=operation;
        ClearReceiptHash=clearReceiptHash;Point=point;
    }
    private LocalRaidPreyReturnRecovery(LocalRaidPreyReturnRecovery previous,LocalTownPoint point)
    {
        owner=previous.owner;epoch=previous.epoch;character=previous.character;revision=previous.revision;
        selection=previous.selection;stageVersion=previous.stageVersion;party=previous.party;partyIndex=previous.partyIndex;group=previous.group;
        lobbySource=previous.lobbySource;resourceHash=previous.resourceHash;layoutHash=previous.layoutHash;
        retired=previous.retired;origin=previous.origin;Scope=previous.Scope;RunId=previous.RunId;
        EvidenceId=previous.EvidenceId;OperationId=previous.OperationId;ClearReceiptHash=previous.ClearReceiptHash;Point=point;PositionObserved=true;
    }
    public StageExecutionScope Scope {get;}
    public Guid RunId {get;}
    public Guid EvidenceId {get;}
    public Guid OperationId {get;}
    public string? ClearReceiptHash {get;}
    public bool PositionObserved {get;}
    public LocalTownPoint Point {get;}
    internal static LocalRaidPreyReturnRecovery Create(LocalRaidOwnerWitness owner,LocalRaidRunWitness run,
        LocalRevivalOutcome returned,LocalRaidExecutionState execution,LocalRaidDungeonState retired,
        Guid evidence,Guid operation,string? clearReceiptHash,LocalTownPoint point)
        =>new(owner,run,returned,execution,retired,evidence,operation,clearReceiptHash,point);
    internal LocalRaidPreyReturnRecovery Observe(LocalTownPoint point)=>new(this,point);
    internal bool Current(CommandContext context,bool pending)
    {
        var snapshot=context.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        var raid=snapshot.Get<LocalRaidState>();var execution=snapshot.Get<LocalRaidExecutionState>();var subparty=snapshot.Get<LocalRaidSubpartyState>();
        var recovery=snapshot.Get<LocalTownRecovery>();
        return snapshot.Active&&context.SessionId==owner&&account?.Selected is {} actor&&LocalEntryRules.Owns(account,owner)
            // Revision is a floor: the same live owner can legitimately accrue
            // Luck while waiting for C35. Fresh durable/stock equality is still
            // enforced at each recovery command; identity/generation is exact.
            &&account.Epoch==epoch&&account.Phase==LocalEntryPhase.TownReady&&actor.Id==character&&actor.Revision>=revision
            &&channel is {Ready:true,Position:{} point}&&LocalRaidLobbyRules.TryGetType(channel.Kind,out byte channelRaidType)&&channelRaidType==Scope.RaidType&&channel.SelectionGeneration==selection
            &&point.Town==Point.Town&&point.Area==Point.Area&&raid is not null&&raid.SourceHash==lobbySource
            &&!raid.Members.IsDefaultOrEmpty&&raid.Members.SequenceEqual(new[]{character})
            &&execution is not null&&execution.Current(account,channel,raid)&&execution.Stage.Scope==Scope&&execution.Stage.Version>=stageVersion
            &&ReferenceEquals(execution.Origin,origin)&&subparty is not null&&subparty.Current(account,channel,raid)
            &&subparty.PartyId==party&&subparty.Index==partyIndex&&subparty.GroupNumber==group
            &&ReferenceEquals(snapshot.Get<LocalDungeonState>(),LocalDungeonState.Empty)
            &&ReferenceEquals(snapshot.Get<LocalRaidDungeonState>(),retired)&&retired.Scope==Scope&&retired.RunId==Guid.Empty
            &&!retired.Entered&&retired.CommittedEntry is null&&retired.SourceHash==resourceHash&&retired.LayoutHash==layoutHash
            &&(pending?recovery is not null&&recovery.Current(account)&&recovery.RunId==RunId:recovery?.Current(account)!=true);
    }
    public static bool TryReturnedPoint(Guid owner,SessionSnapshot snapshot,out LocalTownPoint point)
    {
        var proof=snapshot.Get<LocalRaidPreyReturnRecovery>();point=proof?.Point??new(0,0,0,0,0);
        return proof is not null&&proof.Current(new(owner,snapshot),true);
    }
    public static bool TryRestoredPoint(Guid owner,SessionSnapshot snapshot,LocalTownRecoveryOutcome restored,out LocalTownPoint point)
    {
        var proof=snapshot.Get<LocalRaidPreyReturnRecovery>();point=proof?.Point??new(0,0,0,0,0);
        return restored.Restored&&proof is {PositionObserved:true}&&ReferenceEquals(restored.Account,snapshot.Get<LocalAccountSnapshot>())
            &&ReferenceEquals(restored.Assets,snapshot.Get<LocalAssetsSnapshot>())&&proof.Current(new(owner,snapshot),false);
    }
}

/// <summary>Actual same-owner explicit return and native position barrier. This
/// does not consume KICK or invent a failure/clear fact from reported HP.</summary>
public sealed class LocalRaidPreyReturnExecutor(ILocalEntryStore entries,ILocalAssetsStore assets,
    ILocalRaidStageCatalog stages,ILocalRaidDungeonCatalog dungeons,ICommandExecutor inner,ILocalTownRoutes routes,TimeProvider? time=null,SirocoBossFormSourceBindings? sirocoForms=null):ICommandExecutor
{
    private readonly TimeProvider clock=time??TimeProvider.System;
    private async Task<LocalAccountSnapshot> FreshAccount(CommandContext context,LocalAccountSnapshot account,CancellationToken token)
    {
        var durable=await entries.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(!LocalEntryRules.Owns(account,context.SessionId)||!LocalEntryRules.Owns(durable,context.SessionId)
            ||durable.Epoch!=account.Epoch||durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        return durable;
    }
    private async Task FreshRecoveryStock(LocalAccountSnapshot account,LocalAssetsSnapshot? cached,CancellationToken token)
    {
        var stock=await assets.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        if(stock is null||!stock.Current(account)||cached is null||!cached.Current(account)||!LocalItemRules.SameAssets(cached,stock))
            throw new LocalEntryLeaseException();
        LocalAssetsRules.Validate(stock,account);
    }
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var snapshot=context.Snapshot;var channel=snapshot.Get<LocalChannelState>();
        if(channel is null||!LocalRaidLobbyRules.TryGetType(channel.Kind,out byte type))return await inner.ExecuteAsync(command,context,token);
        var account=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;var cached=snapshot.Get<LocalAssetsSnapshot>();
        var pending=snapshot.Get<LocalTownRecovery>();var proof=snapshot.Get<LocalRaidPreyReturnRecovery>();
        CommandEffect Reject(string reason)=>new("LocalRaidPreyReturn",LocalRaidPreyReturnOutcome.Rejected(account,cached,run,reason));
        if(command is LocalPositionCommand position&&pending?.Current(account)==true)
        {
            if(proof is null||!proof.Current(context,true)||!LocalEntryRules.ValidPosition(position))
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account));
            await FreshAccount(context,account,token);
            await FreshRecoveryStock(account,cached,token);
            var point=proof.Point with {X=position.X,Y=position.Y};
            if(!routes.AllowsPosition(account.Selected!,point))return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Invalid,account));
            return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,account)
                {Channel=channel with {Position=point},RaidReturnRecovery=proof.Observe(point)});
        }
        if(command is LocalTownRecoveryConfirmedCommand&&pending?.Current(account)==true)
        {
            if(proof is not {PositionObserved:true}||!proof.Current(context,true))
                return new("LocalTownRecovery",new LocalTownRecoveryOutcome(account,null,false));
            await FreshAccount(context,account,token);
            await FreshRecoveryStock(account,cached,token);
            return await inner.ExecuteAsync(command,context,token);
        }
        // A real expiry route needs its own run/cycle/Due qualification and
        // source policy. Explicit C42 alone is implemented here; never delegate
        // a Prey auto-return that would strand its active domain run.
        if(command is LocalDeathExpiryCommand)return Reject("Prey failure return requires a qualified expiry consumer; explicit C42 is supported");
        if(command is not LocalDungeonReturnCommand returnedCommand)return await inner.ExecuteAsync(command,context,token);
        if(returnedCommand.Expired)return Reject("Expired flag alone does not qualify an actual Prey failure return");
        await FreshAccount(context,account,token);
        var stock=await assets.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        if(!stock.Current(account))throw new LocalEntryLeaseException();
        if(cached is null||!cached.Current(account)||!LocalItemRules.SameAssets(cached,stock))return Reject("Current cached/fresh return assets differ");
        if(pending?.Current(account)==true&&ReferenceEquals(run,LocalDungeonState.Empty))
        {
            if(proof is null||!proof.Current(context,true))return Reject("Pending Prey return lost its exact recovery proof");
            var replay=await inner.ExecuteAsync(command,context,token);
            if(replay.Prepared is not null){replay.Prepared.Dispose();return Reject("A pending return replay cannot prepare again");}
            return replay.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned,Apply:false} done
                ?new("LocalRaidPreyReturn",LocalRaidPreyReturnOutcome.Replayed(done,snapshot.Get<LocalRaidExecutionState>()!))
                :Reject("Pending return did not replay its committed teardown");
        }
        try
        {
            if(!stages.TryGetOrdinary(type,out var program)||snapshot.Get<LocalRaidDungeonState>() is not {} binding
                ||!dungeons.TryGetOrdinary(type,binding.Scope.StageIndex,binding.Dungeon,out var prepared))return Reject("No current prepared raid source/run");
            var owner=LocalRaidOwnerWitness.Capture(context,program,token);var witness=owner.CaptureRun(context,prepared,LocalDungeonPhase.Ready,token);
            var origin=owner.Execution.Origin!;long now=clock.GetTimestamp();var utc=clock.GetUtcNow();
            if(origin.TimestampFrequency is <1 or >1_000_000_000||origin.TimestampFrequency!=clock.TimestampFrequency
                ||now<origin.StartedAtTick||now<owner.Execution.Stage.ClockTick||utc.Offset!=TimeSpan.Zero||utc<origin.StartedAtUtc)
                return Reject("Return needs the unchanged paired current owner clock");
            if(channel!.Position is not {} point||point.Town!=(type==3?59:type==6?83:98)||(type==3?point.Area is not (2 or 3 or 4 or 5):point.Area is not (2 or 3))||!routes.AllowsPosition(account.Selected!,point))
                return Reject("Return needs its actual prepared raid point");
            var terminal=LocalRaidPreyReturnPlanning.Prepare(context,program,prepared,owner,witness,stock,now,utc,token,sirocoForms);
            var innerEffect=await inner.ExecuteAsync(command,context,token);
            if(innerEffect.Prepared is not {} transaction)return Reject("Ready return did not prepare its actual gameplay write");
            try
            {
                owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);
                if(innerEffect.Prepared.Success.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned,Apply:true,Assets:{} nextAssets,Recovery:{} recovery} returned
                    ||!ReferenceEquals(returned.Run,LocalDungeonState.Empty)||returned.CancelledSelector||returned.Oculus is not null
                    ||returned.Account.Selected is not {} actor||actor.Id!=owner.CharacterId||(actor.Revision!=owner.CharacterRevision&&actor.Revision!=checked(owner.CharacterRevision+1))
                    ||!nextAssets.Current(returned.Account)||!LocalItemRules.SameAssets(stock,nextAssets)
                    ||actor.Gameplay.Progression.Hp!=checked((uint)actor.Stats.Get("hp_max"))||actor.Gameplay.Progression.Mp!=checked((uint)actor.Stats.Get("mp_max"))
                    ||!recovery.Current(returned.Account)||recovery.RunId!=witness.RunId)
                    throw new InvalidDataException("Inner return differs from RestoreMaxHpMpNoExtraCostV1");
                if(!terminal.Execution.Current(returned.Account,channel,owner.Raid))throw new InvalidDataException("Return proposal lost its actual committed stage owner");
                var retired=binding with {RunId=Guid.Empty,Entered=false,CommittedEntry=null,StageVersion=terminal.Execution.Stage.Version};
                var recoveryProof=LocalRaidPreyReturnRecovery.Create(owner,witness,returned,terminal.Execution,retired,terminal.EvidenceId,terminal.OperationId,terminal.ClearReceiptHash,point);
                var success=new CommandEffect("LocalRaidPreyReturn",LocalRaidPreyReturnOutcome.Returned(returned,terminal.Execution,retired,recoveryProof,terminal.Plans));
                token.ThrowIfCancellationRequested();
                return new("LocalRaidPreyReturn",Prepared:new Joined(transaction,success,Reject("Return commit rolled back")));
            }
            catch{transaction.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(StageRuntimeException error){return Reject(error.Message);}
        catch(PreyAreaSpawnException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Return preparation rolled back");}
    }
    private sealed class Joined(IPreparedCommandEffect inner,CommandEffect success,CommandEffect rolledBack):IPreparedCommandEffect
    {public CommandEffect Success {get;}=success;public CommandEffect? Commit()=>inner.Commit() is null?null:rolledBack;public void Dispose()=>inner.Dispose();}
}

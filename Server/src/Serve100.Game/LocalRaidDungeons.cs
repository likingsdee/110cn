using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalRaidRuntimeOrigin(long TimestampFrequency,long StartedAtTick,DateTimeOffset StartedAtUtc,ulong OwnerSeed);
public sealed record LocalRaidDungeonState(StageExecutionScope Scope,long SelectionGeneration,Guid PartyId,ushort PartyIndex,
    byte GroupNumber,uint Dungeon,Guid RunId,long StageVersion,string SourceHash,string LayoutHash,bool Entered=false) : IModuleState
{
    public LocalRewardReceipt? CommittedEntry {get;init;}
    public LocalRewardReceipt? CommittedClear {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid,
        LocalRaidExecutionState execution,LocalRaidSubpartyState party)
        =>execution.Current(account,channel,raid)&&Scope==execution.Stage.Scope&&SelectionGeneration==channel.SelectionGeneration
        &&party.Current(account,channel,raid)&&PartyId==party.PartyId&&PartyIndex==party.Index&&GroupNumber==party.GroupNumber
        &&RunId!=Guid.Empty&&RunId!=raid.RaidId&&RunId!=party.PartyId&&StageVersion<=execution.Stage.Version;
}
public sealed record LocalRaidDungeonEntryProof(string Policy,string Account,StageExecutionScope Scope,ushort CharacterId,
    long SelectionGeneration,Guid PartyId,ushort PartyIndex,Guid RunId,uint Dungeon,string SourceHash,string LayoutHash,
    byte Difficulty,ushort ActorFirst,uint Seed,long EnteredAtTick,DateTimeOffset EnteredAtUtc);

/// <summary>Admission of an already committed raid stage into the existing
/// dungeon owner. No alternate actor, store, ordinary selector or reward path.</summary>
public sealed class LocalRaidDungeonExecutor(ILocalEntryStore entries,ILocalAssetsStore assets,
    ILocalRaidLobbyCatalog lobbies,ILocalRaidStageCatalog stages,ILocalRaidDungeonCatalog dungeons,ICommandExecutor inner,
    TimeProvider? time=null,SirocoBossFormSourceBindings? sirocoForms=null) : ICommandExecutor
{
    private readonly TimeProvider clock=time??TimeProvider.System;
    public static int Gate(byte type)=>type is 0 or 1 or 2 or 3 or 6 or 7?-3100-type:throw new InvalidDataException("Unknown raid type");
    internal static bool IsRaidGate(int gate)=>gate is -3100 or -3101 or -3102 or -3103 or -3106 or -3107;
    public static string EntryKey(Guid run)=>"raid-dungeon-entry:v1:"+run.ToString("N");
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(command is not (LocalDungeonSelectCommand or LocalDungeonEnterCommand)||channel is null||!LocalRaidLobbyRules.TryGetType(channel.Kind,out _))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await entries.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
        var raid=context.Snapshot.Get<LocalRaidState>();var execution=context.Snapshot.Get<LocalRaidExecutionState>();
        var party=context.Snapshot.Get<LocalRaidSubpartyState>();var binding=context.Snapshot.Get<LocalRaidDungeonState>();
        if(account.Selected is not {} actor||account.Phase!=LocalEntryPhase.TownReady||actor.Gameplay.Progression.Hp==0
            ||raid is null||execution is null||party is null||!execution.Current(account,channel,raid)||!party.Current(account,channel,raid)
            ||raid.Mode!=LocalRaidMode.Normal||raid.Members.Length!=1||raid.Members[0]!=actor.Id||party.CharacterId!=actor.Id
            ||execution.Origin is not {} origin||origin.TimestampFrequency!=clock.TimestampFrequency
            ||LocalRaidLobbyRules.ForChannel(lobbies,channel.Kind) is not {} lobby||lobby.SourceHash!=raid.SourceHash||!LocalRaidLobbyRules.Eligible(actor,lobby,channel.RelaxedClient110Admission)
            ||channel.Position is not {} position||position.Town!=lobby.WaitingPoint.Town||(lobby.PreyDeck is not null?position.Area is not (2 or 3 or 4 or 5)
                :raid.RaidType==1?position.Area is not (3 or 4):raid.RaidType==2?position.Area is <2 or >43:position.Area is not (2 or 3))
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account)
            ||!stages.TryGetOrdinary(raid.RaidType,out var program)||StageRuntimeKernel.SourceIdentity(program)!=execution.Stage.Scope.SourceIdentity)
            return Reject("Raid entry requires its current committed stage, actual party, living actor and unchanged source/clock");
        uint id=command is LocalDungeonSelectCommand select?select.Target:((LocalDungeonEnterCommand)command).Dungeon;
        var phase=program.Stages.SingleOrDefault(s=>s.WireIndex==execution.Stage.Scope.StageIndex);
        if(phase is null)return Reject("Raid stage is no longer declared by its source");
        var declaration=phase.Dungeons.SingleOrDefault(d=>(uint)d.Id.Value==id);
        if(declaration is null||declaration.PartyMax<1||!dungeons.TryGetOrdinary(raid.RaidType,phase.WireIndex,id,out var prepared)
            ||prepared.RaidType!=raid.RaidType||prepared.StageIndex!=phase.WireIndex||prepared.Dungeon!=id
            ||prepared.Layout.Id!=id||prepared.Layout.MinimumLevel>actor.Level||prepared.Layout.UsesOrdinaryRewards
            ||prepared.Layout.UsesOrdinaryMonsterDrops||prepared.Layout.EntryFatigueCost!=0||prepared.Layout.RoomFatigueCost!=0)
            return Reject("Raid entry requires its exact dedicated prepared dungeon and disabled ordinary costs/rewards");
        bool own=binding?.Current(account,channel,raid,execution,party)==true;
        if(command is LocalDungeonSelectCommand)
        {
            if(execution.Stage.Cleared||(!execution.Stage.Dungeons.TryGetValue(declaration.Id,out var state)||state!=StageDungeonState.Open))
                return Reject("Raid target is not open in the current stage");
            if(run.Phase!=LocalDungeonPhase.Idle)
                return own&&!binding!.Entered&&binding.Dungeon==id
                    &&run.Current(account)&&run.Phase==LocalDungeonPhase.Selecting&&run.RunId==binding.RunId&&run.Definition==prepared.Layout
                    &&binding.SourceHash==prepared.SourceHash&&binding.LayoutHash==prepared.Layout.ResourceHash
                    ?new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,run))
                    :Reject("Another selector or dungeon attempt is current");
            var granted=new LocalRaidDungeonState(execution.Stage.Scope,channel.SelectionGeneration,party.PartyId,party.Index,
                party.GroupNumber,id,Guid.NewGuid(),execution.Stage.Version,prepared.SourceHash,prepared.Layout.ResourceHash);
            var selector=new LocalDungeonState(context.SessionId,account.Epoch,actor.Id,LocalDungeonPhase.Selecting,Gate(raid.RaidType),[id],prepared.Layout)
                {RunId=granted.RunId,PartyMemberCount=1};
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,account,selector,true){RaidDungeon=granted});
        }
        var enter=(LocalDungeonEnterCommand)command;
        if(!own||binding!.Dungeon!=id||run.RunId!=binding.RunId||!run.Current(account)||run.Gate!=Gate(raid.RaidType)
            ||!run.Permissions.AsSpan().SequenceEqual(new[]{id})||run.Definition!=prepared.Layout
            ||binding.SourceHash!=prepared.SourceHash||binding.LayoutHash!=prepared.Layout.ResourceHash
            ||!enter.NormalOptions||enter.TrainingOptions||enter.QuestHint!=0||enter.Difficulty!=prepared.Layout.Difficulty
            ||enter.ChallengeStage!=prepared.Layout.ChallengeStage)
            return Reject("Raid enter requires its exact selector, run identity, prepared layout and options");
        var stock=await assets.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        if(!stock.Current(account))throw new LocalEntryLeaseException();
        if(binding.Entered&&run.Phase==LocalDungeonPhase.Loading)
        {
            string key=EntryKey(run.RunId);
            if(!stock.Receipts.TryGetValue(key,out var saved)||saved.Key!=key||saved.Revision<=0||saved.Revision>stock.Revision
                ||saved.Result!="raid-dungeon-entered"||saved.Input.Length>8192||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty
                ||binding.CommittedEntry is not {} expected||!LocalItemRules.SameReceipt(saved,expected))
                return Reject("Raid entry replay lacks its exact committed debit-free run receipt");
            LocalRaidDungeonEntryProof? proof;
            try{proof=JsonSerializer.Deserialize<LocalRaidDungeonEntryProof>(saved.Input);}
            catch(JsonException){return Reject("Raid entry receipt JSON is invalid");}
            if(proof is null||proof.Policy!="RaidDedicatedAttemptV1"||JsonSerializer.Serialize(proof)!=saved.Input
                ||proof.Scope!=binding.Scope||proof.RunId!=run.RunId||proof.PartyId!=party.PartyId||proof.PartyIndex!=party.Index
                ||proof.SelectionGeneration!=channel.SelectionGeneration||proof.CharacterId!=actor.Id||proof.Dungeon!=id
                ||proof.LayoutHash!=prepared.Layout.ResourceHash||proof.SourceHash!=prepared.SourceHash||proof.Difficulty!=enter.Difficulty
                ||proof.ActorFirst!=run.ActorFirst||proof.Seed!=run.Seed||proof.Account!=account.Account
                ||proof.EnteredAtTick!=run.StartedAtTimestamp||proof.EnteredAtTick<origin.StartedAtTick||proof.EnteredAtUtc<origin.StartedAtUtc)
                return Reject("Raid entry replay receipt differs from the committed run");
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.EntryReplay,account,run));
        }
        if(binding.Entered||run.Phase!=LocalDungeonPhase.Selecting||execution.Stage.Cleared
            ||(!execution.Stage.Dungeons.TryGetValue(declaration.Id,out var open)||open!=StageDungeonState.Open)||stock.Receipts.ContainsKey(EntryKey(run.RunId)))
            return Reject("Raid selection became stale or already entered");
        try
        {
            long now=clock.GetTimestamp();var utc=clock.GetUtcNow();
            // Only the clock owner can drain timers/deferred changes. Entered
            // facts must not advance the clock past a pending close/phase end.
            if(now<origin.StartedAtTick||utc<origin.StartedAtUtc
                ||execution.Stage.Timers.Values.Any(t=>t.DueTick<=now)||execution.Stage.DeferredStates.Any(d=>d.DueTick<=now))
                return Reject("Raid clock has pending due work; its owner must process it before admission");
            var evidence=Guid.NewGuid();
            var observed=raid.RaidType==3?LocalRaidPreyEntryObservation.Prepare(context,program,prepared,durable,stock,
                evidence,Guid.NewGuid(),now,utc.ToUnixTimeSeconds(),token):null;
            var beforeMechanics=observed?.Mechanics??execution.Mechanics;
            var allocation=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,prepared.Layout);
            uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var started=run with {Phase=LocalDungeonPhase.Loading,ActorFirst=allocation.First,Seed=seed,RewardLevel=actor.Level,
                StartedAtTimestamp=now,Room=prepared.Layout.Start,RequestedDungeon=id,
                Visited=ImmutableHashSet.Create((prepared.Layout.Start.X,prepared.Layout.Start.Y))};
            var occupancy=raid.RaidType==6&&execution.Stage.Scope.StageIndex==0&&LocalRaidSirocoOccupancyDefinition.Requires(program)?LocalRaidSirocoOccupancy.CaptureCurrent(context,program,prepared,token):null;
            if(occupancy is not null)
            {
                var actual=LocalRaidOwnerWitness.Capture(context,program,token).CaptureRun(context,prepared,LocalDungeonPhase.Selecting,token);
                occupancy=occupancy.ProposeEntered(actual,started,allocation.Next,token);
            }
            var planner=new LocalRaidMechanicsPlanner(program,execution.Stage,beforeMechanics,evidence,origin.TimestampFrequency,utc.ToUnixTimeSeconds(),raid.RaidType==6?sirocoForms:null,occupancy);
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,origin.TimestampFrequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var planned=new StageRuntimeKernel().Plan(program,execution.Stage,new(execution.Stage.Scope,execution.Stage.Version,now,planner.EvidenceId,
                new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,declaration.Id)),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(planned,dependencies,token);
            if(planned.After.Cleared)return Reject("Raid phase completed while processing entry");
            var proof=new LocalRaidDungeonEntryProof("RaidDedicatedAttemptV1",account.Account,execution.Stage.Scope,actor.Id,
                channel.SelectionGeneration,party.PartyId,party.Index,run.RunId,id,prepared.SourceHash,prepared.Layout.ResourceHash,
                enter.Difficulty,allocation.First,seed,now,utc);
            var nextAssets=LocalAssetMutations.PlanChange(account,stock,[],[],new(),new(EntryKey(run.RunId),JsonSerializer.Serialize(proof),"raid-dungeon-entered"));
            observed?.Revalidate(context,program,prepared,durable,stock,token);
            var write=await assets.PrepareGameplayChangeAsync(account,stock,actor,nextAssets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,stock,actor,nextAssets);
                var nextExecution=execution with {Stage=planned.After,Mechanics=mechanics};
                if(!nextExecution.Current(write.ProposedAccount,channel,raid))throw new InvalidDataException("Prepared raid entry lost its stage owner");
                var nextBinding=binding with {Entered=true,StageVersion=planned.After.Version,CommittedEntry=write.ProposedAssets.Receipts[EntryKey(run.RunId)]};
                var success=new CommandEffect("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,write.ProposedAccount,started,true)
                    {Assets=write.ProposedAssets,ActorSpace=allocation.Next,RaidDungeon=nextBinding,RaidExecution=nextExecution,RaidPlans=[planned]});
                return new("LocalDungeon",Prepared:new Prepared(write,success,Reject("Raid dungeon entry commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(StageRuntimeException error){return Reject(error.Message);}
        catch(LocalEntryPersistenceException){return Reject("Raid dungeon entry preparation rolled back");}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect rolledBack) : IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return rolledBack;}}
        public void Dispose()=>write.Dispose();
    }
}

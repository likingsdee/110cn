using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalArcadeCreateCommand(byte Difficulty,bool Supported,ImmutableArray<byte> Body) : SessionCommand
{public byte Kind {get;init;}=3;}
public sealed record LocalArcadeLeaveCommand(byte Seat,byte State) : SessionCommand;
public sealed record LocalArcadeRoundCommand(byte Phase,uint Opponent,byte TotalRounds,byte Round,uint Elapsed,
    byte Opaque,bool Won,ushort AttackMetric,uint Metric) : SessionCommand;
public enum LocalArcadeStatus { Created,CreateReplay,RoundStarted,RoundFinished,Completed,ReportReplay,Left,LeaveReplay,Rejected }
public sealed record LocalArcadeState(Guid Owner,long Epoch,ushort CharacterId,ushort RoomId,ushort Map,
    LocalArcadeDefinition Definition,ImmutableArray<byte> CreateBody,int CompletedRounds=0,
    LocalArcadeRoundCommand? Start=null,LocalArcadeRoundCommand? LastCompletion=null,bool Closed=false) : IModuleState
{
    // C50 kind1 selects practice; N41 mode6 selects its native combination UI.
    // The request kind and room mode are different native enums.
    public const byte ArcadeMode=10,PracticeMode=6;
    public byte Mode {get;init;}=ArcadeMode;
    public byte PracticeIndex {get;init;}
    public ushort TrainingQuestId {get;init;}
    public string TrainingObjectiveHash {get;init;}=string.Empty;
    public string TrainingAcceptanceKey {get;init;}=string.Empty;
    public byte TrainingStage {get;init;}
    // For Arcade this requires every admitted round to have a matching win.
    // Practice uses a separately admitted local-client callback qualification.
    public bool TrainingQualified {get;init;}
    public int RevivesUsed {get;init;}
    public static LocalArcadeState Empty { get; }=new(Guid.Empty,0,0,0,0,new(0,0,0,ImmutableHashSet<uint>.Empty,string.Empty),[],Closed:true);
    public bool Finished=>Mode==ArcadeMode&&Start is null && (CompletedRounds==Definition.Rounds || LastCompletion is {Won:false});
    public bool BelongsTo(LocalAccountSnapshot account)=>Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==account.Selected?.Id;
    public bool QualifiesTraining(LocalAccountSnapshot account,ushort questId,string objectiveHash,byte stage,string acceptanceKey)=>
        BelongsTo(account)&&TrainingQualified&&TrainingQuestId==questId&&questId!=0
        &&TrainingObjectiveHash==objectiveHash&&TrainingStage==stage
        &&acceptanceKey.Length>0&&TrainingAcceptanceKey==acceptanceKey
        &&(stage==1?Mode==PracticeMode&&(questId==2672&&PracticeIndex==12||questId==2674&&PracticeIndex==13)
            :Mode==ArcadeMode&&PracticeIndex==0);
}
public sealed record LocalArcadeOutcome(LocalArcadeStatus Result,LocalAccountSnapshot Account,LocalArcadeState? Run,
    bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalArcadeState? ReplacedRoom { get; init; }
    public LocalTownPoint? ReturnPosition {get;init;}
    string IModuleOutcome.Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply && Run is {} run?[run]:[];
}

/// <summary>One transient, reward-free Arcade run under the existing local owner.
/// Combat and APC actions use the explicitly enabled local client delegation policy.</summary>
public sealed class LocalArcadeExecutor(ILocalEntryStore store,ILocalArcadeCatalog catalog,ICommandExecutor inner,
    bool delegatedCombat,ILocalQuestCatalog? quests=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalArcadeCreateCommand or LocalArcadeLeaveCommand or LocalArcadeRoundCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalArcadeState>();
        CommandEffect Result(LocalArcadeStatus result,LocalArcadeState? next=null,bool apply=false,string? reason=null,LocalArcadeState? replaced=null)=>
            new("LocalArcade",new LocalArcadeOutcome(result,account,next??run,apply,reason){ReplacedRoom=replaced,
                ReturnPosition=result is LocalArcadeStatus.Left or LocalArcadeStatus.LeaveReplay
                    ?context.Snapshot.Get<LocalChannelState>()?.Position:null});
        CommandEffect Reject(string reason)=>Result(LocalArcadeStatus.Rejected,reason:reason);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var current=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        token.ThrowIfCancellationRequested();
        var channel=context.Snapshot.Get<LocalChannelState>();
        bool practiceLobby=channel is {Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel,
            Ready:true,Position:{Town:10,Area:0}};
        bool arcadeEntrance=channel is {Kind:LocalChannelKind.RankedDuel,Ready:true,Position:{Town:10,Area:4}};
        if(!delegatedCombat || account.Selected is not {} character || account.Phase!=LocalEntryPhase.Selected
            || !(practiceLobby || arcadeEntrance)
            || character.Level<LocalDuelEntryRules.MinimumLevel
            || context.Snapshot.Get<LocalDungeonState>()?.Phase is not (null or LocalDungeonPhase.Idle))
            return Reject("A local practice or Arcade room requires a ready duel entrance and the current delegated-combat owner");
        if(current.Selected?.Id!=character.Id || current.Selected.Revision!=character.Revision)
            throw new LocalEntryLeaseException();
        bool ownsRun=run is not null && run.Owner==context.SessionId && run.Epoch==account.Epoch && run.CharacterId==character.Id;
        switch(command)
        {
            case LocalArcadeCreateCommand create:
                if(!create.Supported || create.Kind is not (1 or 3) || create.Difficulty>2 || create.Kind==1&&create.Difficulty!=0
                    ||create.Body.IsDefault || create.Body.Length is <10 or >138)
                    return Reject("Unsupported Arcade creation options");
                if(practiceLobby && create.Kind!=1)
                    return Reject("AI Arcade creation requires the ranked Arcade entrance");
                bool practiceAdvanced=ownsRun&&run!.Mode==LocalArcadeState.PracticeMode&&run.TrainingStage==1&&create.Kind==3
                    &&character.Gameplay.Quests.Active.TryGetValue(run.TrainingQuestId,out var previousPractice)
                    &&previousPractice.ObjectiveHash==run.TrainingObjectiveHash&&previousPractice.Remaining.Length==3
                    &&previousPractice.Remaining[1]==0&&previousPractice.Receipts.Contains(run.TrainingAcceptanceKey);
                if(ownsRun && !run!.Closed && !run.Finished&&!practiceAdvanced)
                    return run.CreateBody.AsSpan().SequenceEqual(create.Body.AsSpan())
                        ?Result(LocalArcadeStatus.CreateReplay):Reject("An Arcade room is already active");
                ushort trainingQuest=0;string objectiveHash=string.Empty,acceptanceKey=string.Empty;byte stage=0;
                // The main-lobby Practice button does not select a quest. Only
                // the dojo entrance can bind a room to its active training stage.
                var candidates=character.Gameplay.Quests.Active.Where(row=>arcadeEntrance&&LocalQuestDuelTraining.IsKnown(row.Key)).ToArray();
                if(candidates.Length>1)return Reject("Only one duel training objective may own this Arcade room");
                LocalArcadeDefinition? definition;
                if(candidates.Length==1)
                {
                    var candidate=candidates[0];var quest=quests?.Get(candidate.Key);
                    if(!LocalQuestDuelTraining.Supported(quest)
                        ||!LocalQuestDuelTraining.Ready(account,channel,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                        return Reject("The active duel training objective is unavailable");
                    try{LocalQuestDuelTraining.ValidateActive(quest!,candidate.Value);}
                    catch(InvalidDataException error){return Reject(error.Message);}
                    if(create.Kind==1&&candidate.Key==2673)return Reject("This duel training objective has no combination practice stage");
                    stage=create.Kind==1?(byte)1:candidate.Key==2673?(byte)0:(byte)2;
                    if(candidate.Value.Remaining[stage]==0||candidate.Value.Remaining.Take(stage).Any(value=>value!=0))
                        return Reject("The duel training Arcade stage is not ready");
                    trainingQuest=candidate.Key;objectiveHash=candidate.Value.ObjectiveHash;
                    acceptanceKey=LocalQuestDuelTraining.AcceptanceKey(candidate.Value);
                    definition=catalog.GetTraining(character,trainingQuest);
                    byte index=trainingQuest switch{2672=>80,2673=>81,2674=>82,_=>0};
                    if(definition is null||definition.Index!=index||create.Kind==3&&definition.Difficulty!=create.Difficulty
                        ||definition.Rounds!=(trainingQuest==2674?4:2)||definition.Opponents.IsEmpty
                        ||definition.SourceHash.Length!=64||!definition.SourceHash.All(Uri.IsHexDigit))
                        return Reject("The selected duel training Arcade definition does not match its frozen target");
                }
                else
                {
                    if(create.Kind==1 && !practiceLobby)return Reject("Combination practice requires its active duel training objective");
                    // Free practice has no Arcade rounds/opponent pool. The
                    // native mode6 UI owns its local exercise selection.
                    definition=create.Kind==1?LocalArcadeState.Empty.Definition:catalog.Get(character,create.Difficulty);
                }
                if(definition is null)return Reject("The selected Arcade definition is unavailable");
                if(ownsRun && run!.RoomId==ushort.MaxValue)return Reject("Reconnect before allocating another Arcade room");
                ushort roomId=ownsRun?checked((ushort)(run!.RoomId+1)):(ushort)1;
                // Resource-backed pub map; temporary room/map never replaces saved town.
                return Result(LocalArcadeStatus.Created,new(context.SessionId,account.Epoch,character.Id,roomId,50036,
                    definition,create.Body){TrainingQuestId=trainingQuest,TrainingObjectiveHash=objectiveHash,TrainingStage=stage,
                        TrainingAcceptanceKey=acceptanceKey,Mode=create.Kind==1?LocalArcadeState.PracticeMode:LocalArcadeState.ArcadeMode,
                        PracticeIndex=create.Kind==1&&trainingQuest!=0?(trainingQuest==2672?(byte)12:(byte)13):(byte)0,
                        // N41 installs the native WAIT room; its combination UI
                        // supplies the explicit C33 callback under delegation.
                        // This flag admits that callback, not a fabricated combo win.
                        TrainingQualified=create.Kind==1&&trainingQuest!=0},
                    true,replaced:ownsRun && !run!.Closed?run:null);
            case LocalArcadeLeaveCommand leave:
                if(!ownsRun || leave.Seat!=0 || leave.State!=254)return Reject("Invalid Arcade leave seat or state");
                if(run!.Closed)return Result(LocalArcadeStatus.LeaveReplay);
                return Result(LocalArcadeStatus.Left,run with {Closed=true,Start=null},true);
            case LocalArcadeRoundCommand report:
                if(!ownsRun || run!.Closed || run.Mode!=LocalArcadeState.ArcadeMode)return Reject("No active Arcade battle room");
                if(report.Phase>1 || report.Round==0 || report.TotalRounds!=run.Definition.Rounds
                    || report.Round>run.Definition.Rounds || !run.Definition.Opponents.Contains(report.Opponent))
                    return Reject("Arcade report does not match the admitted resource definition");
                if(report==run.Start || report==run.LastCompletion)return Result(LocalArcadeStatus.ReportReplay);
                // Native mode10 can revive in the same room/round without C50.
                // Its cumulative time advances; an old start cannot revive it.
                bool revive=run.Finished&&run.LastCompletion is {Won:false} loss&&report.Phase==0
                    &&report.Round==loss.Round&&report.Opponent==loss.Opponent&&report.Elapsed>loss.Elapsed
                    &&run.RevivesUsed<run.Definition.MaximumRevives;
                if(run.Finished&&!revive)return Reject("The finished Arcade room requires a fresh creation or an eligible revive");
                if(run.TrainingQuestId!=0)
                {
                    var quest=quests?.Get(run.TrainingQuestId);
                    if(!LocalQuestDuelTraining.Supported(quest)||quest!.Hash!=run.TrainingObjectiveHash
                        ||!LocalQuestDuelTraining.Ready(account,channel,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                        ||!character.Gameplay.Quests.Active.TryGetValue(run.TrainingQuestId,out var active))
                        return Reject("The Arcade training target is no longer active");
                    try{LocalQuestDuelTraining.ValidateActive(quest!,active);}
                    catch(InvalidDataException error){return Reject(error.Message);}
                    if(LocalQuestDuelTraining.AcceptanceKey(active)!=run.TrainingAcceptanceKey
                        ||active.Remaining[run.TrainingStage]==0||active.Remaining.Take(run.TrainingStage).Any(value=>value!=0))
                        return Reject("The Arcade training stage has changed");
                }
                if(run.Definition.FixedOpponents.TryGetValue(report.Round,out uint fixedOpponent)
                    ?report.Opponent!=fixedOpponent:!(run.Definition.RandomOpponents??run.Definition.Opponents).Contains(report.Opponent))
                    return Reject("Arcade opponent does not match the admitted round pool");
                if(report.Round!=run.CompletedRounds+1)return Reject("Arcade round is out of order");
                if(report.Phase==0)
                {
                    if(run.Start is not null || report.Won)return Reject("Invalid Arcade round start");
                    return Result(LocalArcadeStatus.RoundStarted,run with {Start=report,RevivesUsed=run.RevivesUsed+(revive?1:0)},true);
                }
                if(run.Start is not {} started || started.Opponent!=report.Opponent || started.Round!=report.Round
                    ||report.Elapsed<started.Elapsed)
                    return Reject("Arcade completion has no matching start");
                int completed=run.CompletedRounds+(report.Won?1:0);
                var finished=run with {Start=null,LastCompletion=report,CompletedRounds=completed,
                    TrainingQualified=run.TrainingQuestId!=0&&completed==run.Definition.Rounds};
                return Result(completed==run.Definition.Rounds?LocalArcadeStatus.Completed:LocalArcadeStatus.RoundFinished,finished,true);
            default:throw new InvalidOperationException("Unregistered Arcade command");
        }
    }
}

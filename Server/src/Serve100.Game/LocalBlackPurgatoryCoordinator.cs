using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalBlackPurgatoryPhase {Starting,Running,Retreated,Cleared,Failed,Closed}
public sealed record LocalBlackPurgatoryStartCommand : SessionCommand;
public sealed record LocalBlackPurgatoryFailCommand : SessionCommand;
public sealed record LocalBlackPurgatoryClockCommand(Guid ChallengeId) : SessionCommand;
public sealed record LocalBlackPurgatoryCohort(LocalPartyRoster Roster,ushort Mode,Guid ChallengeId,LocalBlackPurgatoryPhase Phase,
    LocalDungeonState Run,LocalBlackPurgatoryLayout Layout,long ArmedAtTimestamp,long StartedAtTimestamp,
    ImmutableHashSet<Guid> Loaded,long RoomGeneration,long LoadingStarted)
{
    public string SourceHash=>Layout.PolicyHash;
    public ImmutableArray<LocalDungeonState> RetainedScenes {get;init;}=[];
    public int Stage {get;init;}
    public ImmutableDictionary<ushort,LocalBlackExileRewardPlan> PendingRewards {get;init;}=ImmutableDictionary<ushort,LocalBlackExileRewardPlan>.Empty;
    public DateTimeOffset PendingRewardPlannedAt {get;init;}
    public ImmutableDictionary<ushort,string> PendingRewardClearProofs {get;init;}=ImmutableDictionary<ushort,string>.Empty;
    public bool RewardsClaimed {get;init;}
    public byte CoinsUsed {get;init;}
    public string ModeSourceHash {get;init;}="";
    public ImmutableDictionary<Guid,LocalDungeonState> RetainedMemberScenes {get;init;}=ImmutableDictionary<Guid,LocalDungeonState>.Empty;
}
internal sealed record LocalBlackPurgatoryWorldState(ImmutableDictionary<Guid,LocalBlackPurgatoryCohort> Cohorts) : IModuleState
{public static LocalBlackPurgatoryWorldState Empty {get;}=new(ImmutableDictionary<Guid,LocalBlackPurgatoryCohort>.Empty);}
public sealed record LocalBlackPurgatoryResult(bool Accepted,string Status,string? Reason,LocalPartyRoster? Roster,
    ImmutableArray<LocalPartyDungeonMemberProjection> Members,bool LoadingReleased=false)
{public LocalBlackPurgatoryCohort? State {get;init;}}
public sealed record LocalBlackPurgatoryOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,LocalBlackPurgatoryCohort? State,bool Apply=false) : IModuleOutcome
{
    public LocalChannelState? Channel {get;init;}
    public LocalDungeonActorSpace? ActorSpace {get;init;}
    public LocalTownRecovery? Recovery {get;init;}
    public string? Reason {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply)return [];ImmutableArray<IModuleState> changes=Assets is null?[Run]:[Account,Assets,Run];
            if(Channel is {} channel)changes=changes.Add(channel);if(ActorSpace is {} actors)changes=changes.Add(actors);
            if(Recovery is {} recovery)changes=changes.Add(recovery).Add(LocalDungeonSettlementState.Empty).Add(LocalDungeonPendingConfirmationState.Empty);
            return changes;
        }
    }
}

/// <summary>The existing party owner coordinates sorted original session reservations and one original database transaction.</summary>
public sealed partial class LocalBlackPurgatoryCoordinator(LocalPartyWorld world,ILocalEntryStore entryStore,
    ILocalAssetsStore assetsStore,ILocalBlackPurgatoryStore store,ILocalBlackPurgatoryCatalog catalog,
    Func<ILocalAssetsStore,ICommandExecutor>? eventPlannerFactory=null,TimeProvider? timeProvider=null,Func<DateTimeOffset>? clock=null,
    ILocalBlackExileRewardCatalog? rewardCatalog=null)
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    private DateTimeOffset Now()=>(clock??(()=>DateTimeOffset.UtcNow))();
    private LocalBlackPurgatoryWorldState Current=>world.Owner.Snapshot.Get<LocalBlackPurgatoryWorldState>()??LocalBlackPurgatoryWorldState.Empty;
    public LocalBlackPurgatoryCohort? ForSession(Guid id)=>Current.Cohorts.Values.FirstOrDefault(c=>c.Roster.Members.Any(m=>m.Identity.Session.Id==id));
    public LocalBlackPurgatoryCohort? For(LocalPartyIdentity identity)=>identity.IsCurrent(false)?ForSession(identity.Session.Id):null;
    public bool Contains(Guid id)=>ForSession(id) is not null;
    public async Task<LocalBlackPurgatoryResult> ExecuteAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token=default)
    {
        var result=await ExecuteCoreAsync(sender,command,token);
        // Freeze the complete draw and its clock on the existing owner first;
        // a fresh reservation then attempts the one durable award transaction.
        return result.Status=="RewardPlanned"?await ExecuteCoreAsync(sender,command,token):result;
    }
    private async Task<LocalBlackPurgatoryResult> ExecuteCoreAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token)
    {
        var captured=world.For(sender);var capturedState=ForSession(sender.Session.Id);
        if(captured is null||sender.RaidChannel!=73)return Reject(captured,"No current Black Purgatory party");
        if(command is not (LocalBlackPurgatoryStartCommand or LocalBlackPurgatoryFailCommand or LocalBlackPurgatoryClockCommand
            or LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand or LocalDungeonSceneControlCommand
            or LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand
            or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDungeonSettlementExitCommand or LocalDeathExpiryCommand
            or LocalOculusMovieCompletedCommand or LocalDungeonBossConfirmationCommand))return Reject(captured,"Unsupported Black Purgatory command");
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Members.Concat(capturedState?.Roster.Members??[]).Select(m=>m.Identity.Session).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
                reservations.Add(await session.ReserveAsync(token));
            token.ThrowIfCancellationRequested();var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalBlackPurgatoryWorldState>()??LocalBlackPurgatoryWorldState.Empty;
            var roster=owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender);
            var previous=state.Cohorts.GetValueOrDefault(captured.Generation);
            if(!SameRoster(captured,roster)||previous is not null&&!SameRoster(previous.Roster,roster))return Reject(roster,"Frozen Black Purgatory roster changed");
            var participants=roster!.Members.Select(m=>new Participant(m,reservations.Single(r=>r.Session==m.Identity.Session))).ToArray();
            foreach(var participant in participants)
            {
                var account=participant.Account;var channel=participant.Snapshot.Get<LocalChannelState>();
                if(!participant.Member.Identity.IsCurrent(false)||!LocalBlackExileLobbyRules.Qualified(account,channel)||channel!.SpecialChannelId!=73
                    ||participant.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Reject(roster,"A frozen member left its qualified Black Purgatory selection");
                await entryStore.ValidateLocalCharacterAsync(account,token);
                if(previous?.Run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
                    &&previous.Phase!=LocalBlackPurgatoryPhase.Retreated&&!SameWorld(previous.Run,participant.Run))return Reject(roster,"A player scene diverged from its canonical Black Purgatory run");
            }
            var actor=participants.Single(p=>p.Member.Identity==sender);
            // Route authority can pass to a living member for a room move while the leader is down.
            bool survivorMove=command is LocalDungeonMoveCommand&&actor.Living
                &&!participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader).Living;
            if(command is not (LocalDungeonLoadedCommand or LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalDungeonSceneControlCommand
                or LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalOculusMovieCompletedCommand or LocalDungeonBossConfirmationCommand or LocalDeathExpiryCommand)
                &&roster.Leader!=sender.Session.Id&&!survivorMove)return Reject(roster,"Only the current Black Purgatory leader controls the route");
            if(command is LocalBlackPurgatoryStartCommand)
            {
                if(previous is {Phase:LocalBlackPurgatoryPhase.Starting or LocalBlackPurgatoryPhase.Running})return Result(previous,"StartReplay",[]);
                var mode=catalog.Get(roster.Settings.SemiRaidMode);
                if(roster.Settings.SemiRaidType!=8||mode is null||participants.Length<mode.Rules.MinimumMembers
                    ||mode.Mode!=0&&participants.Length!=1||mode.Mode==0&&participants.Length!=4
                    ||participants.Any(p=>p.Run.Phase!=LocalDungeonPhase.Idle||p.Account.Selected!.Gameplay.Progression.Hp==0))
                    return Reject(roster,"Black Purgatory mode requires its actual qualified player count");
                foreach(var p in participants)
                {
                    var before=await assetsStore.ReadAssetsAsync(p.Account,token);var count=LocalBlackPurgatoryEntryRules.Read(before,Now());
                    if(mode.Rules.EntryQuota is not {} quota||!mode.Rules.UnlimitedChallenges&&(count.DailyUsed>=quota.DailyLimit||count.WeeklyUsed>=quota.WeeklyLimit)
                        ||LocalProgressionRules.RefreshFatigue(p.Account.Selected!.Gameplay.Progression,Now()).Fatigue<mode.Rules.NeedFatigue)
                        return Reject(roster,"Black Purgatory quota or fatigue is unavailable");
                }
                Guid challenge=Guid.NewGuid();var layout=LocalBlackPurgatoryLayoutRules.Create(mode,challenge);
                var selector=new LocalDungeonState(sender.Owner,sender.Epoch,sender.Character,LocalDungeonPhase.Selecting,LocalBlackPurgatoryRunIdentity.Gate,[mode.DungeonId])
                    {RunId=challenge,SharedPartyGeneration=roster.Generation,RequestedDungeon=mode.DungeonId,PartyMemberCount=checked((byte)participants.Length)};
                var next=new LocalBlackPurgatoryCohort(roster,mode.Mode,challenge,LocalBlackPurgatoryPhase.Starting,selector,layout,_time.GetTimestamp(),0,[],0,0){ModeSourceHash=mode.SourceHash};
                var projections=participants.Select(p=>Projection(p,"StartArmed",Project(selector,p.Account),next)).ToImmutableArray();
                return Publish(reservations,owner,state,next,projections,null,token)?Result(next,"StartArmed",projections):Reject(roster,"Start publication was cancelled");
            }
            if(previous is null)return Reject(roster,"Black Purgatory party has not been armed");
            if(command is LocalDeathExpiryCommand expiry
                &&(previous.Phase!=LocalBlackPurgatoryPhase.Running||expiry.Run!=actor.Run.RunId
                    ||expiry.Cycle!=actor.Run.DeathCycle||actor.Run.Death is null))
                return Result(previous,"ExpiryIgnored",[]);
            if(command is LocalDungeonSettlementExitCommand exit)
            {
                if(exit.Action==2&&exit.Option==2&&exit.CompleteBody.Length==3&&exit.CompleteBody[0]==2&&exit.CompleteBody[1]==2&&exit.CompleteBody[2]<=1)
                    return Result(previous,"ChoicePreview",[]);
                if(exit.Action!=1||exit.Option!=2||!exit.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,2,1}))
                    return Reject(roster,"Black Purgatory retreat requires the exact native action1 option2 request");
            }
            if(command is LocalDungeonBossConfirmationCommand confirmation)
            {
                if(previous.Phase is not (LocalBlackPurgatoryPhase.Running or LocalBlackPurgatoryPhase.Cleared))return Reject(roster,"Black Purgatory confirmation has no active canonical scene");
                var participant=participants.Single(p=>p.Member.Identity==sender);var run=participant.Run;var room=run.Room;
                if(room is null||run.Phase!=LocalDungeonPhase.Ready||run.BlackPurgatoryEntry?.Matches(run)!=true
                    ||confirmation.ReportedOwnerKey is not (0 or ushort.MaxValue)&&!run.BlackPurgatoryEntry.MemberCharacters.Contains(confirmation.ReportedOwnerKey))
                    return Reject(roster,"Black Purgatory confirmation source is invalid");
                var assets=await assetsStore.ReadAssetsAsync(participant.Account,token);ushort first=LocalDungeonNavigation.ActorBase(run);int index=confirmation.Actor-first;
                if(index<0||index>=room.Monsters.Length)return Reject(roster,"Black Purgatory confirmation is not a materialized scene actor");
                _=LocalDungeonCombatRules.ReadCommittedDeath(participant.Account,assets,run,room,confirmation.Actor);
                return Result(previous,room.Monsters[index].Type==3?"BossConfirmed":"ObjectConfirmed",[]);
            }
            if(command is LocalBlackPurgatoryClockCommand tick&&tick.ChallengeId!=previous.ChallengeId)return Result(previous,"ClockIgnored",[]);
            var currentMode=catalog.Get(previous.Mode);
            if(currentMode is null||currentMode.SourceHash!=previous.ModeSourceHash||currentMode.Mazes.All(m=>m.SourceHash!=previous.Layout.Maze.SourceHash))
                return Reject(roster,"Black Purgatory prepared mode changed");
            if(previous.Phase is LocalBlackPurgatoryPhase.Running or LocalBlackPurgatoryPhase.Retreated
                &&_time.GetElapsedTime(previous.StartedAtTimestamp,_time.GetTimestamp())>=TimeSpan.FromSeconds(currentMode.Rules.PlayTimeSeconds))
                return await CloseReserved(participants,reservations,owner,state,previous,LocalBlackPurgatoryPhase.Failed,token);
            if((command is LocalDeathExpiryCommand or LocalBlackPurgatoryClockCommand)&&previous.Phase==LocalBlackPurgatoryPhase.Running)
            {
                if(await PartyDeathExpired(participants,token))
                    return await CloseReserved(participants,reservations,owner,state,previous,LocalBlackPurgatoryPhase.Failed,token);
                if(command is LocalDeathExpiryCommand)return Result(previous,"ExpiryIgnored",[]);
            }
            if((command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand)&&previous.Phase==LocalBlackPurgatoryPhase.Running
                &&!actor.Living&&participants.Length>1&&!await PartyDeathExpired(participants,token))
                return Reject(roster,"A personal death return cannot end the other members' challenge");
            if(command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDungeonSettlementExitCommand or LocalBlackPurgatoryFailCommand)
            {
                if(previous.Phase is LocalBlackPurgatoryPhase.Failed or LocalBlackPurgatoryPhase.Closed)return Result(previous,"FailReplay",[]);
                if(previous.Phase==LocalBlackPurgatoryPhase.Retreated&&command is LocalDungeonSettlementExitCommand)return Result(previous,"RetreatReplay",[]);
                return await CloseReserved(participants,reservations,owner,state,previous,command is LocalDungeonSettlementExitCommand?LocalBlackPurgatoryPhase.Retreated:LocalBlackPurgatoryPhase.Failed,token);
            }
            if(command is LocalOculusMovieCompletedCommand)return await ClaimReserved(participants,reservations,owner,state,previous,token);
            if(previous.Phase is LocalBlackPurgatoryPhase.Failed or LocalBlackPurgatoryPhase.Closed)return Reject(roster,"Black Purgatory challenge has ended");
            if(command is LocalDungeonSelectCommand select)
            {
                if(select.Target!=0&&select.Target!=currentMode.DungeonId)return Reject(roster,"Selector differs from the original Black Purgatory mode");
                return Result(previous,"SelectorAcknowledged",participants.Where(p=>p.Member.Identity==sender).Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                    new LocalDungeonOutcome(LocalDungeonStatus.SelectorAcknowledged,p.Account,p.Run))).ToImmutableArray());
            }
            if(command is LocalDungeonEnterCommand request&&(!request.NormalOptions||request.TrainingOptions||request.Dungeon!=currentMode.DungeonId||request.Difficulty!=2))
                return Reject(roster,"Entry changed the original Black Purgatory actual mode or native difficulty");
            if(previous.Phase==LocalBlackPurgatoryPhase.Starting&&command is LocalBlackPurgatoryClockCommand or LocalDungeonEnterCommand)
            {
                if(_time.GetElapsedTime(previous.ArmedAtTimestamp,_time.GetTimestamp())<TimeSpan.FromSeconds(currentMode.Rules.EnterTime))
                {
                    if(command is LocalDungeonEnterCommand)return Reject(roster,"Black Purgatory entry countdown is still running");
                    return Result(previous,"CountdownPending",[]);
                }
                return await Admit(participants,reservations,owner,state,previous,currentMode,token);
            }
            if(command is LocalBlackPurgatoryClockCommand)
            {
                if(previous.Phase==LocalBlackPurgatoryPhase.Running&&(_time.GetElapsedTime(previous.StartedAtTimestamp,_time.GetTimestamp())>=TimeSpan.FromSeconds(currentMode.Rules.PlayTimeSeconds)
                    ||previous.Run.Phase==LocalDungeonPhase.Loading&&_time.GetElapsedTime(previous.LoadingStarted,_time.GetTimestamp())>=TimeSpan.FromSeconds(45)))
                    return await CloseReserved(participants,reservations,owner,state,previous,LocalBlackPurgatoryPhase.Failed,token);
                return Result(previous,"ClockIgnored",[]);
            }
            if(command is LocalDungeonEnterCommand)
            {
                if(previous.Phase==LocalBlackPurgatoryPhase.Retreated)
                {
                    if(participants.Any(p=>p.Account.Selected!.Gameplay.Progression.Hp==0))return Reject(roster,"Black Purgatory continuation requires living actual members");
                    var resumed=previous with {Phase=LocalBlackPurgatoryPhase.Running,Loaded=[],LoadingStarted=_time.GetTimestamp(),RoomGeneration=previous.RoomGeneration+1,
                        Run=previous.Run with {Phase=LocalDungeonPhase.Loading}};
                    var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
                    foreach(var p in participants)
                    {
                        var assets=await assetsStore.ReadAssetsAsync(p.Account,token);
                        projections.Add(new(p.Member.Identity,new LocalDungeonOutcome(LocalDungeonStatus.EntryResumed,p.Account,
                            Project(resumed.Run,p.Account,previous.RetainedMemberScenes.GetValueOrDefault(p.Account.OwnerGuid) is {} retained
                                ?retained with {Death=null,LastRevived=false}:null),true){Assets=assets}));
                    }
                    var members=projections.ToImmutable();
                    return Publish(reservations,owner,state,resumed,members,null,token)?Result(resumed,"EntryResumed",members):Reject(roster,"Resume publication was cancelled");
                }
                var replay=participants.Single(p=>p.Member.Identity==sender);
                return Result(previous,"EntryReplay",[new(sender,new LocalDungeonOutcome(LocalDungeonStatus.EntryReplay,replay.Account,replay.Run)
                    {Assets=await assetsStore.ReadAssetsAsync(replay.Account,token)})]);
            }
            if(previous.Phase!=LocalBlackPurgatoryPhase.Running)return Reject(roster,"Black Purgatory scene is not running");
            if(command is LocalDungeonLoadedCommand)
            {
                if(previous.Run.Phase!=LocalDungeonPhase.Loading||previous.Loaded.Contains(sender.Session.Id))return Result(previous,"LoadReplay",[]);
                var loaded=previous.Loaded.Add(sender.Session.Id);bool released=loaded.Count==participants.Length;
                var run=released?previous.Run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=previous.Run.InitializedRooms.Add((previous.Run.Room!.X,previous.Run.Room.Y))}:previous.Run;
                var next=previous with {Loaded=loaded,Run=run};
                var projections=released?participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                    new LocalDungeonOutcome(LocalDungeonStatus.Loaded,p.Account,Project(run,p.Account,p.Run),true))).ToImmutableArray():ImmutableArray<LocalPartyDungeonMemberProjection>.Empty;
                return Publish(reservations,owner,state,next,projections,null,token)?Result(next,released?"Loaded":"LoadingPending",projections,released):Reject(roster,"Load publication was cancelled");
            }
            if(command is LocalDungeonMoveCommand move)
            {
                if(previous.Run.Phase==LocalDungeonPhase.Loading&&previous.Run.Room is {} loading&&!move.Layer&&move.X==loading.X&&move.Y==loading.Y)return Result(previous,"RoomReplay",[]);
                if(move.Layer||previous.Run.Phase!=LocalDungeonPhase.Ready||previous.Loaded.Count!=participants.Length||!actor.Living)return Reject(roster,"Movement requires a living requester and every original member loaded");
                var run=Move(previous,move);var next=previous with {Run=run,Loaded=[],RoomGeneration=previous.RoomGeneration+1,LoadingStarted=_time.GetTimestamp()};
                var projections=participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalDungeonOutcome(LocalDungeonStatus.RoomStarted,p.Account,Project(run,p.Account,p.Run),true))).ToImmutableArray();
                return Publish(reservations,owner,state,next,projections,null,token)?Result(next,"RoomStarted",projections):Reject(roster,"Movement publication was cancelled");
            }
            return await Event(participants,sender,command,reservations,owner,state,previous,token);
        }
        catch(InvalidDataException error){return Reject(captured,error.Message);}
        catch(LocalEntryPersistenceException error){return Reject(captured,error.Message);}
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }
    private async Task<LocalBlackPurgatoryResult> Admit(Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,
        LocalBlackPurgatoryWorldState state,LocalBlackPurgatoryCohort previous,LocalBlackPurgatoryModeDefinition mode,CancellationToken token)
    {
        var leader=participants.Single(p=>p.Member.Identity.Session.Id==previous.Roster.Leader);var definition=previous.Layout.Dungeon;
        int first=participants.Max(p=>p.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
        var allocation=new LocalDungeonActorSpace(leader.Account.OwnerGuid,first).Reserve(leader.Account.OwnerGuid,definition);
        uint seed=BitConverter.ToUInt32(SHA256.HashData(previous.ChallengeId.ToByteArray()));
        var canonical=new LocalDungeonState(leader.Account.OwnerGuid,leader.Account.Epoch,leader.Account.Selected!.Id,LocalDungeonPhase.Loading,
            LocalBlackPurgatoryRunIdentity.Gate,[mode.DungeonId],definition,seed)
        {RunId=previous.ChallengeId,SharedPartyGeneration=previous.Roster.Generation,RequestedDungeon=mode.DungeonId,
            PartyMemberCount=checked((byte)participants.Length),ActorFirst=allocation.First,RewardLevel=leader.Account.Selected.Level,
            Room=definition.Start,Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y)),StartedAtTimestamp=_time.GetTimestamp(),
            ClearedRooms=definition.Rooms.Where(r=>r.Monsters.All(m=>!m.BlocksRoom)).Select(r=>(r.X,r.Y)).ToImmutableHashSet()};
        canonical=canonical with {BlackPurgatoryEntry=new(previous.ChallengeId,canonical.RunId,previous.Roster.Generation,mode.Mode,definition.Id,definition.MazeIndex,
            definition.ResourceHash,mode.SourceHash,seed,allocation.First,definition.Start.X,definition.Start.Y,definition.Start.MapId,participants.Select(p=>p.Member.Identity.Character).ToImmutableArray())};
        var plans=ImmutableArray.CreateBuilder<LocalBlackPurgatoryMemberCommit>();
        foreach(var participant in participants)
        {
            var before=await assetsStore.ReadAssetsAsync(participant.Account,token);var run=Project(canonical,participant.Account);
            var plan=LocalBlackPurgatoryEntryRules.Plan(participant.Account,before,run,mode,participant.Member.Identity.SelectionGeneration,Now());
            plans.Add(new(participant.Account,before,plan.Character,plan.Assets,run,plan));
        }
        using var write=await store.PrepareBlackPurgatoryAsync(plans.ToImmutable(),token);ValidateProposed(write,plans.ToImmutable());
        var next=previous with {Run=canonical,Phase=LocalBlackPurgatoryPhase.Running,StartedAtTimestamp=canonical.StartedAtTimestamp,Loaded=[],RoomGeneration=1,LoadingStarted=_time.GetTimestamp()};
        var projections=participants.Select((p,i)=>new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,
            write.ProposedMembers[i].Account,Project(canonical,write.ProposedMembers[i].Account),true)
            {Assets=write.ProposedMembers[i].Assets,ActorSpace=new(p.Account.OwnerGuid,allocation.Next.NextActor)})).ToImmutableArray();
        return Publish(reservations,owner,state,next,projections,write,token)?Result(next,"EntryStarted",projections):Reject(previous.Roster,"The complete Black Purgatory admission was rolled back");
    }
    private async Task<bool> PartyDeathExpired(Participant[] participants,CancellationToken token)
    {
        long now=Stopwatch.GetTimestamp();
        foreach(var p in participants)
            if(p.Account.Selected!.Gameplay.Progression.Hp!=0||p.Run.Death is null
                ||!LocalRevivalRules.Due(p.Run,now,Stopwatch.Frequency))return false;
        foreach(var p in participants)
        {
            var run=p.Run;var assets=await assetsStore.ReadAssetsAsync(p.Account,token);
            _=LocalBlackPurgatoryEntryRules.Require(p.Account,assets,run);
            if(!LocalRevivalRules.HasCommittedPlayerDeath(assets,run))return false;
        }
        return true;
    }
    public static LocalDungeonState Move(LocalBlackPurgatoryCohort state,LocalDungeonMoveCommand request)
    {
        var run=state.Run;var source=run.Room??throw new InvalidDataException("Black Purgatory current room is absent");
        if(request.Layer||run.Phase!=LocalDungeonPhase.Ready||run.DungeonCleared||run.Death is not null
            ||!run.InitializedRooms.Contains((source.X,source.Y))||source.X==request.X&&source.Y==request.Y)
            throw new InvalidDataException("Black Purgatory movement requires a new destination from its loaded active scene");
        if(source.Monsters.Any(m=>m.BlocksRoom)&&!run.ClearedRooms.Contains((source.X,source.Y)))throw new InvalidDataException("Black Purgatory route requires committed current-room blocking deaths");
        LocalDungeonRoom target;
        if(state.Layout.Maze.WarpConditions.Any(edge=>edge.Source==new LocalBlackPurgatoryGridPosition(source.X,source.Y)
            &&edge.Destination==new LocalBlackPurgatoryGridPosition(request.X,request.Y)))
            target=run.Definition!.Rooms.Single(r=>r.X==request.X&&r.Y==request.Y);
        else target=LocalDungeonNavigation.Destination(run,request.X,request.Y);
        return run with {Room=target,Phase=LocalDungeonPhase.Loading,Visited=run.Visited.Add((target.X,target.Y)),TransitionMode=0};
    }
    private async Task<LocalBlackPurgatoryResult> Event(Participant[] participants,LocalPartyIdentity sender,SessionCommand command,
        List<SessionReservation> reservations,SessionReservation owner,LocalBlackPurgatoryWorldState state,LocalBlackPurgatoryCohort previous,CancellationToken token)
    {
        if(eventPlannerFactory is null)return Reject(previous.Roster,"Black Purgatory event planner is unavailable");
        if(command is LocalDungeonDeathCommand report&&previous.Run.BlackPurgatoryEntry!.MemberCharacters.Contains(report.ReportedOwnerKey)
            &&participants.Single(p=>p.Member.Identity.Character==report.ReportedOwnerKey) is {} killer
            &&(killer.Account.Selected!.Gameplay.Progression.Hp==0||killer.Run.Death is not null))
            return Reject(previous.Roster,"Black Purgatory death attribution names a dead actual party member");
        bool personal=command is LocalPlayerDeathCommand or LocalCoinRevivalCommand;
        int coins=0;
        if(command is LocalCoinRevivalCommand&&participants.Single(p=>p.Member.Identity==sender).Run.Death is not null)
        {
            foreach(var participant in participants)
            {
                var assets=await assetsStore.ReadAssetsAsync(participant.Account,token);_=LocalBlackPurgatoryEntryRules.Require(participant.Account,assets,participant.Run);
                string prefix=$"revive:{previous.Run.RunId:N}:";
                foreach(var pair in assets.Receipts.Where(row=>row.Key.StartsWith(prefix,StringComparison.Ordinal)))
                {
                    if(!uint.TryParse(pair.Key[prefix.Length..],out uint cycle)||cycle==0||pair.Value.Key!=pair.Key||pair.Value.Result!="coin:-1;hp/mp:maximum"
                        ||!assets.Receipts.TryGetValue($"death:{previous.Run.RunId:N}:{cycle}",out var death)||death.Input!=pair.Value.Input
                        ||death.Revision<=0||pair.Value.Revision<=death.Revision||pair.Value.Revision>assets.Revision)
                        throw new InvalidDataException("Black Purgatory revival budget lacks its committed original player-death pair");
                    coins++;
                }
            }
            if(coins>=catalog.Get(previous.Mode)!.Rules.SourceCoinLimit)return Reject(previous.Roster,"Black Purgatory shared revival budget is exhausted");
        }
        var planned=new List<(Participant Player,IModuleOutcome Outcome,LocalBlackPurgatoryMemberCommit? Commit)>();
        foreach(var participant in participants.Where(p=>!personal||p.Member.Identity==sender))
        {
            var capture=new LocalBlackPurgatoryPlanningStore(assetsStore,participant.Run);var planner=eventPlannerFactory(capture);
            var effect=await planner.ExecuteAsync(command,new(participant.Account.OwnerGuid,participant.Snapshot),token);
            using var prepared=effect.Prepared;var outcome=(prepared?.Success??effect).Outcome??throw new InvalidDataException("Black Purgatory event planner omitted its outcome");
            if(outcome.Status=="Rejected")return Reject(previous.Roster,(outcome as LocalDungeonCombatOutcome)?.Reason??(outcome as LocalRevivalOutcome)?.Reason??"Black Purgatory event was rejected");
            // The ordinary solo revival planner returns to town on a late coin request.
            if(command is LocalCoinRevivalCommand&&outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned})
                return Reject(previous.Roster,"This member's coin revival window has expired");
            var commit=capture.Plan;
            planned.Add((participant,outcome,commit));
        }
        var canonical=personal?previous.Run:planned.Select(p=>(p.Outcome as LocalDungeonCombatOutcome)?.Run).FirstOrDefault(r=>r is not null)??previous.Run;
        if(!personal)canonical=canonical with {Death=null,DeathCycle=0,LastRevived=false};
        if(!personal&&planned.Any(p=>p.Outcome is LocalDungeonCombatOutcome combat&&!SameWorld(canonical,combat.Run)))return Reject(previous.Roster,"Black Purgatory member combat scenes diverged");
        var commits=planned.Where(p=>p.Commit is not null).Select(p=>p.Commit!).ToImmutableArray();
        using var write=commits.IsEmpty?null:await store.PrepareBlackPurgatoryAsync(commits,token);if(write is not null)ValidateProposed(write,commits);
        var next=previous with {Run=canonical};
        if(command is LocalCoinRevivalCommand&&planned.Any(p=>p.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Revived}))next=next with {CoinsUsed=checked((byte)(coins+1))};
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();int index=0;
        foreach(var plan in planned)
        {
            var result=plan.Commit is null?null:write!.ProposedMembers[index++];IModuleOutcome outcome=plan.Outcome;
            if(outcome is LocalDungeonCombatOutcome combat)
                outcome=combat with {Account=result?.Account??combat.Account,Assets=result?.Assets??combat.Assets,Run=Project(canonical,result?.Account??combat.Account,combat.Run)};
            else if(outcome is LocalRevivalOutcome revival)
                outcome=revival with {Account=result?.Account??revival.Account,Assets=result?.Assets??revival.Assets};
            projections.Add(new(plan.Player.Member.Identity,outcome));
        }
        var dark=catalog.Get(previous.Mode)!.Rules.DarkMonsterIds.ToHashSet();var defeated=new HashSet<ushort>();
        foreach(var room in canonical.Definition!.Rooms)
        {
            ushort first=LocalDungeonNavigation.ActorBase(canonical with {Room=room});
            for(int at=0;at<room.Monsters.Length;at++)if(dark.Contains(room.Monsters[at].Code)&&canonical.DeadActors.Contains((ushort)(first+at)))defeated.Add((ushort)(first+at));
        }
        // This is the documented local stage projection. It is published only
        // with the same confirmed death commit, including nonterminal rooms.
        next=next with {Stage=Math.Min(4,defeated.Count)};
        if(canonical.DungeonCleared)next=next with {Phase=LocalBlackPurgatoryPhase.Cleared};
        var members=projections.ToImmutable();
        return Publish(reservations,owner,state,next,members,write,token)?Result(next,personal?"PlayerEvent":next.Phase==LocalBlackPurgatoryPhase.Cleared?"Cleared":"Combat",members):Reject(previous.Roster,"The complete Black Purgatory event was rolled back");
    }
    private async Task<LocalBlackPurgatoryResult> CloseReserved(Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,
        LocalBlackPurgatoryWorldState state,LocalBlackPurgatoryCohort previous,LocalBlackPurgatoryPhase phase,CancellationToken token)
    {
        participants=participants.Where(p=>p.Run.Phase==LocalDungeonPhase.Idle
            ||p.Run.RunId==previous.Run.RunId&&p.Run.SharedPartyGeneration==previous.Roster.Generation).ToArray();
        if(previous.RetainedScenes.Length>=128)phase=LocalBlackPurgatoryPhase.Closed;
        var next=previous with {Phase=phase,Loaded=[],RetainedScenes=previous.RetainedScenes.Length<128?previous.RetainedScenes.Add(previous.Run):previous.RetainedScenes,
            RetainedMemberScenes=participants.ToImmutableDictionary(p=>p.Account.OwnerGuid,p=>p.Run)};
        var mode=catalog.Get(previous.Mode)!;var parties=owner.Snapshot.Get<LocalPartyWorldState>();
        var plans=ImmutableArray.CreateBuilder<LocalBlackPurgatoryMemberCommit>();
        foreach(var p in participants)
        {
            // A failed or retreated member may already have confirmed the lobby.
            // Only a live projection of this admitted run needs a recovery write.
            if(p.Run.Phase==LocalDungeonPhase.Idle||p.Run.BlackPurgatoryEntry is null)continue;
            var before=await assetsStore.ReadAssetsAsync(p.Account,token);
            plans.Add(new(p.Account,before,LocalBlackPurgatoryRecoveryRules.Character(p.Account.Selected!),before,p.Run){ReturnToLobby=true});
        }
        var commits=plans.ToImmutable();using var write=commits.IsEmpty?null:await store.PrepareBlackPurgatoryAsync(commits,token);
        if(write is not null)ValidateProposed(write,commits);
        var restored=write?.ProposedMembers.ToDictionary(result=>result.Account.OwnerGuid);
        var members=participants.Select(p=>
        {
            var result=restored?.GetValueOrDefault(p.Account.OwnerGuid);
            var account=result?.Account??p.Account;var assets=result?.Assets??p.Snapshot.Get<LocalAssetsSnapshot>();
            var point=parties?.For(p.Member.Identity) is null?mode.Rules.RecruitingArea:mode.Rules.WaitingArea;
            return new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalBlackPurgatoryOutcome(phase.ToString(),account,assets,LocalDungeonState.Empty,next,true)
                {Channel=LocalBlackExileLobbyRules.Return(p.Snapshot.Get<LocalChannelState>()!,p.Member.Identity.Character,new(point.Town,point.Area,point.X,point.Y,5)),
                 Recovery=result is null?null:new(account.OwnerGuid,account.Epoch,account.Selected!.Id,p.Run.RunId){RaidChannel=73}});
        }).ToImmutableArray();
        return Publish(reservations,owner,state,next,members,write,token)?Result(next,phase.ToString(),members):Reject(previous.Roster,"Black Purgatory return was cancelled");
    }
    public async Task<LocalBlackPurgatoryResult> CloseAsync(Guid sessionId,CancellationToken token=default)
    {
        var previous=ForSession(sessionId);if(previous is null)return new(true,"CloseReplay",null,null,[]);
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in previous.Roster.Members.Select(m=>m.Identity.Session).Where(s=>s.Snapshot.Active).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
            {
                try {reservations.Add(await session.ReserveAsync(token));}
                catch(OperationCanceledException) when(!token.IsCancellationRequested&&session!=world.Owner&&!session.Snapshot.Active) { }
            }
            var owner=reservations.Single(r=>r.Session==world.Owner);var state=owner.Snapshot.Get<LocalBlackPurgatoryWorldState>()??LocalBlackPurgatoryWorldState.Empty;
            if(!state.Cohorts.TryGetValue(previous.Roster.Generation,out var current)||!ReferenceEquals(previous,current))return new(true,"CloseReplay",null,previous.Roster,[]);
            var participants=previous.Roster.Members.Where(m=>m.Identity.IsCurrent(false))
                .Select(m=>reservations.SingleOrDefault(r=>r.Session==m.Identity.Session) is {} reservation?new Participant(m,reservation):null)
                .Where(p=>p is not null).Cast<Participant>().ToArray();
            return await CloseReserved(participants,reservations,owner,state,previous,LocalBlackPurgatoryPhase.Closed,token);
        }
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }
    private static bool SameRoster(LocalPartyRoster expected,LocalPartyRoster? actual)=>actual is not null&&expected.Id==actual.Id
        &&expected.Generation==actual.Generation&&expected.Version==actual.Version&&expected.Leader==actual.Leader&&expected.Members.SequenceEqual(actual.Members);
    private static LocalDungeonState Project(LocalDungeonState run,LocalAccountSnapshot account,LocalDungeonState? personal=null)=>run with
        {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,RewardLevel=account.Selected.Level,
            Death=personal?.Death,DeathCycle=personal?.DeathCycle??run.DeathCycle,LastRevived=personal?.LastRevived??run.LastRevived,
            MonsterExperienceTotals=personal?.MonsterExperienceTotals??run.MonsterExperienceTotals,
            GroundDrops=personal?.GroundDrops??run.GroundDrops,NextGroundSlot=personal?.NextGroundSlot??run.NextGroundSlot,
            ClearElapsedMilliseconds=personal?.ClearElapsedMilliseconds??run.ClearElapsedMilliseconds};
    private static bool SameWorld(LocalDungeonState a,LocalDungeonState b)=>JsonSerializer.Serialize(a with {Owner=Guid.Empty,Epoch=0,CharacterId=0,RewardLevel=0,Death=null,DeathCycle=0,LastRevived=false,MonsterExperienceTotals=[0,0,0,0],GroundDrops=ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty,NextGroundSlot=1,ClearElapsedMilliseconds=0})
        ==JsonSerializer.Serialize(b with {Owner=Guid.Empty,Epoch=0,CharacterId=0,RewardLevel=0,Death=null,DeathCycle=0,LastRevived=false,MonsterExperienceTotals=[0,0,0,0],GroundDrops=ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty,NextGroundSlot=1,ClearElapsedMilliseconds=0});
    private static LocalPartyDungeonMemberProjection Projection(Participant p,string status,LocalDungeonState run,LocalBlackPurgatoryCohort state,bool apply=true,LocalChannelState? channel=null)
        =>new(p.Member.Identity,new LocalBlackPurgatoryOutcome(status,p.Account,p.Snapshot.Get<LocalAssetsSnapshot>(),run,state,apply){Channel=channel});
    private static LocalBlackPurgatoryResult Result(LocalBlackPurgatoryCohort state,string status,ImmutableArray<LocalPartyDungeonMemberProjection> members,bool released=false)
        =>new(true,status,null,state.Roster,members,released){State=state};
    private static LocalBlackPurgatoryResult Reject(LocalPartyRoster? roster,string reason)=>new(false,"Rejected",reason,roster,[]);
    private static bool Publish(List<SessionReservation> reservations,SessionReservation owner,LocalBlackPurgatoryWorldState state,
        LocalBlackPurgatoryCohort next,ImmutableArray<LocalPartyDungeonMemberProjection> members,IPreparedLocalPartyDungeonWrite? write,CancellationToken token)
    {
        var publication=state with {Cohorts=next.Phase==LocalBlackPurgatoryPhase.Closed?state.Cohorts.Remove(next.Roster.Generation):state.Cohorts.SetItem(next.Roster.Generation,next)};
        var effects=reservations.Select(r=>new CommandEffect("LocalBlackPurgatory",r==owner?new LocalPartyDungeonPublication([publication]):members.FirstOrDefault(m=>m.Identity.Session==r.Session)?.Outcome)).ToArray();
        return SessionCoordination.TryCommit(reservations,effects,()=>{try{write?.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token) is not null;
    }
    private static void ValidateProposed(IPreparedLocalPartyDungeonWrite write,ImmutableArray<LocalBlackPurgatoryMemberCommit> plans)
    {
        if(write.ProposedMembers.Length!=plans.Length)throw new InvalidDataException("Black Purgatory prepared writer omitted a frozen member");
        for(int at=0;at<plans.Length;at++)LocalPreparedGameplayProof.Validate(new Proposed(write.ProposedMembers[at]),plans[at].Expected,plans[at].Before,plans[at].Character,plans[at].Assets);
    }
    private sealed class Proposed(LocalPartyDungeonMemberResult member) : IPreparedLocalAssetsWrite
    {public LocalAccountSnapshot ProposedAccount=>member.Account;public LocalAssetsSnapshot ProposedAssets=>member.Assets;public LocalBattlePassGameplayProgress? BattlePassProgress=>member.BattlePassProgress;public void Commit()=>throw new InvalidOperationException();public void Dispose() { }}
    private sealed record Participant(LocalPartyMember Member,SessionReservation Reservation)
    {public SessionSnapshot Snapshot=>Reservation.Snapshot;public LocalAccountSnapshot Account=>Snapshot.Get<LocalAccountSnapshot>()!;public LocalDungeonState Run=>Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public bool Living=>Run.Death is null&&Account.Selected!.Gameplay.Progression.Hp>0;}
}

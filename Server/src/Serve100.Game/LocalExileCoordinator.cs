using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>The existing party owner and original member queues jointly own one Exile challenge.</summary>
public sealed class LocalExileCoordinator(LocalPartyWorld world,ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,
    ILocalExileStore exileStore,ILocalExileCatalog catalog,Func<ILocalAssetsStore,ICommandExecutor> eventPlannerFactory,
    Func<LocalPartyIdentity,bool>? peerReady=null,TimeProvider? timeProvider=null,ILocalBlackExileRewardCatalog? rewardCatalog=null,
    Func<uint,uint>? random=null)
{
    private readonly TimeProvider _clock=timeProvider??TimeProvider.System;
    public const int CountdownSeconds=3;
    public static TimeSpan LoadingTimeout {get;}=TimeSpan.FromSeconds(45);
    public LocalExileState? ForSession(Guid sessionId)=>(world.Owner.Snapshot.Get<LocalExileWorldState>()??LocalExileWorldState.Empty)
        .Challenges.Values.FirstOrDefault(s=>s.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId));
    public LocalExileState? For(LocalPartyIdentity identity)=>identity.IsCurrent(false)?ForSession(identity.Session.Id) is {} state
        &&state.Roster.Members.Any(m=>m.Identity==identity)?state:null:null;
    public bool Contains(Guid sessionId)=>ForSession(sessionId) is not null;
    public Task<LocalExileResult> TickAsync(Guid challenge,CancellationToken token=default)
    {
        var state=(world.Owner.Snapshot.Get<LocalExileWorldState>()??LocalExileWorldState.Empty).Challenges.Values.FirstOrDefault(s=>s.Challenge==challenge);
        return state is null?Task.FromResult(Reject(null,null,"No current Exile challenge"))
            :ExecuteAsync(state.Roster.Members.First(m=>m.Identity.Session.Id==state.Roster.Leader).Identity,new LocalExileClockCommand(challenge),token);
    }
    public Task<LocalExileResult> CloseAsync(Guid sessionId,CancellationToken token=default)
    {
        var state=ForSession(sessionId);return state is null?Task.FromResult(new LocalExileResult(true,"CloseReplay",null,null,null,[]))
            :CloseCapturedAsync(state,"Closed",token);
    }
    public async Task<LocalExileResult> ExecuteAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token=default)
    {
        var result=await ExecuteCoreAsync(sender,command,token);
        // The first serial publication freezes randomness on the existing party
        // owner. A fresh reservation then commits; a known rollback retains it.
        if(result.Status=="RewardPlanned")return await ExecuteCoreAsync(sender,command,token);
        if(result.Accepted&&result.Status=="Cleared"&&rewardCatalog is not null&&result.State is {Phase:LocalExilePhase.Cleared,RewardsClaimed:false})
            return await TryClaimImmediateAsync(sender,result,token);
        return result;
    }
    private async Task<LocalExileResult> TryClaimImmediateAsync(LocalPartyIdentity sender,LocalExileResult cleared,CancellationToken token)
    {
        var rewardCommand=new LocalOculusMovieCompletedCommand();
        var planned=await ExecuteCoreAsync(sender,rewardCommand,token);
        var currentState=For(sender)??cleared.State;
        if(planned.Status!="RewardPlanned")return planned.Accepted&&planned.State?.RewardsClaimed==true
            ?MergeClearAndReward(cleared,planned):cleared with {State=currentState};
        var claimed=await ExecuteCoreAsync(sender,rewardCommand,token);
        currentState=For(sender)??claimed.State??currentState;
        return claimed.Accepted&&claimed.State?.RewardsClaimed==true
            ?MergeClearAndReward(cleared,claimed):cleared with {State=currentState};
    }
    private static LocalExileResult MergeClearAndReward(LocalExileResult cleared,LocalExileResult claimed)
    {
        var rewardBySession=claimed.Members.ToDictionary(m=>m.Identity.Session.Id,m=>m);
        var mergedMembers=cleared.Members.Select(member=>
        {
            if(rewardBySession.TryGetValue(member.Identity.Session.Id,out var rewarded)
                &&rewarded.Outcome is LocalExileMemberOutcome rewardedOutcome
                &&member.Outcome is LocalDungeonCombatOutcome combat)
                return member with {Outcome=combat with {Account=rewardedOutcome.Account,Assets=rewardedOutcome.Assets}};
            return member;
        }).ToImmutableArray();
        return cleared with {State=claimed.State,Members=mergedMembers};
    }
    private async Task<LocalExileResult> ExecuteCoreAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token)
    {
        var captured=world.For(sender);var prior=For(sender);
        if(captured is null||captured.Settings.SemiRaidType!=7||sender.RaidChannel!=72)
            return Reject(captured,prior,"No current native Exile party");
        if(command is LocalExileClockCommand clock&&prior?.Challenge!=clock.Challenge)return Reject(captured,prior,"The Exile clock belongs to an old challenge");
        if(command is not (LocalExileStartCommand or LocalExileFailCommand or LocalExileClockCommand or LocalDungeonSelectCommand
            or LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand or LocalDungeonSceneControlCommand
            or LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand
            or LocalDeathExpiryCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDungeonSettlementExitCommand
            or LocalOculusMovieCompletedCommand or LocalDungeonBossConfirmationCommand))
            return Reject(captured,prior,"The command has no Exile event owner");
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Members.Select(m=>m.Identity.Session).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
                reservations.Add(await session.ReserveAsync(token));
            var owner=reservations.Single(r=>r.Session==world.Owner);var publication=owner.Snapshot.Get<LocalExileWorldState>()??LocalExileWorldState.Empty;
            var roster=owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender);var state=publication.Challenges.GetValueOrDefault(captured.Generation);
            if(!SameRoster(captured,roster)||state is not null&&!SameRoster(state.Roster,roster))return Reject(roster,state,"Exile party membership changed before reservation");
            if(command is LocalExileClockCommand tick&&state?.Challenge!=tick.Challenge)
                return Reject(roster,state,"The Exile clock belongs to an old challenge");
            var mode=catalog.Get(roster!.Settings.SemiRaidMode);
            if(mode is null||!LocalExileEntryRules.AllowsMemberCount(mode,roster.Members.Length))return Reject(roster,state,"Exile requires a qualified party count");
            var participants=roster.Members.Select(m=>new Participant(m,reservations.Single(r=>r.Session==m.Identity.Session))).ToArray();
            foreach(var p in participants)
            {
                if(!p.Member.Identity.IsCurrent(false)||p.Account is not {Phase:LocalEntryPhase.Selected,Selected.Gameplay.Initialized:true}
                    ||p.Channel is not {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72,Ready:true}
                    ||!LocalSpecialChannelRules.Eligible(LocalSpecialChannelRules.Find(72)!,p.Account.Selected!,p.Channel.RelaxedClient110Admission))
                    return Reject(roster,state,"Every Exile member must retain the same qualified selected character");
                await entryStore.ValidateLocalCharacterAsync(p.Account,token);
            }
            bool leader=sender.Session.Id==roster.Leader;
            var actor=participants.Single(p=>p.Member.Identity==sender);
            if(command is LocalDungeonMoveCommand&&(!actor.Living||!leader&&participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader).Living))
                return Reject(roster,state,"A living member may move the party when its leader is down");
            if(command is LocalExileStartCommand or LocalExileFailCommand or LocalDungeonSelectCommand or LocalDungeonEnterCommand
                &&!leader)return Reject(roster,state,"Only the real party leader controls Exile progression");
            if(command is LocalExileStartCommand or LocalDungeonSelectCommand or LocalDungeonEnterCommand)
                if(participants.Any(p=>p.Snapshot.Get<LocalTownRecovery>()?.Current(p.Account!)==true))
                    return Reject(roster,state,"Every Exile member must confirm native town recovery before starting selecting or entering");
            if(command is LocalExileStartCommand)
            {
                if(state is not null&&state.Phase is LocalExilePhase.Armed or LocalExilePhase.Running or LocalExilePhase.Cleared)
                    return new(true,"StartReplay",null,roster,state,[]);
                if(participants.Any(p=>p.Run.Phase!=LocalDungeonPhase.Idle||!LocalPartyAuthority.Ready(p.Snapshot)))
                    return Reject(roster,state,"Every Exile member must be ready in the recruiting lobby");
                state=new(Guid.NewGuid(),mode.Mode,LocalExilePhase.Armed,roster,LocalDungeonState.Empty,ImmutableHashSet<uint>.Empty,
                    ImmutableDictionary<uint,LocalDungeonState>.Empty,0,mode.SourceHash);
                foreach(var p in participants)
                {
                    var assets=await ReadAssets(p,token);var counts=LocalExileEntryRules.Read(assets,mode.Rules.EntryCountDungeonId,_clock.GetUtcNow());
                    if(!mode.Rules.UnlimitedChallenges&&(counts.DailyUsed>=mode.Rules.DailyEntryLimit||counts.WeeklyUsed>=mode.Rules.WeeklyEntryLimit))
                        return Reject(roster,state,"Exile daily or weekly entry limit is exhausted");
                    var progress=LocalProgressionRules.RefreshFatigue(p.Account!.Selected!.Gameplay.Progression,_clock.GetUtcNow());
                    if(progress.Hp==0||progress.Fatigue<mode.Rules.NeedFatigue)return Reject(roster,state,"Exile requires a living player and full admission fatigue");
                }
                // Anchor the play clock to the countdown deadline, independent of timer polling or first entry.
                state=state with {StartedAtTimestamp=checked(_clock.GetTimestamp()+CountdownSeconds*_clock.TimestampFrequency)};
                var projections=participants.Select(p=>new LocalExileMemberProjection(p.Member.Identity,new LocalExileMemberOutcome("Started",p.Account!,null,
                    LocalDungeonState.Empty,Waiting(p.Channel!,mode)))).ToImmutableArray();
                Publish(reservations,owner,publication,state,projections,null,token);return new(true,"Started",null,roster,state,projections);
            }
            if(state is null||state.SourceHash!=mode.SourceHash)return Reject(roster,state,"No unchanged Exile challenge is active");
            if(state.Phase==LocalExilePhase.Armed)
            {
                if(command is LocalExileClockCommand)
                {
                    long now=_clock.GetTimestamp();
                    if(now<state.StartedAtTimestamp)return new(true,"ClockIgnored",null,roster,state,[]);
                    if(_clock.GetElapsedTime(state.StartedAtTimestamp,now).TotalSeconds>=mode.Rules.PlayTimeSeconds)
                        return await EndReserved(reservations,owner,publication,state,participants,mode,"Timeout",token);
                    var running=state with {Phase=LocalExilePhase.Running};
                    Publish(reservations,owner,publication,running,[],null,token);
                    return new(true,"Running",null,roster,running,[]);
                }
                if(command is LocalDungeonSelectCommand or LocalDungeonEnterCommand)
                    return Reject(roster,state,"The Exile start countdown is still active");
            }
            if(command is LocalDeathExpiryCommand expiry&&(actor.Run.RunId!=expiry.Run||actor.Run.DeathCycle!=expiry.Cycle||actor.Run.Death is null))
                return new(true,"DeathExpiryIgnored",null,roster,state,[]);
            if(command is LocalDeathExpiryCommand or LocalExileClockCommand)
            {
                if(await PartyDeathExpired(state,mode,participants,token))
                    return await EndReserved(reservations,owner,publication,state,participants,mode,"DeathExpired",token);
                if(command is LocalDeathExpiryCommand)
                    return new(true,"DeathExpiryIgnored",null,roster,state,[]);
            }
            if(state.Phase==LocalExilePhase.Running)
            {
                long observed=_clock.GetTimestamp();
                if(_clock.GetElapsedTime(state.StartedAtTimestamp,observed).TotalSeconds>=mode.Rules.PlayTimeSeconds)
                    return await EndReserved(reservations,owner,publication,state,participants,mode,"Timeout",token);
                if(state.Run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready&&!state.Run.DungeonCleared
                    &&state.Run.Definition is {} activeDungeon&&mode.GetDungeon(activeDungeon.Id) is {} dungeon
                    &&_clock.GetElapsedTime(state.DungeonStartedAtTimestamp,observed).TotalSeconds>=dungeon.TimeLimitSeconds)
                    return await EndReserved(reservations,owner,publication,state,participants,mode,"DungeonTimeout",token);
            }
            if(command is LocalDungeonBossConfirmationCommand confirmation)
            {
                if(confirmation.CompleteBody.IsDefaultOrEmpty||confirmation.CompleteBody.Length>4096||state.Run.Definition is null
                    ||!state.Run.DeadActors.Contains(confirmation.Actor))return Reject(roster,state,"Exile confirmation has no retained committed actor");
                foreach(var p in participants)
                {
                    var run=Project(state.Run,p.Account!,p.Run);var room=run.Room??run.Definition!.Start;
                    var assets=await ReadAssets(p,token);LocalExileEntryRules.Require(p.Account!,assets,state,mode,p.Member.Identity);
                    try{_=LocalDungeonCombatRules.ReadCommittedDeath(p.Account!,assets,run,room,confirmation.Actor);}
                    catch(InvalidDataException error){return Reject(roster,state,error.Message);}
                }
                return new(true,"BossConfirmed",null,roster,state,[]);
            }
            if(command is LocalOculusMovieCompletedCommand)
            {
                if(state.Phase!=LocalExilePhase.Cleared||rewardCatalog is null)return Reject(roster,state,"Exile reward requires a qualified complete challenge and prepared resource catalog");
                if(state.RewardsClaimed)return new(true,"RewardReplay",null,roster,state,[]);
                if(state.PendingRewards.IsEmpty)
                {
                    var rewards=ImmutableDictionary.CreateBuilder<ushort,LocalBlackExileRewardPlan>();var proofs=ImmutableDictionary.CreateBuilder<ushort,string>();
                    var now=_clock.GetUtcNow();
                    foreach(var p in participants)
                    {
                        var assets=await ReadAssets(p,token);proofs.Add(p.Member.Identity.Character,LocalExileClearRules.Proof(p.Account!,assets,state,mode,p.Member.Identity));
                        rewards.Add(p.Member.Identity.Character,rewardCatalog.Plan(mode.FinalDungeon.Dungeon.Id,0,random??Below,now) with {UnlimitedChallenges=mode.Rules.UnlimitedChallenges});
                    }
                    var frozen=state with {PendingRewards=rewards.ToImmutable(),RewardClearProofs=proofs.ToImmutable(),RewardPlannedAt=now};
                    Publish(reservations,owner,publication,frozen,[],null,token);return new(true,"RewardPlanned",null,roster,frozen,[]);
                }
                var plans=new List<Planned>();
                foreach(var p in participants)
                {
                    var assets=await ReadAssets(p,token);string proof=LocalExileClearRules.Proof(p.Account!,assets,state,mode,p.Member.Identity);
                    if(!state.RewardClearProofs.TryGetValue(p.Member.Identity.Character,out string? frozenProof)||frozenProof!=proof)
                        return Reject(roster,state,"Exile clear source changed after its reward plan was frozen");
                    var run=Project(state.Run,p.Account!,p.Run);var reward=state.PendingRewards[p.Member.Identity.Character];
                    var claim=LocalBlackExileRewardRules.PlanClaim(p.Account!,assets,state.Challenge,run,reward,state.RewardPlannedAt,proof);
                    LocalPartyDungeonMemberCommit? commit=claim.Ordinal==0?null:new(p.Account!,assets,claim.Character,claim.Assets);
                    plans.Add(new(p,new LocalExileMemberOutcome("RewardClaimed",p.Account!,assets,run),commit));
                }
                using var write=plans.Any(p=>p.Commit is not null)?await Prepare(plans,new(LocalExileWriteKind.Reward,state,mode,command,state.RewardPlannedAt,[]),token):null;
                var next=state with {RewardsClaimed=true};var results=plans.Select(p=>new LocalExileMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray();
                if(!Publish(reservations,owner,publication,next,results,write,token))return Reject(roster,state,"Exile reward transaction was rolled back; original plan retained");
                return new(true,"RewardClaimed",null,roster,next,results);
            }
            if(command is LocalExileClockCommand)
            {
                if(state.Phase!=LocalExilePhase.Running)return new(true,"ClockIgnored",null,roster,state,[]);
                bool loading=state.Run.Phase==LocalDungeonPhase.Loading&&_clock.GetElapsedTime(state.LoadingStartedAtTimestamp,_clock.GetTimestamp())>=LoadingTimeout;
                return !loading?new(true,"ClockIgnored",null,roster,state,[])
                    :await EndReserved(reservations,owner,publication,state,participants,mode,"Timeout",token);
            }
            if(command is LocalExileFailCommand)return await EndReserved(reservations,owner,publication,state,participants,mode,"Failed",token);
            if(state.Phase is LocalExilePhase.Failed or LocalExilePhase.Closed)return Reject(roster,state,"The Exile challenge has ended");
            if(command is LocalDungeonSettlementExitCommand exit)
            {
                if(exit.Action==2&&exit.Option==2&&exit.CompleteBody.Length==3&&exit.CompleteBody[0]==2&&exit.CompleteBody[1]==2&&exit.CompleteBody[2]<=1)
                    return new(true,"ChoicePreview",null,roster,state,[]);
                if(exit.Action!=1||exit.Option!=2||exit.CompleteBody.Length!=3||exit.CompleteBody[0]!=1||exit.CompleteBody[1]!=2||exit.CompleteBody[2]>1)
                    return Reject(roster,state,"Exile retreat requires the exact native action1 option2 request");
            }
            if(command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDungeonSettlementExitCommand)
            {
                if(!leader&&participants.Length>1)return Reject(roster,state,"Only the party leader may retreat the cohort");
                if(!actor.Living&&participants.Length>1)
                {
                    if(!await PartyDeathExpired(state,mode,participants,token))
                        return Reject(roster,state,"The leader's personal death return cannot withdraw the other members");
                    return await EndReserved(reservations,owner,publication,state,participants,mode,"DeathExpired",token);
                }
                return await ReturnReserved(reservations,owner,publication,state,participants,mode,"Retreated",state.Phase,token);
            }
            if(command is LocalDungeonSelectCommand select)
            {
                if(state.Phase==LocalExilePhase.Cleared||state.Run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready&&!state.Run.DungeonCleared)
                    return Reject(roster,state,"A retained Exile dungeon is still active");
                var available=LocalExileProgressionRules.Available(mode,state.ClearedDungeons);
                if(select.Target!=0&&!available.Contains(select.Target))return Reject(roster,state,"The requested Exile dungeon is locked by the native role0 and fortress gates");
                var selected=new LocalDungeonState(Guid.Empty,0,0,LocalDungeonPhase.Selecting,-72,available){SharedPartyGeneration=roster.Generation,PartyMemberCount=checked((byte)participants.Length)};
                var next=state with {Run=selected,Loaded=ImmutableHashSet<Guid>.Empty};
                var results=participants.Select(p=>new LocalExileMemberProjection(p.Member.Identity,new LocalDungeonOutcome(
                    select.Target==0?LocalDungeonStatus.SelectorOpened:LocalDungeonStatus.SelectorAcknowledged,p.Account!,Project(selected,p.Account!,null),true))).ToImmutableArray();
                Publish(reservations,owner,publication,next,results,null,token);return new(true,"SelectorOpened",null,roster,next,results);
            }
            if(command is LocalDungeonEnterCommand enter)
            {
                if(state.Run.Phase==LocalDungeonPhase.Loading&&state.Run.RequestedDungeon==enter.Dungeon
                    &&enter.NormalOptions&&!enter.TrainingOptions&&enter.QuestHint==0&&enter.Difficulty==4&&enter.ChallengeStage==0)
                    return new(true,"EntryReplay",null,roster,state,[new(sender,new LocalDungeonOutcome(LocalDungeonStatus.EntryReplay,
                        participants.Single(p=>p.Member.Identity==sender).Account!,participants.Single(p=>p.Member.Identity==sender).Run))]);
                if(state.Phase==LocalExilePhase.Cleared||state.Run.Phase!=LocalDungeonPhase.Selecting||!enter.NormalOptions||enter.TrainingOptions
                    ||enter.QuestHint!=0||enter.Difficulty!=4||enter.ChallengeStage!=0||!state.Run.Permissions.Contains(enter.Dungeon)
                    ||mode.GetDungeon(enter.Dungeon) is not {} source||participants.Any(p=>p.Run.Death is not null)
                    ||participants.Length>1&&participants.Any(p=>!(peerReady??LocalPartyPeerState.Ready)(p.Member.Identity)))
                    return Reject(roster,state,"Exile entry lacks its prepared selector options or real peer cohort");
                var now=_clock.GetUtcNow();Guid runId=Guid.NewGuid();uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
                int first=participants.Max(p=>p.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
                var allocation=new LocalDungeonActorSpace(sender.Session.Id,first).Reserve(sender.Session.Id,source.Dungeon);
                var memberCharacters=roster.Members.Select(m=>m.Identity.Character).ToImmutableArray();
                var run=new LocalDungeonState(Guid.Empty,0,0,LocalDungeonPhase.Loading,-72,state.Run.Permissions,source.Dungeon,seed)
                {RunId=runId,RequestedDungeon=enter.Dungeon,SharedPartyGeneration=roster.Generation,PartyMemberCount=checked((byte)participants.Length),
                    ActorFirst=allocation.First,Room=source.Dungeon.Start,Visited=ImmutableHashSet.Create((source.Dungeon.Start.X,source.Dungeon.Start.Y)),
                    StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp(),ExileEntry=new(state.Challenge,mode.Mode,roster.Generation,mode.SourceHash,runId,
                        source.Dungeon.Id,source.Dungeon.ResourceHash,memberCharacters)};
                var next=state with {Run=run,
                    LoadingStartedAtTimestamp=_clock.GetTimestamp(),DungeonStartedAtTimestamp=_clock.GetTimestamp(),
                    RoomGeneration=checked(state.RoomGeneration+1),Loaded=ImmutableHashSet<Guid>.Empty,
                    Admitted=true,LastRunId=runId,CoinsUsed=0};
                var plans=new List<Planned>();
                foreach(var p in participants)
                {
                    var account=p.Account!;var assets=await ReadAssets(p,token);var projected=Project(run,account,null);
                    LocalPartyDungeonMemberCommit? commit=null;
                    if(!state.Admitted){var admission=LocalExileEntryRules.Plan(account,assets,state,mode,p.Member.Identity,now);commit=new(account,assets,admission.Character,admission.Assets);}
                    else LocalExileEntryRules.Require(account,assets,state,mode,p.Member.Identity);
                    plans.Add(new(p,new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,projected,true)
                        {Assets=assets,ActorSpace=new(p.Member.Identity.Session.Id,allocation.Next.NextActor)},commit));
                }
                using var write=state.Admitted?null:await Prepare(plans,new(LocalExileWriteKind.Admission,state,mode,command,now,[]),token);
                var results=plans.Select(p=>new LocalExileMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray();
                if(!Publish(reservations,owner,publication,next,results,write,token))return Reject(roster,state,"Exile admission transaction was rolled back");
                return new(true,"EntryStarted",null,roster,next,results);
            }
            if(state.Run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))return Reject(roster,state,"No Exile dungeon is active");
            if(state.Run.Phase==LocalDungeonPhase.Loading&&_clock.GetElapsedTime(state.LoadingStartedAtTimestamp,_clock.GetTimestamp())>=LoadingTimeout)
                return await EndReserved(reservations,owner,publication,state,participants,mode,"LoadingExpired",token);
            if(participants.Any(p=>p.Run.RunId!=state.Run.RunId||p.Run.ExileEntry?.Matches(p.Run)!=true))return Reject(roster,state,"An Exile member projection lost its admitted source");
            bool loadedCommand=command is LocalDungeonLoadedCommand;
            if(loadedCommand&&state.Run.Phase==LocalDungeonPhase.Loading)
            {
                var loaded=state.Loaded.Add(sender.Session.Id);
                if(loaded.Count<participants.Length)
                {
                    var pending=state with {Loaded=loaded};Publish(reservations,owner,publication,pending,[],null,token);
                    var p=participants.Single(p=>p.Member.Identity==sender);return new(true,"LoadingPending",null,roster,pending,
                        [new(sender,new LocalDungeonOutcome(LocalDungeonStatus.LoadReplay,p.Account!,p.Run))]);
                }
                state=state with {Loaded=loaded};
            }
            if(command is LocalDungeonDeathCommand report)
            {
                var attributed=participants.SingleOrDefault(p=>p.Member.Identity.Character==report.ReportedOwnerKey);
                var producer=attributed??participants.Single(p=>p.Member.Identity==sender);
                bool replay=report.ActorKey<ushort.MaxValue&&state.Run.DeadActors.Contains((ushort)report.ActorKey);
                if(state.Run.Phase!=LocalDungeonPhase.Ready||!LocalDungeonCombatRules.BodyMatches(report)
                    ||!report.GmAuthorized&&attributed is null&&report.ReportedOwnerKey!=ushort.MaxValue
                    ||!replay&&(producer.Run.Death is not null||producer.Account!.Selected!.Gameplay.Progression.Hp==0))
                    return Reject(roster,state,"Exile combat must retain its current real living source and complete native body");
            }
            if(command is LocalDungeonMoveCommand&&state.Loaded.Count!=participants.Length)return Reject(roster,state,"Every real Exile member must finish loading before moving");
            int usedCoins=state.CoinsUsed;
            LocalRevivalAllowance? sharedAllowance=null;
            if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand)
            {
                bool checkSpend=command is LocalCoinRevivalCommand;
                if(checkSpend&&LocalRevivalRules.Due(actor.Run,Stopwatch.GetTimestamp(),Stopwatch.Frequency))
                    return Reject(roster,state,"The player's revival window has expired");
                try
                {
                    usedCoins=0;string prefix=$"revive:{state.Run.RunId:N}:";
                    foreach(var p in participants)
                    {
                        var assets=await ReadAssets(p,token);
                        foreach(var receipt in assets.Receipts.Where(pair=>pair.Key.StartsWith(prefix,StringComparison.Ordinal)).Select(pair=>pair.Value))
                        {
                            if(receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Result!="coin:-1;hp/mp:maximum"||!receipt.Grants.IsEmpty)
                                throw new InvalidDataException("Exile revival limit has an invalid committed coin source");
                            usedCoins=checked(usedCoins+1);
                        }
                    }
                    sharedAllowance=new(mode.GetDungeon(state.Run.Definition!.Id)!.SourceCoinLimit,usedCoins);
                    if(checkSpend&&sharedAllowance.Value.Remaining==0)
                        return Reject(roster,state,"The current Exile dungeon shared revival coin limit is exhausted");
                }
                catch(InvalidDataException) when(!checkSpend){}
            }
            var eventPlans=new List<Planned>();
            bool personal=command is LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDeathExpiryCommand;
            foreach(var p in participants)
            {
                if(personal&&p.Member.Identity!=sender)continue;
                var before=await ReadAssets(p,token);LocalExileEntryRules.Require(p.Account!,before,state,mode,p.Member.Identity);
                if(command is LocalDungeonMoveCommand&&!p.Living)
                {
                    if(p.Account!.Selected!.Gameplay.Progression.Hp!=0||!LocalRevivalRules.HasCommittedPlayerDeath(before,p.Run))
                        return Reject(roster,state,"Exile spectator movement requires a committed player death");
                    continue;
                }
                var capture=new LocalExilePlanningStore(assetsStore);var executor=eventPlannerFactory(capture);
                var effect=await executor.ExecuteAsync(command,new(p.Member.Identity.Session.Id,p.Snapshot),token);
                using var prepared=effect.Prepared;var outcome=(prepared?.Success??effect).Outcome;
                if(outcome is null||outcome.Status is "Rejected" or "PersistenceFailure")return Reject(roster,state,outcome?.Status??"Exile planner returned no outcome");
                if(outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Dead} deathOutcome&&sharedAllowance is not null)
                    outcome=deathOutcome with {SharedCoinAllowance=sharedAllowance};
                eventPlans.Add(new(p,outcome,capture.Plan){BattlePassCombat=capture.BattlePassCombat,PetGrowth=capture.PetGrowth});
            }
            var sourcePlan=eventPlans.FirstOrDefault(p=>p.Participant.Member.Identity.Session.Id==roster.Leader)??eventPlans[0];
            var canonical=Run(sourcePlan.Outcome)??state.Run;
            if(personal)canonical=state.Run;
            if(command is LocalDungeonMoveCommand&&sourcePlan.Outcome is LocalDungeonOutcome moved)
                foreach(var p in participants.Where(p=>!p.Living))
                {
                    if(canonical.Definition?.RoomFatigueCost!=0)return Reject(roster,state,"Exile spectator movement requires a zero-cost room");
                    eventPlans.Add(new(p,new LocalDungeonOutcome(moved.Result,p.Account!,Project(canonical,p.Account!,p.Run),moved.Apply),null));
                }
            var nextState=state with {Run=canonical,Loaded=loadedCommand?participants.Select(p=>p.Member.Identity.Session.Id).ToImmutableHashSet():state.Loaded};
            if(command is LocalCoinRevivalCommand&&sourcePlan.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Revived})
                nextState=nextState with {CoinsUsed=checked(usedCoins+1)};
            if(command is LocalDungeonMoveCommand&&canonical.Phase==LocalDungeonPhase.Loading)nextState=nextState with
                {Loaded=ImmutableHashSet<Guid>.Empty,RoomGeneration=checked(state.RoomGeneration+1),LoadingStartedAtTimestamp=_clock.GetTimestamp()};
            if(!personal)
                foreach(var plan in eventPlans)
                {
                    var local=Run(plan.Outcome)??plan.Participant.Run;
                    if(local.DeadActors.SetEquals(canonical.DeadActors)==false||local.ClearedRooms.SetEquals(canonical.ClearedRooms)==false
                        ||local.DungeonCleared!=canonical.DungeonCleared||local.Room?.MapId!=canonical.Room?.MapId||local.Phase!=canonical.Phase)
                        return Reject(roster,state,"Exile members produced conflicting canonical event plans");
                }
            bool subCleared=canonical.DungeonCleared&&!state.ClearedDungeons.Contains(canonical.Definition!.Id);
            if(subCleared)
            {
                nextState=nextState with {ClearedDungeons=state.ClearedDungeons.Add(canonical.Definition!.Id),Runs=state.Runs.SetItem(canonical.Definition.Id,canonical)};
                var clearedSource=mode.GetDungeon(canonical.Definition.Id)!;
                if(clearedSource is {Kind:0,Slot:1})nextState=nextState with {PassiveBuffRate=mode.SharedRules.SubDungeonPassiveBuffRate};
                if(clearedSource is {Kind:0,Slot:2})nextState=nextState with {ActiveBuffRate=mode.SharedRules.SubDungeonActiveBuffRate};
                if(canonical.Definition.Id==mode.FinalDungeon.Dungeon.Id)nextState=nextState with {Phase=LocalExilePhase.Cleared};
            }
            if(subCleared&&nextState.Phase!=LocalExilePhase.Cleared)
                foreach(var plan in eventPlans)
                {
                    // Reuse the ordinary loaded-run return recovery policy in
                    // the same committed death transaction before lobby teardown.
                    if(plan.Commit is not {} commit)throw new InvalidDataException("Exile subclear omitted its complete member death plan");
                    plan.Commit=commit with {Character=LocalExileRecoveryRules.Character(commit.Character)};
                }
            using var eventWrite=eventPlans.Any(p=>p.Commit is not null)?await Prepare(eventPlans,
                new(personal?LocalExileWriteKind.Personal:LocalExileWriteKind.Event,state,mode,command,_clock.GetUtcNow(),[]),token):null;
            var memberResults=eventPlans.Select(p=>new LocalExileMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray();
            if(subCleared&&nextState.Phase!=LocalExilePhase.Cleared)
            {
                memberResults=eventPlans.Select(p=>new LocalExileMemberProjection(p.Participant.Member.Identity,p.Outcome)
                {Followup=new LocalRevivalOutcome(LocalRevivalStatus.Returned,OutcomeAccount(p.Outcome),OutcomeAssets(p.Outcome),LocalDungeonState.Empty,true)
                    {Channel=Waiting(p.Participant.Channel!,mode),CancelledSelector=true,
                        Recovery=Recovery(OutcomeAccount(p.Outcome),canonical.RunId)}}).ToImmutableArray();
            }
            if(!Publish(reservations,owner,publication,nextState,memberResults,eventWrite,token))return Reject(roster,state,"Exile complete event transaction was rolled back");
            return new(true,subCleared?nextState.Phase==LocalExilePhase.Cleared?"Cleared":"SubDungeonCleared":personal?sourcePlan.Outcome.Status:
                command is LocalDungeonLoadedCommand?"Loaded":command is LocalDungeonMoveCommand?"RoomStarted":sourcePlan.Outcome.Status,null,roster,nextState,
                memberResults,loadedCommand&&canonical.Phase==LocalDungeonPhase.Ready);
        }
        catch(InvalidDataException error){return Reject(captured,prior,error.Message);}
        catch(LocalEntryPersistenceException){return Reject(captured,prior,"Exile transaction preparation was rolled back");}
        finally{foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }
    private async Task<LocalExileResult> CloseCapturedAsync(LocalExileState captured,string status,CancellationToken token)
    {
        if(captured.Phase==LocalExilePhase.Cleared&&!captured.RewardsClaimed&&rewardCatalog is not null
            &&captured.Roster.Members.FirstOrDefault(m=>m.Identity.Session.Id==captured.Roster.Leader&&m.Identity.IsCurrent(false)) is {} leader)
        {
            var pending=await ExecuteCoreAsync(leader.Identity,new LocalOculusMovieCompletedCommand(),token);
            if(pending.Status=="RewardPlanned")await ExecuteCoreAsync(leader.Identity,new LocalOculusMovieCompletedCommand(),token);
        }
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Roster.Members.Select(m=>m.Identity.Session).Where(s=>s.Snapshot.Active).Append(world.Owner).OrderBy(s=>s.Id))
                reservations.Add(await session.ReserveAsync(token));
            var owner=reservations.Single(r=>r.Session==world.Owner);var publication=owner.Snapshot.Get<LocalExileWorldState>()??LocalExileWorldState.Empty;
            if(!publication.Challenges.TryGetValue(captured.Roster.Generation,out var current)||current.Challenge!=captured.Challenge)
                return new(true,"CloseReplay",null,captured.Roster,captured,[]);
            var mode=catalog.Get(current.Mode)!;var participants=current.Roster.Members.Where(m=>m.Identity.IsCurrent(false)
                &&reservations.Any(r=>r.Session==m.Identity.Session)).Select(m=>new Participant(m,reservations.Single(r=>r.Session==m.Identity.Session))).ToArray();
            return await EndReserved(reservations,owner,publication,current,participants,mode,status,token);
        }
        finally{foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }
    private Task<LocalExileResult> EndReserved(List<SessionReservation> reservations,SessionReservation owner,LocalExileWorldState publication,
        LocalExileState state,Participant[] participants,LocalExileModeDefinition mode,string status,CancellationToken token)
        =>ReturnReserved(reservations,owner,publication,state,participants,mode,status,status=="Closed"?LocalExilePhase.Closed:LocalExilePhase.Failed,token);
    private async Task<LocalExileResult> ReturnReserved(List<SessionReservation> reservations,SessionReservation owner,LocalExileWorldState publication,
        LocalExileState state,Participant[] participants,LocalExileModeDefinition mode,string status,LocalExilePhase phase,CancellationToken token)
    {
        var next=state with {Phase=phase,Run=LocalDungeonState.Empty,Loaded=ImmutableHashSet<Guid>.Empty};var plans=new List<Planned>();
        foreach(var p in participants)
        {
            var assets=await ReadAssets(p,token);var character=state.Admitted?LocalExileRecoveryRules.Character(p.Account!.Selected!):p.Account!.Selected!;
            bool changed=character!=p.Account.Selected;
            Guid retiredRun=p.Run.RunId!=Guid.Empty?p.Run.RunId:state.Run.RunId!=Guid.Empty?state.Run.RunId:state.LastRunId;
            var point=owner.Snapshot.Get<LocalPartyWorldState>()?.For(p.Member.Identity) is null?mode.Rules.RecruitingArea:mode.Rules.WaitingArea;
            plans.Add(new(p,new LocalRevivalOutcome(LocalRevivalStatus.Returned,p.Account,assets,LocalDungeonState.Empty,true)
                {Channel=LocalBlackExileLobbyRules.Return(p.Channel!,p.Member.Identity.Character,new(point.Town,point.Area,point.X,point.Y,5)),CancelledSelector=true,
                    Recovery=state.Admitted&&retiredRun!=Guid.Empty?Recovery(p.Account,retiredRun):null},changed?new(p.Account,assets,character,assets):null));
        }
        using var write=plans.Any(p=>p.Commit is not null)?await Prepare(plans,new(LocalExileWriteKind.Return,state,mode,new LocalExileFailCommand(),_clock.GetUtcNow(),[]),token):null;
        var results=plans.Select(p=>new LocalExileMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray();
        if(!Publish(reservations,owner,publication,next,results,write,token))return Reject(state.Roster,state,"Exile return recovery transaction was rolled back");
        return new(true,status,null,state.Roster,next,results);
    }
    private async ValueTask<IPreparedLocalPartyDungeonWrite> Prepare(List<Planned> plans,LocalExileWritePlan source,CancellationToken token)
    {
        var commits=ImmutableArray.CreateBuilder<LocalExileMemberCommit>(plans.Count);
        foreach(var plan in plans)
        {
            var p=plan.Participant;var commit=plan.Commit;
            if(commit is null){var assets=await ReadAssets(p,token);commit=new(p.Account!,assets,p.Account!.Selected!,assets);}
            commits.Add(new(p.Member.Identity,commit.Expected,commit.Before,commit.Character,commit.Assets,p.Run,Run(plan.Outcome)??p.Run)
                {BattlePassCombat=plan.BattlePassCombat,PetGrowth=plan.PetGrowth});
        }
        var batch=source with {Members=commits.ToImmutable()};LocalExileWriteRules.Validate(batch);
        var write=await exileStore.PrepareExileAsync(batch,token);
        try
        {
            if(write.ProposedMembers.Length!=plans.Count)throw new InvalidDataException("Exile store omitted a frozen member");
            for(int i=0;i<plans.Count;i++)
            {
                var expected=batch.Members[i];var proposed=write.ProposedMembers[i];var adapter=new Proposed(proposed);
                LocalPreparedGameplayProof.Validate(adapter,expected.Expected,expected.Before,expected.Character,expected.Assets);
                plans[i].Outcome=Account(plans[i].Outcome,proposed.Account,proposed.Assets);
            }
            return write;
        }
        catch{write.Dispose();throw;}
    }
    private static LocalDungeonState? Run(IModuleOutcome outcome)=>outcome switch
    {LocalDungeonOutcome d=>d.Run,LocalDungeonCombatOutcome d=>d.Run,LocalRevivalOutcome d=>d.Run,_=>null};
    private static IModuleOutcome Account(IModuleOutcome outcome,LocalAccountSnapshot account,LocalAssetsSnapshot assets)=>outcome switch
    {LocalDungeonOutcome d=>d with {Account=account,Assets=assets},LocalDungeonCombatOutcome d=>d with {Account=account,Assets=assets},
        LocalRevivalOutcome d=>d with {Account=account,Assets=assets},LocalExileMemberOutcome d=>d with {Account=account,Assets=assets},
        _=>throw new InvalidDataException("Exile prepared outcome has no complete gameplay projection")};
    private static LocalAccountSnapshot OutcomeAccount(IModuleOutcome outcome)=>outcome switch
    {LocalDungeonOutcome d=>d.Account,LocalDungeonCombatOutcome d=>d.Account,LocalRevivalOutcome d=>d.Account,LocalExileMemberOutcome d=>d.Account,
        _=>throw new InvalidDataException("Exile event has no projected account")};
    private static LocalAssetsSnapshot? OutcomeAssets(IModuleOutcome outcome)=>outcome switch
    {LocalDungeonOutcome d=>d.Assets,LocalDungeonCombatOutcome d=>d.Assets,LocalRevivalOutcome d=>d.Assets,LocalExileMemberOutcome d=>d.Assets,_=>null};
    private static uint Below(uint bound)
    {
        if(bound==0)throw new InvalidDataException("Exile random selection bound is zero");ulong limit=(1UL<<32)/bound*bound;uint value;
        do{value=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));}while(value>=limit);return value%bound;
    }
    private async Task<LocalAssetsSnapshot> ReadAssets(Participant p,CancellationToken token)
    {var assets=p.Assets;if(assets is null||!assets.Current(p.Account!))assets=await assetsStore.ReadAssetsAsync(p.Account!,token);LocalAssetsRules.Validate(assets,p.Account!);return assets;}
    private async Task<bool> PartyDeathExpired(LocalExileState state,LocalExileModeDefinition mode,Participant[] members,CancellationToken token)
    {
        long now=Stopwatch.GetTimestamp();
        if(state.Phase!=LocalExilePhase.Running||state.Run.Phase!=LocalDungeonPhase.Ready||state.Run.DungeonCleared
            ||members.Any(p=>p.Run.RunId!=state.Run.RunId||p.Run.Phase!=LocalDungeonPhase.Ready||p.Run.ExileEntry?.Matches(p.Run)!=true
                ||p.Account!.Selected!.Gameplay.Progression.Hp!=0||!LocalRevivalRules.Due(p.Run,now,Stopwatch.Frequency)))return false;
        foreach(var p in members)
        {
            var assets=await ReadAssets(p,token);
            LocalExileEntryRules.Require(p.Account!,assets,state,mode,p.Member.Identity);
            if(!LocalRevivalRules.HasCommittedPlayerDeath(assets,p.Run))return false;
        }
        return true;
    }
    private static LocalDungeonState Project(LocalDungeonState run,LocalAccountSnapshot account,LocalDungeonState? personal)=>run with
    {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,RewardLevel=account.Selected.Level,
        Death=personal?.Death,DeathCycle=personal?.DeathCycle??0,LastRevived=personal?.LastRevived??false};
    private static LocalChannelState Waiting(LocalChannelState channel,LocalExileModeDefinition mode)=>channel with
    {Position=new(mode.Rules.WaitingArea.Town,mode.Rules.WaitingArea.Area,mode.Rules.WaitingArea.X,mode.Rules.WaitingArea.Y,5),PendingPlacement=false};
    private static LocalTownRecovery Recovery(LocalAccountSnapshot account,Guid retiredRun)
        =>new(account.OwnerGuid,account.Epoch,account.Selected!.Id,retiredRun){RaidChannel=72};
    private static bool SameRoster(LocalPartyRoster expected,LocalPartyRoster? actual)=>actual is not null&&expected.Id==actual.Id
        &&expected.Generation==actual.Generation&&expected.Version==actual.Version&&expected.Leader==actual.Leader&&expected.Members.SequenceEqual(actual.Members)
        &&expected.Settings.Same(actual.Settings);
    private static bool Publish(List<SessionReservation> reservations,SessionReservation owner,LocalExileWorldState old,LocalExileState state,
        ImmutableArray<LocalExileMemberProjection> members,IPreparedLocalPartyDungeonWrite? write,CancellationToken token)
    {
        var publication=old with {Challenges=state.Phase==LocalExilePhase.Closed?old.Challenges.Remove(state.Roster.Generation):old.Challenges.SetItem(state.Roster.Generation,state)};
        IModuleOutcome? Outcome(SessionReservation reservation)
        {
            var member=members.FirstOrDefault(m=>m.Identity.Session==reservation.Session);
            return member?.Followup is {} followup?new LocalExileFollowupPublication(member.Outcome,followup):member?.Outcome;
        }
        var effects=reservations.Select(r=>r==owner?new CommandEffect("LocalExile",new LocalExilePublication([publication])):
            new CommandEffect("LocalExile",Outcome(r))).ToArray();
        return SessionCoordination.TryCommit(reservations,effects,()=>{try{write?.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token) is not null;
    }
    private static LocalExileResult Reject(LocalPartyRoster? roster,LocalExileState? state,string reason)=>new(false,"Rejected",reason,roster,state,[]);
    private sealed record Participant(LocalPartyMember Member,SessionReservation Reservation)
    {
        public SessionSnapshot Snapshot=>Reservation.Snapshot;public LocalAccountSnapshot? Account=>Snapshot.Get<LocalAccountSnapshot>();
        public LocalAssetsSnapshot? Assets=>Snapshot.Get<LocalAssetsSnapshot>();public LocalChannelState? Channel=>Snapshot.Get<LocalChannelState>();
        public LocalDungeonState Run=>Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public bool Living=>Run.Death is null&&Account!.Selected!.Gameplay.Progression.Hp!=0;
    }
    private sealed class Planned(Participant participant,IModuleOutcome outcome,LocalPartyDungeonMemberCommit? commit)
    {public Participant Participant {get;}=participant;public IModuleOutcome Outcome {get;set;}=outcome;public LocalPartyDungeonMemberCommit? Commit {get;set;}=commit;
        public LocalBattlePassCombatProof? BattlePassCombat {get;init;}public LocalPetGrowthPlan? PetGrowth {get;init;}}
    private sealed class Proposed(LocalPartyDungeonMemberResult result) : IPreparedLocalAssetsWrite
    {public LocalAccountSnapshot ProposedAccount=>result.Account;public LocalAssetsSnapshot ProposedAssets=>result.Assets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>result.BattlePassProgress;
        public void Commit()=>throw new InvalidOperationException("Only the whole Exile transaction can commit");public void Dispose() { }}
}

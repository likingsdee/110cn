using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Reservations use the existing topology owner and original player queues, before one durable commit.</summary>
public sealed partial class LocalEvildomWarCoordinator(LocalPartyWorld world,ILocalEntryStore entryStore,
    ILocalAssetsStore assetsStore,ILocalEvildomWarStore warStore,ILocalEvildomWarCatalog catalog,
    TimeProvider? timeProvider=null,Func<LocalPartyIdentity,bool>? peerReady=null,LocalEvildomWarCombatServices? combat=null,
    ILocalEvildomWarRewardCatalog? rewards=null)
{
    public bool UnlimitedChallenges=>catalog.Rules.UnlimitedChallenges;
    private readonly TimeProvider _clock=timeProvider??TimeProvider.System;
    public ILocalQuestCatalog CombatQuests=>combat?.Quests??throw new InvalidOperationException("Evildom combat services are unavailable");
    public static TimeSpan CountdownDuration {get;}=TimeSpan.FromSeconds(5);
    public static TimeSpan LoadingTimeout {get;}=TimeSpan.FromSeconds(45);

    public LocalEvildomWarRuntime? For(LocalPartyIdentity identity)=>identity.IsCurrent(false)&&ForSession(identity.Session.Id) is {} runtime
        &&runtime.Roster.Members.Any(m=>m.Identity==identity)?runtime:null;
    public LocalEvildomWarRuntime? ForSession(Guid sessionId)=>world.Owner.Snapshot.Active?
        (world.Owner.Snapshot.Get<LocalEvildomWarWorldState>()??LocalEvildomWarWorldState.Empty).Challenges.Values
            .FirstOrDefault(c=>c.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId)):null;
    public bool Contains(Guid sessionId)=>ForSession(sessionId) is not null;
    private bool PeerReady(LocalPartyIdentity identity)=>(peerReady??LocalPartyPeerState.Ready)(identity);
    public Task<LocalEvildomWarResult> CloseAsync(Guid sessionId,CancellationToken token=default)
        =>AbortAsync(r=>r.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId),"Closed",token);
    public Task<LocalEvildomWarResult> ExpireAsync(Guid sceneRunId,long roomGeneration,CancellationToken token=default)
        =>AbortAsync(r=>r.Run.RunId==sceneRunId&&r.RoomGeneration==roomGeneration&&LoadingExpired(r),"LoadingExpired",token);

    public async Task<LocalEvildomWarResult> ExecuteAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token=default,LocalEvildomWarSceneScope? sceneScope=null)
    {
        var captured=world.For(sender);
        var capturedRuntime=ForSession(sender.Session.Id);
        var receivedScope=sceneScope??(capturedRuntime is null?null:new LocalEvildomWarSceneScope(capturedRuntime.ChallengeId,capturedRuntime.Run.RunId,capturedRuntime.RoomGeneration));
        if(sender.SemiRaidType!=5||sender.Channel!=54||captured is null)
            return capturedRuntime is null||!capturedRuntime.Roster.Members.Any(m=>m.Identity==sender)
                ?Rejected(captured,"No current type54 semiraid party belongs to this identity"):
                (await AbortAsync(r=>r.ChallengeId==capturedRuntime.ChallengeId,"CohortChanged",token)) with
                    {Accepted=false,Reason="The admitted type54 selection no longer belongs to the party"};
        if(command is not (LocalEvildomWarStartCommand or LocalEvildomWarFailCommand or LocalEvildomWarClockCommand or LocalEvildomWarRetreatCommand or LocalDungeonDeathCommand or LocalEvildomWarRewardClaimCommand
            or LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand
            or LocalDungeonMoveCommand or LocalDungeonSceneControlCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonBossConfirmationCommand))
            return Rejected(captured,"The challenge lifecycle does not admit this command");
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Members.Concat(capturedRuntime?.Roster.Members??[]).Select(m=>m.Identity.Session)
                .Append(world.Owner).Distinct().OrderBy(s=>s.Id))
            {
                try {reservations.Add(await session.ReserveAsync(token));}
                catch(OperationCanceledException) when(!token.IsCancellationRequested&&session!=world.Owner&&!session.Snapshot.Active)
                { }
            }
            token.ThrowIfCancellationRequested();
            var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalEvildomWarWorldState>()??LocalEvildomWarWorldState.Empty;
            var roster=owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender);
            var previous=state.Challenges.GetValueOrDefault(captured.Generation);
            if(command is not (LocalEvildomWarStartCommand or LocalEvildomWarClockCommand)
                &&(receivedScope is null||previous is null||receivedScope.ChallengeId!=previous.ChallengeId
                    ||receivedScope.SceneRunId!=previous.Run.RunId||receivedScope.RoomGeneration!=previous.RoomGeneration))
                return Rejected(roster,"The received command belongs to an obsolete challenge scene or room");
            if(command is LocalEvildomWarClockCommand scopedClock&&previous?.ChallengeId!=scopedClock.ChallengeId)
                return Rejected(roster,"The clock does not belong to the frozen challenge");
            if(!SameRoster(captured,roster)||previous is not null&&!SameRoster(previous.Roster,roster))
                return previous is null?Rejected(roster,"The frozen party roster changed before reservation"):
                    await AbortRejectedAsync(previous,owner,state,reservations,"CohortChanged","The admitted roster changed",token);
            if(roster!.Members.Any(m=>reservations.All(r=>r.Session!=m.Identity.Session)))
                return previous is null?Rejected(roster,"A frozen party member disconnected before reservation"):
                    await AbortRejectedAsync(previous,owner,state,reservations,"PeerDisconnected","A frozen party member disconnected",token);
            if(command is not (LocalEvildomWarFailCommand or LocalDungeonMoveCommand or LocalDungeonLoadedCommand or LocalDungeonSceneControlCommand or LocalDungeonDeathCommand or LocalEvildomWarRewardClaimCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonBossConfirmationCommand)&&roster.Leader!=sender.Session.Id)
                return Rejected(roster,"Only the frozen leader may control the challenge");
            var mode=previous?.Mode??catalog.Get(roster.Settings.SemiRaidMode);
            if(mode is null||!roster.Settings.Valid||roster.Settings.SemiRaidType!=5||roster.Settings.SemiRaidMode!=mode.Mode
                ||roster.Settings.Capacity!=mode.MemberCount||roster.Members.Length!=mode.MemberCount
                ||catalog.Get(mode.Mode)?.SourceHash!=mode.SourceHash)
                return Rejected(roster,"The complete real roster and frozen resource mode are required");
            var participants=roster.Members.Select(m=>new Participant(m,reservations.Single(r=>r.Session==m.Identity.Session))).ToArray();
            foreach(var p in participants)
            {
                if(!p.Member.Identity.IsCurrent(false)||p.Member.Identity.SemiRaidType!=5||p.Member.Identity.Channel!=54
                    ||p.Account is not {Phase:LocalEntryPhase.Selected,Selected:{} character}
                    ||character.Level<mode.MinimumLevel||p.Channel is not {Ready:true,Position:{Town:67,Area:2}}
                    ||previous is null&&!LocalEvildomWarPartyRules.Ready(p.Snapshot,54)
                    ||previous is not null&&(!MatchesMember(previous,p)||!SameProjection(previous,p)))
                    return previous is null?Rejected(roster,"Every real member must retain the qualified waiting-area selection"):
                        await AbortRejectedAsync(previous,owner,state,reservations,"ProjectionChanged","A real member lost its admitted selection or canonical projection",token);
                try {await entryStore.ValidateLocalCharacterAsync(p.Account,token);}
                catch(LocalEntryLeaseException)
                {
                    p.Member.Identity.Session.Cancel();await p.Reservation.DisposeAsync();reservations.Remove(p.Reservation);
                    return previous is null?Rejected(roster,"A frozen durable character lease was replaced"):
                        await AbortRejectedAsync(previous,owner,state,reservations,"PeerLeaseLost","A frozen durable character lease was replaced",token);
                }
            }

            if(previous is not null&&LoadingExpired(previous))
                return await AbortRejectedAsync(previous,owner,state,reservations,"LoadingExpired","The shared room loading deadline expired",token);
            if(previous?.Progress is {Completed:false} active&&LocalEvildomWarProgressRules.RemainingSeconds(active,_clock.GetTimestamp())==0)
            {
                var expired=await AbortReservedAsync(previous,owner,state,reservations,"ChallengeExpired",token);
                return command is LocalEvildomWarClockCommand?expired:expired with {Accepted=false,Reason="The challenge clock expired"};
            }

            if(command is LocalEvildomWarFailCommand&&previous is not null)
            {
                if(previous.Progress is {Completed:true}&&!previous.RewardsReleased)
                    return Rejected(roster,"The committed final scene is retained until its frozen reward is claimed");
                if(participants.Any(p=>p.Run.Death is not null)&&!PartyDeathExpired(participants))
                    return Rejected(roster,"A death report cannot retire this challenge while the party can continue");
                return await AbortReservedAsync(previous,owner,state,reservations,"Closed",token);
            }
            if(command is LocalEvildomWarStartCommand)
            {
                if(previous is not null)return Snapshot(previous,participants,"StartReplay");
                if(combat is null)return Rejected(roster,"The complete combat policy must be prepared before charging admission");
                var challenge=Guid.NewGuid();uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
                var admitted=ImmutableArray.CreateBuilder<LocalEvildomWarAdmissionMember>();
                var identities=participants.Select(p=>new LocalEvildomWarAdmissionPartyMember(p.Account!.Account,p.Account.OwnerGuid,
                    p.Account.Epoch,p.Account.Selected!.Id,p.Member.Identity.SelectionGeneration)).ToImmutableArray();
                var now=_clock.GetUtcNow();
                try
                {
                    // No player pays before the whole immutable resource graph can form
                    // the eventual running layout and every ordinary reward owner is off.
                    _=StartProgress(mode,challenge,seed,_clock.GetTimestamp(),_clock.TimestampFrequency);
                    foreach(var source in mode.Dungeons.Append(mode.HiddenDungeon))
                    {
                        var definition=source.Dungeon;
                        if(definition.Id!=source.DungeonId||definition.ResourceHash!=source.SourceHash
                            ||source.SourceHash is not {Length:64}||source.SourceHash.Any(c=>!Uri.IsHexDigit(c))
                            ||definition.MaximumPartyMembers<participants.Length||definition.EntryFatigueCost!=0||definition.RoomFatigueCost!=0
                            ||definition.UsesOrdinaryRewards||definition.UsesOrdinaryMonsterDrops)
                            throw new InvalidDataException("Evildom resources must retain their complete special-scene and admission ownership");
                        var rooms=LocalDungeonNavigation.OrderedRooms(definition);
                        if(definition.Warps.Any(w=>!rooms.Any(r=>r.X==w.SourceX&&r.Y==w.SourceY)
                            ||!rooms.Any(r=>r.X==w.DestinationX&&r.Y==w.DestinationY)))
                            throw new InvalidDataException("Evildom warp leaves its frozen resource maze");
                    }
                    foreach(var p in participants)
                    {
                        var account=p.Account!;var assets=await assetsStore.ReadAssetsAsync(account,token);
                        var frozen=rewards is null?null:LocalEvildomWarRewardRules.FreezeForAdmission(rewards.Prepare(mode,account.Selected!,now),account,assets,now);
                        var context=new LocalEvildomWarAdmissionContext(challenge,roster.Id,roster.Generation,roster.Version,
                            p.Member.Identity.SelectionGeneration,mode.Mode,seed,identities,mode.SourceHash){Rewards=frozen};
                        var plan=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,now);
                        admitted.Add(new(account,assets,context,mode,plan));
                    }
                }
                catch(InvalidDataException error){return Rejected(roster,error.Message);}
                catch(LocalEntryLeaseException){return Rejected(roster,"A frozen durable lease changed during admission planning");}
                IPreparedLocalPartyDungeonWrite write;
                try {write=await warStore.PrepareAdmissionAsync(admitted.ToImmutable(),token);}
                catch(LocalEntryPersistenceException){return Rejected(roster,"Preparing the whole admission transaction was rolled back");}
                catch(LocalEntryLeaseException){return Rejected(roster,"A frozen durable lease changed during admission preparation");}
                using(write)
                {
                    var proposed=write.ProposedMembers;
                    if(proposed.Length!=participants.Length)throw new InvalidDataException("Evildom prepared admission omitted a real member");
                    var members=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
                    for(int i=0;i<participants.Length;i++)
                    {
                        var request=admitted[i];var result=proposed[i];
                        LocalPreparedGameplayProof.Validate(new ProposedWrite(result),request.Expected,request.Before,request.Plan.Character,request.Plan.Assets);
                        _=LocalEvildomWarAdmissionRules.ValidateCommitted(result.Account,result.Assets,request.Context,mode);
                        members.Add(new(participants[i].Member.Identity,new LocalEvildomWarOutcome("Countdown",result.Account,result.Assets,
                            LocalDungeonState.Empty,Member(challenge,roster,participants[i]))));
                    }
                    var runtime=new LocalEvildomWarRuntime(roster,mode,challenge,seed,LocalEvildomWarPhase.Countdown,
                        _clock.GetTimestamp(),null,LocalDungeonState.Empty,ImmutableHashSet<Guid>.Empty,0,0);
                    if(!Publish(reservations,owner,state with {Challenges=state.Challenges.Add(roster.Generation,runtime)},members.ToImmutable(),write,token))
                        return Rejected(roster,"The whole admission transaction was rolled back");
                    return new(true,"Countdown",null,roster,members.ToImmutable(),runtime);
                }
            }
            if(command is not LocalEvildomWarClockCommand)
            {
                if(previous is not {Phase:LocalEvildomWarPhase.Running,Progress:{}})
                    return Rejected(roster,"The challenge countdown has not completed");
                if(command is LocalDungeonDeathCommand death)
                    return await PlanCombatAsync(sender,death,previous,participants,reservations,owner,state,token);
                if(command is LocalDungeonBossConfirmationCommand confirmation)
                    return await ConfirmObjectAsync(sender,confirmation,previous,participants,token);
                if(command is LocalEvildomWarRewardClaimCommand)
                    return await PlanRewardClaimAsync(previous,participants,reservations,owner,state,token);
                if(previous.Progress!.Completed&&!previous.RewardsReleased
                    &&command is LocalEvildomWarRetreatCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand)
                    return Rejected(roster,"The committed final scene is retained until its frozen reward is claimed");
                if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand)
                    return await PlanPlayerAsync(sender,command,previous,participants,reservations,owner,state,token);
                if(command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand&&previous.Progress is {Completed:false}
                    &&participants.Single(p=>p.Member.Identity==sender).Run.Death is not null&&!PartyDeathExpired(participants))
                    return Rejected(roster,"A personal death return cannot move the party");
                if(previous.Progress!.Completed&&previous.RewardsReleased&&command is LocalEvildomWarRetreatCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand)
                    return await AbortReservedAsync(previous,owner,state,reservations,"Completed",token);
                if(command is LocalEvildomWarRetreatCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand
                    &&participants.Any(p=>p.Run.Death is not null))
                    return command is LocalEvildomWarRetreatCommand {SceneRunId:var scene}&&scene!=Guid.Empty&&scene!=previous.Run.RunId
                        ?Rejected(roster,"Retreat belongs to a different scene")
                        :await RetreatPlayersAsync(previous,participants,reservations,owner,state,"Retreated",false,token);
                return PlanScene(sender,command,previous,participants,reservations,owner,state,token);
            }
            if(previous is null||command is not LocalEvildomWarClockCommand clock||clock.ChallengeId!=previous.ChallengeId)
                return Rejected(roster,"The clock does not belong to the frozen challenge");
            if(previous.Phase==LocalEvildomWarPhase.Running)
                return previous.Progress!.Completed?Snapshot(previous,participants,"Completed"):
                    PartyDeathExpired(participants)?await RetreatPlayersAsync(previous,participants,reservations,owner,state,"Retreated",false,token):Snapshot(previous,participants,"Running");
            if(_clock.GetElapsedTime(previous.CountdownStarted,_clock.GetTimestamp())<CountdownDuration)
                return Snapshot(previous,participants,"Countdown");
            var started=previous with {Phase=LocalEvildomWarPhase.Running,Progress=StartProgress(mode,previous.ChallengeId,
                previous.Seed,_clock.GetTimestamp(),_clock.TimestampFrequency)};
            var snapshot=Snapshot(started,participants,"Running");
            Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(roster.Generation,started)},snapshot.Members,null,token);
            return snapshot;
        }
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }

    // One policy point for the frozen challenge layout. Entry and retreat never
    // draw a route; they consume only the canonical Progress.Dungeons snapshot.
    private static LocalEvildomWarProgress StartProgress(LocalEvildomWarModeDefinition mode,Guid challengeId,uint seed,long started,long frequency)
        =>LocalEvildomWarProgressRules.StartLocalPolicy(mode,challengeId,seed,started,frequency);

    private bool LoadingExpired(LocalEvildomWarRuntime runtime)=>runtime.Run.Phase==LocalDungeonPhase.Loading
        &&_clock.GetElapsedTime(runtime.LoadingStarted,_clock.GetTimestamp())>=LoadingTimeout;

    private async Task<LocalEvildomWarResult> AbortAsync(Func<LocalEvildomWarRuntime,bool> matches,string status,CancellationToken token)
    {
        var captured=(world.Owner.Snapshot.Get<LocalEvildomWarWorldState>()??LocalEvildomWarWorldState.Empty).Challenges.Values.FirstOrDefault(matches);
        if(captured is null)return new(true,"CloseReplay",null,null,[]);
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Roster.Members.Select(m=>m.Identity.Session).Where(s=>s.Snapshot.Active)
                .Append(world.Owner).Distinct().OrderBy(s=>s.Id))
            {
                try {reservations.Add(await session.ReserveAsync(token));}
                catch(OperationCanceledException) when(!token.IsCancellationRequested&&session!=world.Owner&&!session.Snapshot.Active) { }
            }
            var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalEvildomWarWorldState>()??LocalEvildomWarWorldState.Empty;
            var current=state.Challenges.GetValueOrDefault(captured.Roster.Generation);
            if(current is null||!ReferenceEquals(current,captured)||!matches(current))return new(true,"CloseReplay",null,captured.Roster,[]);
            return await AbortReservedAsync(current,owner,state,reservations,status,token);
        }
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }
    private async Task<LocalEvildomWarResult> AbortRejectedAsync(LocalEvildomWarRuntime runtime,SessionReservation owner,
        LocalEvildomWarWorldState state,List<SessionReservation> reservations,string status,string reason,CancellationToken token)
        =>(await AbortReservedAsync(runtime,owner,state,reservations,status,token)) with {Accepted=false,Reason=reason};

    private async Task<LocalEvildomWarResult> AbortReservedAsync(LocalEvildomWarRuntime runtime,SessionReservation owner,
        LocalEvildomWarWorldState state,List<SessionReservation> reservations,string status,CancellationToken token)
    {
        if(runtime.Progress?.Completed==true&&runtime.RewardsReleased)status="Completed";
        var members=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        var participants=new List<Participant>();
        foreach(var member in runtime.Roster.Members)
        {
            var reservation=reservations.FirstOrDefault(r=>r.Session==member.Identity.Session);
            if(reservation is null||reservation.Snapshot.Get<LocalAccountSnapshot>() is not {} account
                ||reservation.Snapshot.Get<LocalEvildomWarMemberState>() is not {} marker||marker.ChallengeId!=runtime.ChallengeId
                ||marker.PartyGeneration!=runtime.Roster.Generation||!marker.Current(account,reservation.Snapshot.Get<LocalChannelState>())
                ||account.OwnerGuid!=member.Identity.Owner||account.Epoch!=member.Identity.Epoch||account.Selected?.Id!=member.Identity.Character
                ||marker.SelectionGeneration!=member.Identity.SelectionGeneration)continue;
            try {await entryStore.ValidateLocalCharacterAsync(account,token);}
            catch(LocalEntryLeaseException)
            {member.Identity.Session.Cancel();await reservation.DisposeAsync();reservations.Remove(reservation);continue;}
            var run=reservation.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
            var belongs=run.Phase==LocalDungeonPhase.Idle||run.SharedPartyGeneration==runtime.Roster.Generation
                &&run.EvildomWarProof?.ChallengeId==runtime.ChallengeId;
            if(belongs)participants.Add(new(member,reservation));
            members.Add(new(member.Identity,new LocalEvildomWarOutcome(status,account,null,belongs?LocalDungeonState.Empty:run,LocalEvildomWarMemberState.Empty)));
        }
        if(participants.Any(p=>p.Run.Death is not null))
            return await RetreatPlayersAsync(runtime,participants.ToArray(),reservations,owner,state,status,true,token);
        Publish(reservations,owner,state with {Challenges=state.Challenges.Remove(runtime.Roster.Generation)},members.ToImmutable(),null,token);
        return new(true,status,null,runtime.Roster,members.ToImmutable());
    }

    private LocalEvildomWarResult PlanScene(LocalPartyIdentity sender,SessionCommand command,LocalEvildomWarRuntime runtime,
        Participant[] participants,List<SessionReservation> reservations,SessionReservation owner,LocalEvildomWarWorldState state,CancellationToken token)
    {
        var roster=runtime.Roster;var progress=runtime.Progress!;var run=runtime.Run;
        long observed=_clock.GetTimestamp();
        if(LocalEvildomWarProgressRules.RemainingSeconds(progress,observed)==0||progress.Completed)
            return Rejected(roster,"The challenge has ended");
        LocalEvildomWarResult Apply(LocalEvildomWarRuntime next,string status,
            ImmutableArray<LocalPartyDungeonMemberProjection> members,bool released=false)
        {
            Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(roster.Generation,next)},members,null,token);
            return new(true,status,null,roster,members,next,released);
        }
        ImmutableArray<LocalPartyDungeonMemberProjection> ProjectMembers(LocalDungeonState canonical,LocalDungeonStatus status,
            Dictionary<Guid,LocalDungeonActorSpace>? spaces=null)=>participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                new LocalDungeonOutcome(status,p.Account!,Project(canonical,p),true)
                    {ActorSpace=spaces?.GetValueOrDefault(p.Member.Identity.Session.Id)})).ToImmutableArray();
        LocalEvildomWarResult Replay(LocalDungeonStatus status,string? description=null)
        {
            var p=participants.Single(p=>p.Member.Identity==sender);
            return new(true,description??status.ToString(),null,roster,[new(sender,new LocalDungeonOutcome(status,p.Account!,p.Run))],runtime);
        }
        if(command is LocalEvildomWarRetreatCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand)
        {
            var expected=(command as LocalEvildomWarRetreatCommand)?.SceneRunId??Guid.Empty;
            if(run.Phase==LocalDungeonPhase.Idle)return Snapshot(runtime,participants,"RetreatReplay");
            if(expected!=Guid.Empty&&expected!=run.RunId)return Rejected(roster,"Retreat belongs to a different scene");
            try {if(progress.SelectedDungeon is not null)progress=LocalEvildomWarProgressRules.Retreat(progress,run.RunId,observed);}
            catch(InvalidDataException error){return Rejected(roster,error.Message);}
            var next=runtime with {Progress=progress,Run=LocalDungeonState.Empty,Loaded=ImmutableHashSet<Guid>.Empty,LoadingStarted=0};
            var members=participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalEvildomWarOutcome("Retreated",
                p.Account!,null,LocalDungeonState.Empty,Member(runtime.ChallengeId,roster,p)))).ToImmutableArray();
            return Apply(next,"Retreated",members);
        }
        if(command is LocalDungeonSelectCommand select)
        {
            if(run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)return Rejected(roster,"An actual challenge scene is already active");
            var permissions=Available(progress);
            if(permissions.IsEmpty||select.Target!=0&&!permissions.Contains(select.Target))return Rejected(roster,"The selected route is cleared or still sealed");
            if(run.Phase==LocalDungeonPhase.Selecting&&run.RequestedDungeon==select.Target)return Replay(LocalDungeonStatus.SelectorOpened,"SelectReplay");
            var leader=participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader);
            var selected=new LocalDungeonState(leader.Account!.OwnerGuid,leader.Account.Epoch,leader.Account.Selected!.Id,
                LocalDungeonPhase.Selecting,154,permissions,null,runtime.Seed)
                {RequestedDungeon=select.Target,SharedPartyGeneration=roster.Generation,PartyMemberCount=checked((byte)participants.Length),
                    EvildomWarProof=Proof(runtime,leader,Guid.Empty,runtime.Mode.SourceHash)};
            return Apply(runtime with {Run=selected},"SelectorOpened",ProjectMembers(selected,LocalDungeonStatus.SelectorOpened));
        }
        if(command is LocalDungeonEnterCommand enter)
        {
            if(run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return enter.NormalOptions&&!enter.TrainingOptions&&enter.QuestHint==0&&run.RequestedDungeon==enter.Dungeon
                    &&run.Definition?.Difficulty==enter.Difficulty&&run.Definition.ChallengeStage==enter.ChallengeStage
                    ?Replay(LocalDungeonStatus.EntryReplay):Rejected(roster,"Entry differs from the active frozen challenge scene");
            if(run.Phase!=LocalDungeonPhase.Selecting||!enter.NormalOptions||enter.TrainingOptions||enter.QuestHint!=0
                ||run.RequestedDungeon!=0&&run.RequestedDungeon!=enter.Dungeon||!run.Permissions.Contains(enter.Dungeon)
                ||participants.Any(p=>!PeerReady(p.Member.Identity)))
                return Rejected(roster,"Entry needs the current route selection and every real member's authenticated peer registration");
            var route=progress.Dungeons.SingleOrDefault(d=>d.DungeonId==enter.Dungeon);
            var source=route?.ActualDungeonId==runtime.Mode.HiddenDungeon.DungeonId?runtime.Mode.HiddenDungeon:
                runtime.Mode.Dungeons.SingleOrDefault(d=>d.DungeonId==route?.ActualDungeonId);
            if(source is null||source.Dungeon.Difficulty!=enter.Difficulty||source.Dungeon.ChallengeStage!=enter.ChallengeStage
                ||source.Dungeon.MaximumPartyMembers<participants.Length)
                return Rejected(roster,"Entry differs from the frozen resource scene");
            var definition=source.Dungeon;Guid scene=Guid.NewGuid();
            var spaces=new Dictionary<Guid,LocalDungeonActorSpace>();ushort actorFirst;
            try
            {
                _=LocalDungeonNavigation.OrderedRooms(definition);
                int first=participants.Max(p=>p.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
                actorFirst=0;
                foreach(var p in participants)
                {
                    var space=p.Snapshot.Get<LocalDungeonActorSpace>()??new(p.Member.Identity.Session.Id);
                    if(space.Owner!=p.Member.Identity.Session.Id||space.NextActor is <402 or >ushort.MaxValue)
                        throw new InvalidDataException("A member's connection actor allocator is invalid");
                    var allocation=new LocalDungeonActorSpace(space.Owner,first).Reserve(space.Owner,definition);
                    actorFirst=allocation.First;spaces.Add(space.Owner,allocation.Next);
                }
                progress=LocalEvildomWarProgressRules.Enter(progress,enter.Dungeon,scene,observed);
            }
            catch(InvalidDataException error){return Rejected(roster,error.Message);}
            var leader=participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader);
            var started=run with {Phase=LocalDungeonPhase.Loading,Definition=definition,RunId=scene,RequestedDungeon=enter.Dungeon,
                ActorFirst=actorFirst,StartedAtTimestamp=observed,Room=definition.Start,RewardLevel=leader.Account!.Selected!.Level,
                Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y)),
                EvildomWarProof=Proof(runtime,leader,scene,definition.ResourceHash)};
            var next=runtime with {Progress=progress,Run=started,Loaded=ImmutableHashSet<Guid>.Empty,
                RoomGeneration=checked(runtime.RoomGeneration+1),LoadingStarted=observed};
            if(participants.Any(p=>!PeerReady(p.Member.Identity)))return Rejected(roster,"A member's peer registration changed during scene planning");
            return Apply(next,"EntryStarted",ProjectMembers(started,LocalDungeonStatus.EntryStarted,spaces));
        }
        if(command is LocalDungeonSceneControlCommand control)
        {
            if(run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||run.Scene is null||control.State>1||control.Kind is not (0 or 3))
                return Rejected(roster,"No qualified shared scene-control state");
            return new(true,"SceneControl",null,roster,participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                new LocalDungeonOutcome(LocalDungeonStatus.SceneControl,p.Account!,p.Run){SceneControlState=control.State,SceneControlKind=control.Kind})).ToImmutableArray(),runtime);
        }
        if(command is LocalDungeonLoadedCommand)
        {
            if(run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))return Rejected(roster,"No actual scene is awaiting loading");
            if(run.Phase==LocalDungeonPhase.Ready||runtime.Loaded.Contains(sender.Session.Id))return Replay(LocalDungeonStatus.LoadReplay);
            var loaded=runtime.Loaded.Add(sender.Session.Id);var next=runtime with {Loaded=loaded};
            if(loaded.Count<participants.Length)
            {
                var result=Replay(LocalDungeonStatus.LoadReplay,"LoadingPending") with {Runtime=next};
                Publish(reservations,owner,state with {Challenges=state.Challenges.SetItem(roster.Generation,next)},[],null,token);
                return result;
            }
            var room=run.Scene!;var ready=run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=run.InitializedRooms.Add((room.X,room.Y))};
            return Apply(next with {Run=ready},"Loaded",ProjectMembers(ready,LocalDungeonStatus.Loaded),true);
        }
        if(command is LocalDungeonMoveCommand move)
        {
            var actor=participants.Single(p=>p.Member.Identity==sender);
            if(actor.Run.Death is not null||actor.Account!.Selected!.Gameplay.Progression.Hp==0
                ||roster.Leader!=sender.Session.Id&&participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader).Run.Death is null)
                return Rejected(roster,"Only the living leader or a surviving member when the leader is down can move the party");
            if(!move.Layer&&run is {Phase:LocalDungeonPhase.Loading,Room:{} loading}&&loading.X==move.X&&loading.Y==move.Y)
                return Replay(LocalDungeonStatus.RoomReplay);
            if(move.Layer||run.Phase!=LocalDungeonPhase.Ready||runtime.Loaded.Count!=participants.Length||run.Scene is not {} room)
                return Rejected(roster,"Shared movement needs the complete real-member loading barrier");
            LocalDungeonRoom destination;
            try
            {
                if(room.X==move.X&&room.Y==move.Y)throw new InvalidDataException("No room transition at the current coordinates");
                if(room.Monsters.Any(m=>m.BlocksRoom)&&!run.ClearedRooms.Contains((room.X,room.Y)))
                    throw new InvalidDataException("The current room has uncommitted blocking spawns");
                destination=run.Definition!.Warps.Any(w=>w.SourceX==room.X&&w.SourceY==room.Y&&w.DestinationX==move.X&&w.DestinationY==move.Y)
                    ?LocalDungeonNavigation.OrderedRooms(run.Definition).Single(r=>r.X==move.X&&r.Y==move.Y)
                    :LocalDungeonNavigation.Destination(run,move.X,move.Y);
            }
            catch(InvalidDataException error){return Rejected(roster,error.Message);}
            var changed=run with {Phase=LocalDungeonPhase.Loading,Room=destination,Visited=run.Visited.Add((destination.X,destination.Y))};
            var fallen=participants.Where(p=>p.Run.Death is not null).ToArray();
            if(fallen.Any(p=>!ConfirmedDeath(p)))return Rejected(roster,"A fallen member lacks a committed personal death");
            return Apply(runtime with {Run=changed,Loaded=fallen.Select(p=>p.Member.Identity.Session.Id).ToImmutableHashSet(),RoomGeneration=checked(runtime.RoomGeneration+1),LoadingStarted=observed},
                "RoomStarted",ProjectMembers(changed,LocalDungeonStatus.RoomStarted));
        }
        return Rejected(roster,"No qualified challenge transition");
    }

    private static ImmutableArray<uint> Available(LocalEvildomWarProgress progress)=>progress.Dungeons.Where(d=>!d.Cleared
        &&(d.Attribute!=LocalEvildomWarDungeonAttribute.Final||progress.Dungeons.All(key=>key.Attribute is not
            (LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal)||key.Cleared))).Select(d=>d.DungeonId).ToImmutableArray();
    private static LocalEvildomWarRunProof Proof(LocalEvildomWarRuntime runtime,Participant p,Guid scene,string hash)=>new(runtime.ChallengeId,
        runtime.Roster.Generation,p.Account!.OwnerGuid,p.Account.Epoch,p.Account.Selected!.Id,p.Member.Identity.SelectionGeneration,scene,runtime.Mode.Mode,hash);
    private static LocalDungeonState Project(LocalDungeonState canonical,Participant p)=>canonical with {Owner=p.Account!.OwnerGuid,
        Epoch=p.Account.Epoch,CharacterId=p.Account.Selected!.Id,RewardLevel=canonical.RunId!=Guid.Empty&&p.Run.RunId==canonical.RunId?p.Run.RewardLevel:p.Account.Selected.Level,
        MonsterExperienceTotals=canonical.RunId!=Guid.Empty&&p.Run.RunId==canonical.RunId?p.Run.MonsterExperienceTotals:canonical.MonsterExperienceTotals,
        Death=canonical.RunId!=Guid.Empty&&p.Run.RunId==canonical.RunId?p.Run.Death:null,
        DeathCycle=canonical.RunId!=Guid.Empty&&p.Run.RunId==canonical.RunId?p.Run.DeathCycle:0,
        LastRevived=canonical.RunId!=Guid.Empty&&p.Run.RunId==canonical.RunId&&p.Run.LastRevived,
        EvildomWarProof=canonical.EvildomWarProof is {} proof?proof with {Owner=p.Account.OwnerGuid,Epoch=p.Account.Epoch,
            CharacterId=p.Account.Selected.Id,SelectionGeneration=p.Member.Identity.SelectionGeneration}:null};
    private static bool SameProjection(LocalEvildomWarRuntime runtime,Participant p)=>runtime.Run.Phase==LocalDungeonPhase.Idle
        ?p.Run.Phase==LocalDungeonPhase.Idle:p.Run.Current(p.Account!)&&p.Run.EvildomWarProof?.ChallengeId==runtime.ChallengeId
            &&p.Run.EvildomWarProof.SelectionGeneration==p.Member.Identity.SelectionGeneration&&Fingerprint(runtime.Run)==Fingerprint(p.Run);
    private static string Fingerprint(LocalDungeonState run)=>JsonSerializer.Serialize(run with {Owner=Guid.Empty,Epoch=0,CharacterId=0,RewardLevel=0,MonsterExperienceTotals=[0,0,0,0],Death=null,DeathCycle=0,LastRevived=false,
        EvildomWarProof=run.EvildomWarProof is {} proof?proof with {Owner=Guid.Empty,Epoch=0,CharacterId=0,SelectionGeneration=0}:null});

    private static bool Publish(List<SessionReservation> reservations,SessionReservation owner,LocalEvildomWarWorldState state,
        ImmutableArray<LocalPartyDungeonMemberProjection> members,IPreparedLocalPartyDungeonWrite? write,CancellationToken token)
    {
        var effects=reservations.Select(r=>r==owner?new CommandEffect("LocalEvildomWar",new LocalEvildomWarPublication([state]))
            :new CommandEffect("LocalEvildomWar",members.FirstOrDefault(m=>m.Identity.Session==r.Session)?.Outcome)).ToArray();
        return SessionCoordination.TryCommit(reservations,effects,()=>
        {try{write?.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token) is not null;
    }
    private static LocalEvildomWarMemberState Member(Guid challenge,LocalPartyRoster roster,Participant p)=>new(challenge,
        roster.Generation,p.Account!.OwnerGuid,p.Account.Epoch,p.Account.Selected!.Id,p.Member.Identity.SelectionGeneration);
    private static bool MatchesMember(LocalEvildomWarRuntime runtime,Participant p)=>p.Snapshot.Get<LocalEvildomWarMemberState>() is {} member
        &&member.ChallengeId==runtime.ChallengeId&&member.PartyGeneration==runtime.Roster.Generation&&member.Current(p.Account!,p.Channel);
    private static bool SameRoster(LocalPartyRoster expected,LocalPartyRoster? actual)=>actual is not null&&expected.Id==actual.Id
        &&expected.Generation==actual.Generation&&expected.Version==actual.Version&&expected.Leader==actual.Leader&&expected.Members.SequenceEqual(actual.Members);
    private static LocalEvildomWarResult Snapshot(LocalEvildomWarRuntime runtime,Participant[] participants,string status)
        =>new(true,status,null,runtime.Roster,participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
            new LocalEvildomWarOutcome(status,p.Account!,null,p.Run,Member(runtime.ChallengeId,runtime.Roster,p),false))).ToImmutableArray(),runtime);
    private static LocalEvildomWarResult Rejected(LocalPartyRoster? roster,string reason)=>new(false,"Rejected",reason,roster,[]);
    private sealed record Participant(LocalPartyMember Member,SessionReservation Reservation)
    {
        public SessionSnapshot Snapshot=>Reservation.Snapshot;
        public LocalAccountSnapshot? Account=>Snapshot.Get<LocalAccountSnapshot>();
        public LocalChannelState? Channel=>Snapshot.Get<LocalChannelState>();
        public LocalDungeonState Run=>Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
    }
    private sealed class ProposedWrite(LocalPartyDungeonMemberResult result) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>result.Account;
        public LocalAssetsSnapshot ProposedAssets=>result.Assets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>result.BattlePassProgress;
        public void Commit()=>throw new InvalidOperationException("Only the complete admission writer may commit");
        public void Dispose() { }
    }
}

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomChallengeSceneScope(Guid RunId,byte X,byte Y,LocalDungeonPhase Phase);
public sealed record LocalEvildomChallengeWindow(byte RankPoint,ImmutableArray<byte> CompleteBody,bool FreeRevealed=false);
public sealed record LocalEvildomChallengeRuntime(LocalPartyRoster Roster,LocalDungeonDefinition Definition,
    LocalEvildomChallengeContext? Entry,ImmutableDictionary<Guid,LocalDungeonState> Runs,
    ImmutableDictionary<Guid,LocalEvildomChallengeWindow> Windows,ImmutableDictionary<Guid,long> LoadingStarted)
{
    public Guid RunId=>Entry?.RunId??Guid.Empty;
}
public sealed record LocalEvildomChallengeOutcome(string Status,LocalAccountSnapshot Account,LocalDungeonState Run,
    LocalAssetsSnapshot? Assets=null,LocalDungeonActorSpace? ActorSpace=null,byte RankPoint=0,byte ExitOption=0) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?ActorSpace is null?[Run]:[Run,ActorSpace]
        :ActorSpace is null?[Account,Assets,Run]:[Account,Assets,Run,ActorSpace];
}
public sealed record LocalEvildomChallengeResult(bool Accepted,string Status,string? Reason,LocalPartyRoster? Roster,
    ImmutableArray<LocalPartyDungeonMemberProjection> Members,LocalEvildomChallengeRuntime? Runtime=null);
internal sealed record LocalEvildomChallengeWorldState(ImmutableDictionary<Guid,LocalEvildomChallengeRuntime> Runs) : IModuleState
{public static LocalEvildomChallengeWorldState Empty {get;}=new(ImmutableDictionary<Guid,LocalEvildomChallengeRuntime>.Empty);}
internal sealed record LocalEvildomChallengePublication(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
{public string Status=>"CNChallengePublished";}

/// <summary>The existing topology owner serializes this independent native66 run.
/// No member's individual movement changes another member's actual scene.</summary>
public sealed partial class LocalEvildomChallengeCoordinator(LocalPartyWorld world,ILocalEntryStore entries,
    ILocalAssetsStore assetsStore,ILocalEvildomChallengeStore store,ILocalEvildomChallengeCatalog catalog,
    ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> item,TimeProvider? timeProvider=null,
    Func<LocalPartyIdentity,bool>? peerReady=null,bool clientCombatEnabled=true)
{
    private readonly TimeProvider _clock=timeProvider??TimeProvider.System;
    public ILocalQuestCatalog Quests=>quests;
    public LocalEvildomChallengeRuntime? ForSession(Guid session)=>world.Owner.Snapshot.Active?
        (world.Owner.Snapshot.Get<LocalEvildomChallengeWorldState>()??LocalEvildomChallengeWorldState.Empty).Runs.Values
            .FirstOrDefault(r=>r.Roster.Members.Any(m=>m.Identity.Session.Id==session)):null;
    public LocalEvildomChallengeRuntime? For(LocalPartyIdentity identity)=>identity.IsCurrent(false)&&ForSession(identity.Session.Id) is {} runtime
        &&runtime.Roster.Members.Any(m=>m.Identity==identity)?runtime:null;
    public bool RosterCurrent(LocalEvildomChallengeRuntime runtime)=>SameRoster(runtime.Roster,world.For(runtime.Roster.Members[0].Identity));
    public async Task<LocalEvildomChallengeResult> ExecuteAsync(LocalPartyIdentity sender,SessionCommand command,
        CancellationToken token=default,LocalEvildomChallengeSceneScope? scope=null)
    {
        var captured=world.For(sender);var existing=ForSession(sender.Session.Id);
        if(existing is not null&&!SameRoster(existing.Roster,captured))
            return (await CloseAsync(sender.Session.Id,token)) with {Accepted=false,Reason="The frozen CN cohort changed and its qualified remaining members were retired"};
        if(sender.Channel!=66||!sender.EvildomChallenge||sender.SemiRaidType!=0||captured is null)
            return Rejected(captured,"No independent native66 party belongs to this selection");
        var held=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Members.Select(m=>m.Identity.Session).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
                held.Add(await session.ReserveAsync(token));
            token.ThrowIfCancellationRequested();var owner=held.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalEvildomChallengeWorldState>()??LocalEvildomChallengeWorldState.Empty;
            var runtime=state.Runs.GetValueOrDefault(captured.Generation);var roster=owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender);
            if(!SameRoster(captured,roster)||runtime is not null&&!SameRoster(runtime.Roster,roster))
                return runtime is null?Rejected(roster,"The actual CN cohort changed before reservation"):
                    (await CloseReservedAsync(runtime,held,owner,state,token)) with {Accepted=false,Reason="The frozen CN cohort changed before reservation and its remaining members were retired"};
            var members=roster!.Members.Select(m=>new Participant(m,held.Single(r=>r.Session==m.Identity.Session))).ToArray();
            if(!roster.Settings.Valid||!roster.Settings.EvildomChallenge||roster.Settings.SemiRaidType!=0||roster.Settings.Capacity!=4||members.Length!=4)
                return Rejected(roster,"CN challenge requires its complete four-member ordinary wire party");
            var definition=runtime?.Definition??catalog.Definition;
            if(definition.ResourceHash!=catalog.Definition.ResourceHash)return Rejected(roster,"CN resources changed after selection");
            definition.EvildomChallenge?.Validate(definition);
            foreach(var p in members)
            {
                if(!p.Member.Identity.IsCurrent(false)||!p.Member.Identity.EvildomChallenge||p.Member.Identity.Channel!=66
                    ||p.Account is not {Phase:LocalEntryPhase.Selected,Selected:{Level:>=95,Gameplay.Initialized:true} c}
                    ||runtime?.Entry is null&&c.Gameplay.Progression.Hp==0||p.Channel is not {Ready:true,SpecialChannelId:66,Position:{Town:124,Area:2}}
                    ||runtime is null&&!LocalEvildomChallengePartyRules.Ready(p.Snapshot,66)
                    ||runtime is not null&&(!runtime.Runs.TryGetValue(p.Member.Identity.Session.Id,out var projected)||!ReferenceEquals(projected,p.Run)))
                    return Rejected(roster,"A real member lost its native waiting area, living selection or exact scene projection");
                try{await entries.ValidateLocalCharacterAsync(p.Account,token);}
                catch(LocalEntryLeaseException){p.Member.Identity.Session.Cancel();return Rejected(roster,"A real durable CN selection was replaced");}
            }
            var actor=members.Single(p=>p.Member.Identity==sender);var run=actor.Run;
            if(scope is not null&&(scope.RunId!=runtime?.RunId||scope.X!=run.Scene?.X||scope.Y!=run.Scene?.Y||scope.Phase!=run.Phase))
                return Rejected(roster,"The request belongs to an obsolete actual member scene");
            if(command is LocalDungeonSelectCommand select)
            {
                if(roster.Leader!=sender.Session.Id||select.Target!=400000105)return Rejected(roster,"Only the real leader selects native gate244");
                if(runtime is not null)return runtime.Runs.Values.All(r=>r.Phase==LocalDungeonPhase.Selecting)
                    ?Snapshot(runtime,members,"SelectorReplay"):Rejected(roster,"A native CN run is already active");
                var runs=members.ToImmutableDictionary(p=>p.Member.Identity.Session.Id,p=>new LocalDungeonState(p.Account!.OwnerGuid,p.Account.Epoch,
                    p.Account.Selected!.Id,LocalDungeonPhase.Selecting,244,[400000105])
                    {SharedPartyGeneration=roster.Generation,PartyMemberCount=4,EvildomChallengeProof=new(Guid.Empty,roster.Generation,p.Account.OwnerGuid,
                        p.Account.Epoch,p.Account.Selected.Id,p.Member.Identity.SelectionGeneration,definition.ResourceHash)});
                var selected=new LocalEvildomChallengeRuntime(roster,definition,null,runs,
                    ImmutableDictionary<Guid,LocalEvildomChallengeWindow>.Empty,ImmutableDictionary<Guid,long>.Empty);
                return Apply(selected,"Selected",members.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                    new LocalDungeonOutcome(LocalDungeonStatus.SelectorOpened,p.Account!,runs[p.Member.Identity.Session.Id],true))).ToImmutableArray());
            }
            if(runtime is null)return Rejected(roster,"The native selector was not opened");
            if(command is LocalDungeonEnterCommand enter)
            {
                if(roster.Leader!=sender.Session.Id||enter.Dungeon!=400000105||!enter.NormalOptions||enter.Difficulty!=2
                    ||enter.QuestHint!=0||enter.ChallengeStage!=0)return Rejected(roster,"CN entry requires the native designated difficulty2 request");
                if(runtime.Entry is not null)return run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
                    ?Snapshot(runtime,members,"EntryReplay"):Rejected(roster,"The individual CN participant has already left its actual scene");
                if(members.Any(p=>p.Run.Phase!=LocalDungeonPhase.Selecting||!(peerReady??LocalPartyPeerState.Ready)(p.Member.Identity)))
                    return Rejected(roster,"Every actual CN peer must retain its native selector and peer registration");
                try
                {
                    var material=item(LocalEvildomChallengeCombatProof.Material);
                    if(material is not {Kind:LocalItemKind.Stackable,TemplateId:LocalEvildomChallengeCombatProof.Material})
                        throw new InvalidDataException("CN completion material is not prepared");
                    _=LocalGiftBoxRules.Grant(material,3,_clock.GetUtcNow());
                }
                catch(InvalidDataException error){return Rejected(roster,error.Message);}
                Guid id=Guid.NewGuid();uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
                var context=new LocalEvildomChallengeContext(id,roster.Id,roster.Generation,roster.Version,seed,definition.ResourceHash,
                    members.Select(p=>new LocalEvildomWarAdmissionPartyMember(p.Account!.Account,p.Account.OwnerGuid,p.Account.Epoch,p.Account.Selected!.Id,
                        p.Member.Identity.SelectionGeneration)).ToImmutableArray());
                var plans=ImmutableArray.CreateBuilder<LocalEvildomChallengeEntryMember>();
                var spaces=new Dictionary<Guid,LocalDungeonActorSpace>();var entered=runtime.Runs.ToBuilder();
                try
                {
                    int first=members.Max(p=>p.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
                    foreach(var p in members)
                    {
                        var allocation=new LocalDungeonActorSpace(p.Member.Identity.Session.Id,first).Reserve(p.Member.Identity.Session.Id,definition);
                        var original=p.Snapshot.Get<LocalDungeonActorSpace>();if(original is not null&&original.Owner!=p.Member.Identity.Session.Id)
                            throw new InvalidDataException("CN actor allocator lost its connection owner");
                        spaces.Add(p.Member.Identity.Session.Id,allocation.Next);
                        entered[p.Member.Identity.Session.Id]=p.Run with {RunId=id,Seed=seed,Definition=definition,Phase=LocalDungeonPhase.Loading,
                            Room=definition.Start,ActorFirst=allocation.First,RewardLevel=p.Account!.Selected!.Level,RequestedDungeon=400000105,
                            StartedAtTimestamp=_clock.GetTimestamp(),Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y)),
                            EvildomChallengeProof=p.Run.EvildomChallengeProof! with {RunId=id}};
                        var before=await assetsStore.ReadAssetsAsync(p.Account!,p.Snapshot.Get<LocalAssetsSnapshot>(),token);
                        plans.Add(new(p.Account!,before,definition,context,p.Member.Identity.SelectionGeneration,
                            LocalEvildomChallengeEntryRules.Plan(p.Account!,before,definition,context,p.Member.Identity.SelectionGeneration)));
                    }
                }
                catch(InvalidDataException error){return Rejected(roster,error.Message);}
                IPreparedLocalPartyDungeonWrite write;
                try{write=await store.PrepareEntryAsync(plans.ToImmutable(),token);}
                catch(LocalEntryPersistenceException){return Rejected(roster,"CN entry preparation rolled back for the entire cohort");}
                using(write)
                {
                    if(write.ProposedMembers.Length!=4)throw new InvalidDataException("CN entry writer omitted a real member");
                    var projected=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
                    for(int i=0;i<4;i++)
                    {
                        var plan=plans[i];var actual=write.ProposedMembers[i];var p=members[i];
                        LocalPreparedGameplayProof.Validate(new Proposed(actual),plan.Expected,plan.Before,plan.Expected.Selected!,plan.Assets);
                        _=LocalEvildomChallengeEntryRules.Committed(actual.Account,actual.Assets,definition,context,p.Member.Identity.SelectionGeneration);
                        projected.Add(new(p.Member.Identity,new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,actual.Account,entered[p.Member.Identity.Session.Id],true)
                            {Assets=actual.Assets,ActorSpace=spaces[p.Member.Identity.Session.Id]}));
                    }
                    var next=runtime with {Entry=context,Runs=entered.ToImmutable(),LoadingStarted=members.ToImmutableDictionary(p=>p.Member.Identity.Session.Id,_=>_clock.GetTimestamp())};
                    return Apply(next,"EntryStarted",projected.ToImmutable(),write);
                }
            }
            if(command is LocalDungeonSelectionReturnCommand&&runtime.Entry is null)
            {
                if(roster.Leader!=sender.Session.Id)return Rejected(roster,"Only the real leader retires the native CN selector");
                return Apply(null,"Exited",members.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                    new LocalEvildomChallengeOutcome("Exited",p.Account!,LocalDungeonState.Empty))).ToImmutableArray());
            }
            if(runtime.Entry is null)return Rejected(roster,"CN combat scene was not durably entered");
            if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand or LocalDeathExpiryCommand
                ||command is LocalDungeonSelectionReturnCommand&&run.Death is not null)
                return await LifeAsync(sender,command,runtime,members,held,owner,state,token);
            if(command is LocalDungeonDeathCommand death)return await CombatAsync(sender,death,runtime,members,held,owner,state,token);
            if(command is LocalDungeonLoadedCommand)
            {
                if(run.Phase==LocalDungeonPhase.Ready)return Own(runtime,"LoadReplay",new LocalDungeonOutcome(LocalDungeonStatus.LoadReplay,actor.Account!,run));
                if(run.Phase!=LocalDungeonPhase.Loading||run.Scene is not {} room)return Rejected(roster,"No actual member room is awaiting loading");
                var ready=run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=run.InitializedRooms.Add((room.X,room.Y))};
                return Own(runtime with {Runs=runtime.Runs.SetItem(sender.Session.Id,ready),LoadingStarted=runtime.LoadingStarted.Remove(sender.Session.Id)},"Loaded",
                    new LocalDungeonOutcome(LocalDungeonStatus.Loaded,actor.Account!,ready,true));
            }
            if(command is LocalDungeonMoveCommand move)
            {
                if(!move.Layer&&run.Phase==LocalDungeonPhase.Loading&&run.Scene is {} loading&&loading.X==move.X&&loading.Y==move.Y)
                    return Own(runtime,"RoomReplay",new LocalDungeonOutcome(LocalDungeonStatus.RoomReplay,actor.Account!,run));
                if(move.Layer||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||actor.Account!.Selected!.Gameplay.Progression.Hp==0
                    ||run.DungeonCleared||run.Scene is not {} room)
                    return Rejected(roster,"Individual CN movement requires this member's own loaded unfinished room");
                LocalDungeonRoom destination;
                try
                {
                    if(room.Monsters.Any(m=>m.BlocksRoom)&&!run.ClearedRooms.Contains((room.X,room.Y)))throw new InvalidDataException("Actual room still has live canonical blockers");
                    destination=definition.Warps.Any(w=>w.SourceX==room.X&&w.SourceY==room.Y&&w.DestinationX==move.X&&w.DestinationY==move.Y)
                        ?LocalDungeonNavigation.OrderedRooms(definition).Single(r=>r.X==move.X&&r.Y==move.Y):LocalDungeonNavigation.Destination(run,move.X,move.Y);
                }
                catch(InvalidDataException error){return Rejected(roster,error.Message);}
                var moved=run with {Room=destination,Phase=LocalDungeonPhase.Loading,Visited=run.Visited.Add((destination.X,destination.Y))};
                return Own(runtime with {Runs=runtime.Runs.SetItem(sender.Session.Id,moved),LoadingStarted=runtime.LoadingStarted.SetItem(sender.Session.Id,_clock.GetTimestamp())},
                    "RoomStarted",new LocalDungeonOutcome(LocalDungeonStatus.RoomStarted,actor.Account!,moved,true));
            }
            if(command is LocalDungeonSceneControlCommand control)
            {
                if(control.State>1||control.Kind is not (0 or 3)||run.Scene is null)return Rejected(roster,"No current native CN scene-control state");
                return Own(runtime,"SceneControl",new LocalDungeonOutcome(LocalDungeonStatus.SceneControl,actor.Account!,run)
                    {SceneControlKind=control.Kind,SceneControlState=control.State});
            }
            if(command is LocalDungeonBossConfirmationCommand boss)
            {
                var body=boss.CompleteBody;
                bool shape=body.Length==39&&System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan())==boss.ReportedOwnerKey
                    &&System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[2..])==boss.Actor
                    &&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()[4..])==0&&body[12]==0;
                bool known=shape&&run.Phase==LocalDungeonPhase.Ready&&run.Scene is {} room&&run.DeadActors.Contains(boss.Actor)
                    &&boss.Actor>=LocalDungeonNavigation.ActorBase(run)&&boss.Actor<LocalDungeonNavigation.ActorBase(run)+room.Monsters.Length;
                return known?Own(runtime,run.DungeonCleared?"ClearConfirmed":"ObjectConfirmed",new LocalEvildomChallengeOutcome(
                    run.DungeonCleared?"ClearConfirmed":"ObjectConfirmed",actor.Account!,run,ExitOption:0)):
                    Rejected(roster,"Native object confirmation cannot invent an uncommitted death");
            }
            if(command is LocalDungeonPlayResultCommand result)
            {
                int length=result.CompleteBody.Length;
                if(!run.DungeonCleared||run.Phase!=LocalDungeonPhase.Ready||length<42||length>46+7*byte.MaxValue
                    ||(length-42)%7!=0&&(length-46)%7!=0||result.CompleteBody[10]!=result.RankPoint)
                    return Rejected(roster,"The ordinary result board requires its complete native body and an actual loaded committed CN clear");
                var before=await assetsStore.ReadAssetsAsync(actor.Account!,actor.Snapshot.Get<LocalAssetsSnapshot>(),token);
                RequireMaterials(before,run);
                if(runtime.Windows.TryGetValue(sender.Session.Id,out var old)&&!old.CompleteBody.AsSpan().SequenceEqual(result.CompleteBody.AsSpan()))
                    return Rejected(roster,"The repeated native result body differs from its first full report");
                var window=old??new(result.RankPoint,result.CompleteBody);
                return Own(runtime with {Windows=runtime.Windows.SetItem(sender.Session.Id,window)},old is null?"PlayResult":"ResultReplay",
                    new LocalEvildomChallengeOutcome(old is null?"PlayResult":"ResultReplay",actor.Account!,run,RankPoint:window.RankPoint));
            }
            if(command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonCardSkipCommand or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand)
            {
                if(!run.DungeonCleared||!runtime.Windows.TryGetValue(sender.Session.Id,out var window))return Rejected(roster,"No actual CN ordinary result-card window");
                if(command is LocalDungeonPaidCardCommand)return Rejected(roster,"The native CN dungeon disables gold cards");
                if(command is LocalDungeonFreeCardCommand free&&(free.Member!=actor.Member.Slot
                    ||!(free.Automatic&&free.CompleteBody.Length==1&&free.CompleteBody[0]==free.Member
                        ||!free.Automatic&&free.CompleteBody.Length==2&&free.CompleteBody[0]==0&&free.CompleteBody[1]==free.Member)))
                    return Rejected(roster,"Native CN free-card member or complete selector differs");
                string status=command switch {LocalDungeonCardScrollCommand=>"Scroll",LocalDungeonCardLayoutCommand=>"Layout",LocalDungeonCardSkipCommand=>"CardSkip",_=>"FreeCard"};
                // This is the native zero-gold empty card display. The three
                // material entitlement was already committed with the terminal death.
                var next=command is LocalDungeonFreeCardCommand?runtime with {Windows=runtime.Windows.SetItem(sender.Session.Id,window with {FreeRevealed=true})}:runtime;
                return Own(next,status,new LocalEvildomChallengeOutcome(status,actor.Account!,run));
            }
            if(command is LocalDungeonSettlementExitCommand exit)
            {
                if(exit.Action is not (1 or 2)||exit.Option>3||exit.CompleteBody.Length is not (2 or 3)
                    ||exit.CompleteBody[0]!=exit.Action||exit.CompleteBody[1]!=exit.Option
                    ||exit.Action==2&&(exit.CompleteBody.Length!=3||exit.CompleteBody[2]!=1))return Rejected(roster,"CN return differs from its full native choice body");
                bool clearing=run.DungeonCleared&&runtime.Windows.TryGetValue(sender.Session.Id,out var window)&&window.FreeRevealed;
                bool retreat=exit.Action==1&&exit.Option==2&&exit.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,2,1});
                if(clearing)
                {
                    var currentAssets=await assetsStore.ReadAssetsAsync(actor.Account!,actor.Snapshot.Get<LocalAssetsSnapshot>(),token);
                    RequireMaterials(currentAssets,run);
                }
                if(exit.Action==2&&clearing)return Own(runtime,"ChoicePreview",new LocalEvildomChallengeOutcome("ChoicePreview",actor.Account!,run,ExitOption:exit.Option));
                if(exit.Action!=1||!clearing&&(!retreat||roster.Leader!=sender.Session.Id))
                    return Rejected(roster,"A committed completed member may exit after its own card; unfinished retreat remains leader-owned");
                return await ReturnCohortAsync(runtime,members,held,owner,state,exit.Option,token);
            }
            if(command is LocalDungeonSelectionReturnCommand or LocalDungeonReturnCommand)
            {
                if(roster.Leader!=sender.Session.Id)return Rejected(roster,"Only the real leader retires the cohort");
                return await ReturnCohortAsync(runtime,members,held,owner,state,0,token);
            }
            return Rejected(roster,"The independent CN lifecycle does not admit this command");

            LocalEvildomChallengeResult Own(LocalEvildomChallengeRuntime next,string status,IModuleOutcome outcome)
                =>Apply(next,status,[new(sender,outcome)]);
            LocalEvildomChallengeResult Apply(LocalEvildomChallengeRuntime? next,string status,ImmutableArray<LocalPartyDungeonMemberProjection> projected,IPreparedLocalPartyDungeonWrite? write=null)
            {
                var changed=state with {Runs=next is null?state.Runs.Remove(roster.Generation):state.Runs.SetItem(roster.Generation,next)};
                if(!Publish(held,owner,changed,projected,write,token))return Rejected(roster,"CN cohort transaction rolled back");
                return new(true,status,null,roster,projected,next);
            }
        }
        finally{foreach(var reservation in held)await reservation.DisposeAsync();}
    }
    public async Task<LocalEvildomChallengeResult> CloseAsync(Guid session,CancellationToken token=default)
    {
        var captured=ForSession(session);if(captured is null)return new(true,"CloseReplay",null,null,[]);
        var held=new List<SessionReservation>();
        try
        {
            foreach(var s in captured.Roster.Members.Select(m=>m.Identity.Session).Where(s=>s.Snapshot.Active).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
                try{held.Add(await s.ReserveAsync(token));}catch(OperationCanceledException) when(!token.IsCancellationRequested&&!s.Snapshot.Active){}
            var owner=held.Single(r=>r.Session==world.Owner);var state=owner.Snapshot.Get<LocalEvildomChallengeWorldState>()??LocalEvildomChallengeWorldState.Empty;
            if(!ReferenceEquals(state.Runs.GetValueOrDefault(captured.Roster.Generation),captured))return new(true,"CloseReplay",null,captured.Roster,[]);
            return await CloseReservedAsync(captured,held,owner,state,token);
        }
        finally{foreach(var r in held)await r.DisposeAsync();}
    }
    private async Task<LocalEvildomChallengeResult> CloseReservedAsync(LocalEvildomChallengeRuntime captured,List<SessionReservation> held,
        SessionReservation owner,LocalEvildomChallengeWorldState state,CancellationToken token)
    {
        var participants=new List<Participant>();
        foreach(var member in captured.Roster.Members)
        {
            var reservation=held.SingleOrDefault(r=>r.Session==member.Identity.Session);
            if(reservation?.Snapshot.Get<LocalAccountSnapshot>() is not {} account||!member.Identity.IsCurrent(false)
                ||!ReferenceEquals(reservation.Snapshot.Get<LocalDungeonState>(),captured.Runs[member.Identity.Session.Id]))continue;
            try{await entries.ValidateLocalCharacterAsync(account,token);}
            catch(LocalEntryLeaseException)
            {member.Identity.Session.Cancel();await reservation.DisposeAsync();held.Remove(reservation);continue;}
            participants.Add(new(member,reservation));
        }
        // Reuse already held reservations: this is also reached when the
        // frozen roster changes while ExecuteAsync is acquiring its owner.
        var returned=await ReturnCohortAsync(captured,participants.ToArray(),held,owner,state,0,token);
        return returned.Accepted?returned with {Status="Closed"}:returned;
    }
    private static void RequireMaterials(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!assets.Receipts.TryGetValue(LocalEvildomChallengeCombatProof.MaterialKey(run.RunId),out var saved)||saved.Revision<=0
            ||saved.Revision>assets.Revision||saved.Result!="granted"||saved.Grants.Sum(g=>(long)g.Granted)!=3
            ||saved.Grants.Any(g=>g.TemplateId!=LocalEvildomChallengeCombatProof.Material))throw new InvalidDataException("CN result lacks the actual clear's permanent material entitlement");
        var input=JsonSerializer.Deserialize<LocalEvildomChallengeMaterialReceipt>(saved.Input)??throw new InvalidDataException("CN material source is absent");
        if(input.Policy!=LocalEvildomChallengeCombatProof.MaterialPolicy||input.RunId!=run.RunId||input.ResourceHash!=run.Definition!.ResourceHash
            ||input.ItemId!=LocalEvildomChallengeCombatProof.Material||input.Count!=3||JsonSerializer.Serialize(input)!=saved.Input
            ||!assets.Receipts.TryGetValue(input.DeathKey,out var death)||death.Revision!=saved.Revision
            ||!death.Grants.IsEmpty||JsonSerializer.Deserialize<LocalEvildomChallengeDeathResult>(death.Result) is not {DungeonCleared:true,Experience:0,Gold:0})
            throw new InvalidDataException("CN material source differs from its jointly committed native terminal clear");
    }
    private static bool SameRoster(LocalPartyRoster a,LocalPartyRoster? b)=>b is not null&&a.Generation==b.Generation&&a.Id==b.Id&&a.Version==b.Version
        &&a.Leader==b.Leader&&a.Settings.Same(b.Settings)&&a.Members.SequenceEqual(b.Members);
    private static LocalEvildomChallengeResult Snapshot(LocalEvildomChallengeRuntime run,Participant[] members,string status)=>new(true,status,null,run.Roster,
        members.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,new LocalDungeonOutcome(status=="EntryReplay"?LocalDungeonStatus.EntryReplay:LocalDungeonStatus.SelectorAcknowledged,
            p.Account!,p.Run))).ToImmutableArray(),run);
    private static LocalEvildomChallengeResult Rejected(LocalPartyRoster? roster,string reason)=>new(false,"Rejected",reason,roster,[]);
    private static bool Publish(List<SessionReservation> held,SessionReservation owner,LocalEvildomChallengeWorldState state,
        ImmutableArray<LocalPartyDungeonMemberProjection> projections,IPreparedLocalPartyDungeonWrite? write,CancellationToken token)
        =>SessionCoordination.TryCommit(held,held.Select(r=>r==owner?new CommandEffect("LocalEvildomChallenge",new LocalEvildomChallengePublication([state])):
            new CommandEffect("LocalEvildomChallenge",projections.FirstOrDefault(p=>p.Identity.Session==r.Session)?.Outcome)).ToArray(),
            ()=>{try{write?.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token) is not null;
    private sealed record Participant(LocalPartyMember Member,SessionReservation Reservation)
    {
        public SessionSnapshot Snapshot=>Reservation.Snapshot;
        public LocalAccountSnapshot? Account=>Snapshot.Get<LocalAccountSnapshot>();
        public LocalChannelState? Channel=>Snapshot.Get<LocalChannelState>();
        public LocalDungeonState Run=>Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
    }
    private sealed class Proposed(LocalPartyDungeonMemberResult result) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>result.Account;
        public LocalAssetsSnapshot ProposedAssets=>result.Assets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>result.BattlePassProgress;
        public void Commit()=>throw new InvalidOperationException("Only the whole CN writer may commit");
        public void Dispose(){}
    }
}

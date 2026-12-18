using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Actual Siroco Hard four gates bind their real sources and shared occupancy consumer",ActualSirocoHardGates);
        yield return("Actual Ozma Guide throne C45 warps enforce native HP and Astaroth actor gates",ActualOzmaGuideThroneWarps);
        yield return("Actual Ozma normal and guide activate both phases with the PVF stage and total deadlines",ActualOzmaPhases);
        yield return("Actual Siroco Guide source prepares every declared layout and concrete shared activation",ActualSirocoGuide);
        yield return("Actual Prey Guide source compiles separate two-phase route and initializes both branches",ActualPreyGuide);
        yield return("Actual three raid source initializers preserve empty baseline under synthetic owner inputs",Actual);
        yield return("Actual Prey PVF deck sides, N581/N584 notices, C1634 target and Option B ship-arrival deck entry clear both phases without C15/C16",ActualPreyDeckEntryFlow);
    }
    private static async Task Actual()
    {
        // One read-only provider for this full case. All owner/member/clock
        // inputs below are synthetic; no listener, actor or player store exists.
        using var config=EffectiveConfiguration.Load(Program.Root);
        string digest;
        using(var stream=File.OpenRead(config.PvfPath))digest=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(digest,new FileInfo(config.PvfPath).Length);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(provider);resources.Prepare();
        var stages=new LocalRaidStageCatalog(provider,resources,archive);stages.Prepare();
        Check.Equal(6,stages.Programs.Length);
        var lobbies=new LocalRaidLobbyCatalog(provider,resources);Check.Equal(6,lobbies.Prepare());
        var actualLayouts=await ActualSharedSourceProducts(provider,resources,stages,archive);
        foreach(var (type,count,seeds) in new (byte,int,int)[]{(3,11,61),(6,16,16),(7,16,16)})
        {
            var program=stages.Programs.Single(p=>p.RaidType==type);
            var lobby=lobbies.Get(type)!;
            var maximumAdmission=await RaidSharedAdmissionInputBoundTests.MeasureActual(lobby,program,lobby.MaximumMembers);
            Check.Equal((int)lobby.MaximumMembers,maximumAdmission.Members);
            Check.True(maximumAdmission.Bytes>0&&maximumAdmission.Bytes<=1024*1024);
            Console.WriteLine($"Actual raid source type={type} maximumMembers={maximumAdmission.Members} admissionReceiptUtf8Bytes={maximumAdmission.Bytes}; synthetic identities and stock templates; no SQL");
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),type,0,1,StageRuntimeKernel.SourceIdentity(program));
            var utc=new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.Zero);
            var prepared=LocalRaidInitialization.Prepare(program,scope,[23],Guid.NewGuid(),100,utc,10,123);
            var image=prepared.Image;var phase=program.Stages.Single(s=>s.WireIndex==0);
            Check.True(prepared.Before.Symbols.IsEmpty&&prepared.Before.Timers.IsEmpty&&prepared.Before.DeferredStates.IsEmpty);
            Check.Equal(0L,prepared.Before.Version);Check.Equal(count,image.HpSources.Length);Check.Equal(seeds,image.Symbols.Length);
            Check.Equal(program.Source,image.Source);Check.Equal(archive,image.Source.Archive!);Check.Equal(scope,image.Mechanics.Scope);
            Check.True(image.Mechanics.Members.SequenceEqual(new ushort[]{23}));
            var values=image.Symbols.ToDictionary(row=>row.Symbol.Key,row=>row.Value);
            foreach(var source in phase.Dungeons)
            {
                var bound=image.HpSources.Single(row=>row.Dungeon==source.Id);
                Check.Equal(source.HpBinding,bound.HpBinding);Check.Equal(source.Source,bound.Source);Check.Equal(source.InitialState,bound.InitialState);
                Check.Equal(type==7?0:source.HpBinding!.InitialValueRaw,values[source.HpBinding!.Symbol.Key]);
                Check.True(source.HpBinding.InitialValueRaw is 1 or 9999);
                Check.Equal(source.InitialState,image.Dungeons.Single(row=>row.Dungeon==source.Id).Before);
            }
            if(type==3)
            {
                Check.Equal(new LocalTownRectangle(59,4,705,77,100,80),lobby.PreyTailStartArea);
                Check.Equal(new LocalTownRectangle(59,5,972,107,100,80),lobby.PreyHeadStartArea);
                var ship=prepared.Mechanics.Ship!;var areas=prepared.Mechanics.PreyAreas!;
                Check.Equal(10000,ship.Hp);Check.Equal(ship.Hp,values[201]);Check.Equal(ship.FromArea,values[203]);
                Check.Equal(ship.ToArea,values[204]);Check.Equal((int)ship.ArrivalUnixSeconds,values[205]);
                Check.Equal(ship.Invincible?1:0,values[206]);Check.Equal(ship.ArmorRaw,values[207]);
                Check.Equal(9,areas.Areas.Values.Count(row=>row.Dungeon!=0));Check.Equal(0,areas.Reservations.Count);
                foreach(var (area,row) in areas.Areas){Check.Equal(row.Dungeon,values[area]);Check.Equal(row.TypeRaw,values[area+100]);}
            }
            if(type==7)
            {
                var member=prepared.Mechanics.Sanity!.Members[23];
                Check.Equal(100,member.Max);Check.Equal(100,member.Current);
            }
            Check.True(prepared.Mechanics.SirocoForms is null);
            Check.True(prepared.Mechanics.SirocoSharedHp is null);
            if(type==6)
            {
                // Reuse this case's one read-only provider and already compiled
                // actual ordinary program. The phase1 owner/UID is synthetic.
                var bindings=SirocoBossFormSourceAdapter.Prepare(provider,program,archive).Bindings;
                var shared=SirocoSharedHpDefinition.Freeze(program,bindings);
                Check.Equal(9,shared.Writes.Length);Check.Equal(3,shared.Bindings.Length);
                Check.Equal(9,program.Special.SharedHp.Count(row=>!row.IncludedInOrdinaryScope));
                Check.Equal(StageRuntimeKernel.SourceIdentity(program),shared.SourceIdentity);
                Check.True(shared.Writes.All(write=>shared.CanPlan(write.Action)));
                var nextScope=scope with {StageIndex=1,PhaseGeneration=2};
                var empty=StageRuntimeKernel.Create(program,nextScope);
                var sharedPrepared=LocalRaidMechanicsPlanner.CreateFreshSirocoSharedHp(program,empty,
                    new(nextScope,[23]),Guid.NewGuid(),10,utc.ToUnixTimeSeconds(),bindings);
                var child=sharedPrepared.Mechanics.SirocoSharedHp!;
                Check.Equal(shared.Identity,child.DefinitionIdentity);Check.Equal(sharedPrepared.Planner.Identity,child.BindingIdentity);
                Check.True(child.Values.IsEmpty&&child.Receipts.IsEmpty&&child.Streams.Count==3);
                Check.True(sharedPrepared.Planner.CoversMechanic(StageMechanic.SirocoSharedHp));
                var dependencies=new StageRuntimeDependencies(sharedPrepared.Planner,LocalRaidClockUnits.LocalSeconds(program,10),
                    [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                Check.True(!StageRuntimeKernel.Preflight(program,dependencies).Ready);
                ActualSirocoOccupancyAndGateSources(provider,resources,stages,archive,actualLayouts);
            }

            var bytes=JsonSerializer.SerializeToUtf8Bytes(image);
            Check.True(bytes.Length<65536);
            var cold=JsonSerializer.Deserialize<LocalRaidInitializationImage>(bytes)!;
            LocalRaidInitialization.ValidateImage(cold);Check.Equal(image.Identity,cold.Identity);
            var planner=new LocalRaidMechanicsPlanner(program,prepared.Before,prepared.Mechanics,image.EvidenceId,10,utc.ToUnixTimeSeconds());
            Check.Equal(image.Identity,prepared.Activation(planner).Initialization!.Image.Identity);
        }
        using(var stream=File.OpenRead(config.PvfPath))Check.Equal(digest,Convert.ToHexString(SHA256.HashData(stream)));
    }

    private sealed class ActualPreyClock:TimeProvider
    {
        private readonly DateTimeOffset _origin=new(2026,11,18,0,0,0,TimeSpan.Zero);
        public long Tick {get;set;}=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Tick;
        public override DateTimeOffset GetUtcNow()=>_origin.AddMilliseconds(Tick);
    }
    private sealed record PreyPositionSeed(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record PreyPositionSeeded(PreyPositionSeed Seed):IModuleOutcome
    {public string Status=>"Seed";public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>[Seed.Account,Seed.Channel];}
    private sealed class PreyPositionExecutor(ICommandExecutor entry):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext ctx,CancellationToken t)=>c is PreyPositionSeed seed
        ?ValueTask.FromResult(new CommandEffect("Seed",new PreyPositionSeeded(seed))):entry.ExecuteAsync(c,ctx,t);}
    private sealed class MemoryAdmissionWrite(LocalRaidSharedAdmissionRequest req):IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt {get;}=LocalRaidSharedAdmissionRules.Plan(req).Receipt;
        public bool Replay=>false;
        public System.Collections.Immutable.ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];
        public void Commit(){}public void Dispose(){}
    }
    private sealed class MemoryRewardWrite(LocalRaidRewardCompletion completion):IPreparedLocalRaidRewardCompletion
    {public LocalRaidRewardCompletion Completion {get;}=completion;public bool Replay=>false;public void Commit(){}public void Dispose(){}}
    private sealed class MemoryEntryStore:ILocalEntryStore
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,LocalAccountSnapshot> Accounts=[];
        public Task InitializeLocalEntryAsync(CancellationToken t)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken t)=>Task.FromResult(Accounts[owner]);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid o,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot e,string n,LocalCharacterTemplate c,uint v,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot e,LocalAccountSnapshot n,bool r,CancellationToken t)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid o,CancellationToken t)=>Task.CompletedTask;
    }

    private static async Task ActualPreyDeckEntryFlow()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string digest;using(var stream=File.OpenRead(config.PvfPath))digest=Convert.ToHexString(SHA256.HashData(stream));
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,new(digest,new FileInfo(config.PvfPath).Length));stages.Prepare();
        var layouts=new LocalRaidDungeonCatalog(pvf,resources,stages);layouts.Prepare();
        var rewards=LocalRaidSourceRewardCatalog.CreateSourceRewardV1(pvf,resources,stages,new LocalPvfGiftBoxCatalog(pvf));rewards.Prepare();
        var lobbies=new LocalRaidLobbyCatalog(pvf,resources);lobbies.Prepare();
        var lobby=lobbies.Get(3)!;
        var clock=new ActualPreyClock();
        var source=new LocalRaidSharedSourceServices(stages,layouts,_=>null,_=>null,clock);
        var program=source.GetProgram(3);
        var areaDef=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));

        await using var players=new LocalPlayerConnections(4);
        await using var recruiting=new LocalRaidRecruiting(lobbies,players,4,4,source);
        var entryStore=new MemoryEntryStore();
        var assets=new RaidPreyBattleClearFixture.Memory();
        ICommandExecutor exec=new LocalRaidExecutor(entryStore,lobbies,new PreyPositionExecutor(
            new LocalEntryExecutor(entryStore,new LocalCharacterTemplates(pvf),new LocalTownRoutes(pvf),raids:lobbies)),null,recruiting);
        exec=new LocalRaidSharedPlayerExecutor(entryStore,assets,recruiting,exec,null,lobbies);
        await using var session=new GameSession(16,exec);
        string[] statKeys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
        var stats=new LocalCharacterStats(System.Collections.Immutable.ImmutableDictionary.CreateRange(statKeys.Select(k=>new KeyValuePair<string,long>(k,k is "hp_max" or "mp_max"?100L:0L))));
        var character=new LocalCharacter(101,0,"PREYHERO",2,100,0,0,stats,59,lobby.RecruitingPoint.Area,lobby.RecruitingPoint.X,lobby.RecruitingPoint.Y,5,0,new('A',64))
            {Gameplay=new([],new(0,0,0,1,156,156,0,100,100),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(lobby.RequiredQuest,1)},true)};
        var account=new LocalAccountSnapshot("cloud:1",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        entryStore.Accounts[session.Id]=account;assets.Account=account;assets.Assets=new(session.Id,1,character.Id,0,[]);
        await session.SubmitAsync(new PreyPositionSeed(account,new(LocalChannelKind.Prey,true,lobby.RecruitingPoint){SelectionGeneration=1}));
        players.Register(session);
        var sentFrames=new List<Serve100.Protocol.WirePacket>();
        var binding=players.BindAuthenticated(session,Serve100.Protocol.TransportKind.Game,account.Account,50,
            (raw,guard,_)=>{if(guard?.Invoke()==false)throw new LocalPlayerProjectionStaleException();lock(sentFrames)sentFrames.Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{});
        players.Admit(binding);
        Check.True(players.TryGetIdentity(session,out var identity));

        var created=await recruiting.CreateAsync(identity,new(3,[80,82,69,89],0,0,0,7));
        Check.True(created.Status==LocalRaidRecruitStatus.Created,$"Create failed: {created.Reason}");
        await session.SubmitAsync(new PreyPositionSeed(account,new(LocalChannelKind.Prey,true,lobby.WaitingPoint){SelectionGeneration=1,LastTransition=new(character.Id,lobby.RecruitingPoint,lobby.WaitingPoint,false)}));
        var reserved=await recruiting.ReserveRuntimeAsync(identity,Guid.NewGuid());
        Check.True(reserved.Result==LocalRaidSharedRuntimeStatus.Reserved,$"Reserve failed: {reserved.Reason}");
        uint ticketId=lobby.NormalEntryCosts.Single().Item;
        var ticketTpl=new LocalItemTemplate(ticketId,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        var reqMember=new LocalRaidSharedAdmissionMember(identity,account,new(session.Id,1,character.Id,0,[])
            {Items=[new(Guid.NewGuid(),ticketTpl,5,0,57,new(0,0),System.Collections.Immutable.ImmutableArray.Create(new byte[119]),[])]},
            session.Snapshot.Get<LocalChannelState>()!);
        var admReq=new LocalRaidSharedAdmissionRequest(reserved.Reservation!.Raid,reserved.Reservation.Parties,lobby,program,reserved.Reservation.InitializationImage,[reqMember]);
        using var admWrite=new MemoryAdmissionWrite(admReq);
        var activated=await recruiting.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(admReq,admWrite));
        Check.Equal(LocalRaidSharedRuntimeStatus.Activated,activated.Result);

        // 1. Verify Initial() emits N581 Prepare, N583(7, 99999) + N584(1, 15), and NO fake N583(1,150).
        var initialFrames=LocalRaidSharedFrames.Initial(activated.Runtime!);
        Check.True(initialFrames.Any(f=>f.Opcode==581&&f.Body.Length==0));
        Check.True(!initialFrames.Any(f=>f.Opcode==583&&f.Body[0]==1));
        Check.True(initialFrames.Any(f=>f.Opcode==584&&f.Body[0]==1&&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(f.Body.AsSpan(1))==15U));

        LocalRaidSharedRuntime Rt()=>recruiting.Snapshot.Runtimes[activated.Runtime!.RaidId];
        async Task SetDeckPoint(byte area,ushort x,ushort y)
        {
            var curAcc=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var curCh=session.Snapshot.Get<LocalChannelState>()!;
            entryStore.Accounts[session.Id]=curAcc;assets.Account=curAcc;
            await session.SubmitAsync(new PreyPositionSeed(curAcc,curCh with {Position=new(59,area,x,y,5)}));
            await LocalRaidSharedModule.SynchronizeAsync(session,default);
        }
        ushort seq=10;
        async Task Submit(LocalRaidSharedRuntimeInput input)
        {
            var eff=await session.SubmitAsync(new LocalRaidSharedForwardCommand(input));
            var res=((LocalRaidSharedForwardOutcome)eff.Outcome!).Shared;
            Check.True(res.Result!=LocalRaidSharedRuntimeStatus.Rejected,$"{input.GetType().Name}: {res.Reason}");
            await LocalRaidSharedModule.SynchronizeAsync(session,default);
        }
        async Task ClearCurrentRun()
        {
            LocalRaidSharedRun CurRun()=>Rt().Runs.Values.Single();
            LocalRaidSharedRunFence CurFence(){var r=Rt();var run=CurRun();return new(r.RaidId,r.Generation,r.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,r.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);}
            var rooms=Serve100.Game.LocalDungeonNavigation.OrderedRooms(CurRun().Prepared.Layout);
            var q=new Queue<LocalDungeonRoom[]>();q.Enqueue([CurRun().Prepared.Layout.Start]);var seen=new HashSet<(byte,byte)>();
            LocalDungeonRoom[]? bossPath=null;
            while(q.TryDequeue(out var path))
            {
                var rm=path[^1];if(!seen.Add((rm.X,rm.Y)))continue;
                if(rm.X==CurRun().Prepared.Layout.BossX&&rm.Y==CurRun().Prepared.Layout.BossY){bossPath=path;break;}
                foreach(var (dx,dy,ex,en) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
                {var nx=rooms.SingleOrDefault(x=>x.X==rm.X+dx&&x.Y==rm.Y+dy);if(nx!=null&&(rm.Gates&ex)!=0&&(nx.Gates&en)!=0)q.Enqueue([..path,nx]);}
            }
            foreach(var room in bossPath!)
            {
                clock.Tick=source.NextDue(Rt())!.Value;
                await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
                if(CurRun().Room!=room)await Submit(new LocalRaidSharedMoveInput(CurFence(),room.X,room.Y,++seq));
                await Submit(new LocalRaidSharedLoadedInput(CurFence(),++seq));
                if(CurRun().Prepared.Dungeon==5003&&room.MapId==306001666)
                {
                    // The live client reports ISYS INCOMING after loading the boss room.
                    var invalid=await recruiting.SubmitRuntimeAsync(identity,new LocalRaidSharedSourceSymbolInput(CurFence(),216,2,0,++seq));
                    Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,invalid.Result);
                    int hp=Rt().Stage.Symbols.GetValueOrDefault(212,10000);
                    await Submit(new LocalRaidSharedSourceSymbolInput(CurFence(),216,1,0,++seq));
                    Check.Equal(1,Rt().Stage.Symbols[216]);Check.Equal(hp,Rt().Stage.Symbols.GetValueOrDefault(212,10000));
                    await Submit(new LocalRaidSharedSourceSymbolInput(CurFence(),212,0,0,++seq));
                }
                var run=CurRun();int first=LocalDungeonNavigation.ActorBase(new(identity.OwnerGuid,identity.Epoch,identity.Uid,LocalDungeonPhase.Ready,-1,[],run.Prepared.Layout,run.Seed){Room=room,RunId=run.RunId,ActorFirst=run.ActorFirst});
                for(int i=0;i<room.Monsters.Length;i++)
                {
                    if(!room.Monsters[i].BlocksRoom)continue;
                    ushort actor=checked((ushort)(first+i));byte[] death=new byte[74];
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),identity.Uid);
                    await Submit(new LocalRaidSharedMonsterDeathInput(CurFence(),actor,++seq){Report=new(identity.Uid,[..death])});
                    if(Rt().Stage.Cleared||CurRun().Cleared)break;
                }
            }
            if(Rt().Phase==LocalRaidSharedRuntimePhase.Running&&CurRun().Occupies)
            {
                Check.True(CurRun().Cleared);
                await Submit(new LocalRaidSharedReturnInput(CurFence(),++seq));
            }
        }

        // Native waiting-room -> Slenikon C36 may arrive while the shared preparation clock is running.
        await LocalRaidSharedModule.SynchronizeAsync(session,default);
        var packet=Serve100.Protocol.LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString("3B000000038C04B000053B00000002000000000000"));
        var board=new LocalTownChangeCommand(packet.Town,packet.Area,packet.X,packet.Y,packet.Direction,packet.PreviousTown,packet.PreviousArea);
        async Task CheckBoard(LocalTownChangeCommand change,string status)
        {
            var before=session.Snapshot.Get<LocalChannelState>();
            var outcome=(LocalEntryOutcome)(await session.SubmitAsync(change)).Outcome!;
            Check.Equal(status,outcome.Status.ToString());
            Check.True(ReferenceEquals(before,session.Snapshot.Get<LocalChannelState>()));
        }
        await CheckBoard(board with {Area=4},"Invalid");
        await CheckBoard(board with {PreviousArea=1},"Invalid");
        Check.Equal(lobby.WaitingPoint,session.Snapshot.Get<LocalChannelState>()!.Position);
        var waitingRuntime=Rt();
        var unchangedAccount=session.Snapshot.Get<LocalAccountSnapshot>();
        var firstBoard=(LocalEntryOutcome)(await session.SubmitAsync(board)).Outcome!;
        Check.Equal(LocalEntryStatus.RaidBoardingObserved,firstBoard.Status);
        Check.Equal(lobby.PreyDeck,session.Snapshot.Get<LocalChannelState>()!.Position);
        Check.True(ReferenceEquals(waitingRuntime,Rt())&&ReferenceEquals(unchangedAccount,session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(Rt().OpenPreyDeck is null,"Early boarding must leave the shared combat clock closed");
        await CheckBoard(board,"RaidBoardingObserved");

        // 2. The preparation clock opens combat without moving this player a second time.
        long startAt=Rt().Mechanics.SharedSource!.StartAtTick!.Value;
        while(clock.Tick<startAt){clock.Tick=Math.Min(startAt,source.NextDue(Rt())!.Value);await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);}
        Check.True(Rt().OpenPreyDeck is not null);
        await LocalRaidSharedModule.SynchronizeAsync(session,default);

        Check.Equal(lobby.PreyDeck,session.Snapshot.Get<LocalChannelState>()!.Position);
        await CheckBoard(board,"RaidBoardingObserved");

        // Observe an actual clock decision with the channel deck point and a live arrival waypoint.
        var deckClock=await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
        for(int tries=0;tries<30&&!deckClock.DeckDecisions.Any(d=>d.Reason=="PartyNotOnSameDeckSide");tries++)
        {
            clock.Tick=source.NextDue(Rt())!.Value;
            deckClock=await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
        }
        var outside=deckClock.DeckDecisions.First(d=>d.Reason=="PartyNotOnSameDeckSide");
        var point=lobby.PreyDeck!;
        Check.Equal($"{identity.Uid}@59/3({point.X},{point.Y})",outside.Positions);
        Check.Equal(Rt().Mechanics.Ship!.ToArea,outside.ToArea);
        Check.True(outside.Waypoint>=301&&outside.ArrivalUnixSeconds>0);

        var tail=new LocalTownPoint(59,4,895,180,5);
        var head=new LocalTownPoint(59,5,1464,181,5);
        Check.Equal((byte)4,LocalRaidRecruiting.CommonPreyDeckSide(59,[tail,tail with {X=944}]));
        Check.Equal((byte)0,LocalRaidRecruiting.CommonPreyDeckSide(59,[tail,head]));
        Check.Equal((byte)0,LocalRaidRecruiting.CommonPreyDeckSide(59,[tail,tail with {Town=60}]));
        Check.Equal((byte)0,LocalRaidRecruiting.CommonPreyDeckSide(59,[tail,null]));

        // Mark a later sanctuary. The next eligible tail landing must still admit the party.
        var shrineIds=areaDef.Dungeons[0].Where(d=>d.Role==PreyAreaRole.Sanctuary).Select(d=>d.Id.Value).ToHashSet();
        int from=Rt().Mechanics.Ship!.FromArea;
        var marked=Rt().Mechanics.PreyAreas!.Areas.Where(p=>shrineIds.Contains(p.Value.Dungeon))
            .MaxBy(p=>(p.Key-from+16)%16);
        await Submit(new LocalRaidSharedPreyTargetInput(Rt().RaidId,Rt().Generation,1,0,(uint)marked.Key,++seq));
        bool firstLanding=true;
        for(int attempt=0;attempt<32&&!Rt().Stage.Cleared;attempt++)
        {
            await SetDeckPoint(4,895,180);
            int steps=0;
            while(!Rt().Runs.Values.Any(r=>r.Occupies))
            {
                Check.True(++steps<=300,"No eligible tail landing within a ring cycle");
                clock.Tick=source.NextDue(Rt())!.Value;
                var tick=await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
                if(!Rt().Runs.Values.Any(r=>r.Occupies))continue;
                var entered=tick.DeckDecisions.Single(row=>row.Reason=="Entered");
                Check.Equal((ushort)entered.Waypoint,tick.Raid!.Members.Single().PreyLocation);
                Check.Equal((int)Rt().Runs.Values.Single(r=>r.Occupies).Prepared.Dungeon,entered.Dungeon);
                Check.Equal($"{identity.Uid}@59/4(895,180)",entered.Positions);
                if(firstLanding)
                {
                    Check.True(entered.Waypoint!=marked.Key,"A normal Prey map marker blocked earlier open landings");
                    Check.Equal(marked.Key,Rt().PreyPartyTargets[0]);
                    firstLanding=false;
                }
                if(entered.Waypoint==marked.Key)Check.True(!Rt().PreyPartyTargets.ContainsKey(0));
            }
            await ClearCurrentRun();
        }
        Check.True(Rt().Stage.Cleared,"Phase 1 did not clear after sanctuaries");

        // 5. Settle Phase 1 in memory -> advance to Phase 2 -> stand on Head deck (area 5: 1464, 181) -> immediate entry into 5003 Isys!
        var p1Req=new LocalRaidRewardCompletionRequest(Rt(),0);
        using(var p1Write=new MemoryRewardWrite(LocalRaidRewardRules.Complete(p1Req,rewards)))
            await recruiting.ConfirmRuntimeRewardAsync(Rt().RaidId,LocalRaidSharedCommittedReward.Commit(p1Req,rewards,p1Write));
        clock.Tick=Rt().Mechanics.SharedSource!.NextPhaseAtTick!.Value;
        await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
        Check.Equal((byte)1,Rt().Stage.Scope.StageIndex);
        Check.True(LocalRaidSharedFrames.Current(Rt()).Any(f=>f.Opcode==584));
        await LocalRaidSharedModule.SynchronizeAsync(session,default);

        await SetDeckPoint(5,1464,181);
        var enteredIsys=await recruiting.AdvanceRuntimeClockAsync(Rt().RaidId);
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,enteredIsys.Result);
        Check.Equal(5003U,Rt().Runs.Values.Single(r=>r.Occupies).Prepared.Dungeon);
        await ClearCurrentRun();
        Check.Equal(LocalRaidSharedRuntimePhase.Ended,Rt().Phase);
    }
}

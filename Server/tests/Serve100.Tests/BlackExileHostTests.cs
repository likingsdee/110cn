using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BlackExileHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid event planning stores preserve the dungeon executor without personal account writers",PlanningStores);
        yield return("Exile real TCP dispatches native start selection admission loading death and retreat",()=>Exile(100000382,true));
        yield return("Exile guide map 100000383 acknowledges load sequence 94 and keeps its connection",()=>Exile(100000383,false));
        yield return("Exile normal mode allows solo TCP clear with immediate C39 reward commit and idempotent N1661 movie replay",NormalSoloImmediateRewardTcp);
        yield return("Raid lobby peer visibility uses transient positions across different saved ordinary towns",RaidPresence);
        yield return("Black Purgatory nearby player menu preserves lobby scope and stale projection guards",()=>NearbyMenu(73));
        yield return("Exile nearby player menu preserves lobby scope and stale projection guards",()=>NearbyMenu(72));
        yield return("Black Purgatory party search publishes created parties and clears removed rows",()=>PartySearch(73));
        yield return("Exile party search publishes created parties and clears removed rows",()=>PartySearch(72));
        yield return("Ordinary town party search lists only current channel teams and guards stale results",OrdinaryPartySearch);
        yield return("Black Purgatory and Exile shared scenes acknowledge repeated C120/C143 without reinitializing skills",SharedSceneSync);
    }

    private static async Task SharedSceneSync()
    {
        foreach(ushort channel in new ushort[]{72,73})
        {
            var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
            var catalog=new LocalPartyDungeonCoordinatorTests.DungeonCatalog();
            var player=await LocalPartyDungeonCoordinatorTests.Player.Create(1,store,channel,
                inner=>new LocalPartyDungeonGuardExecutor(new LocalDungeonExecutor(store,new LocalPartyDungeonCoordinatorTests.Towns(),catalog,inner)));
            await using var session=player.Session;
            await WirePlayer(player,store);
            var account=player.Account with {Phase=LocalEntryPhase.Selected};
            var assets=store.Accounts[account.Account].Assets;
            store.Accounts[account.Account]=new(account,assets);
            uint dungeon=channel==72?100000382u:100002663u;
            var definition=catalog.Definition with {Id=dungeon,ResourceHash=new string('B',64)};
            var run=new LocalDungeonState(session.Id,account.Epoch,player.Account.Selected!.Id,
                channel==72?LocalDungeonPhase.Loading:LocalDungeonPhase.Ready,-channel,[dungeon],definition,1)
                {RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),RequestedDungeon=dungeon,Room=definition.Start};
            run=channel==72?run with {ExileEntry=new(Guid.NewGuid(),2,run.SharedPartyGeneration,definition.ResourceHash,
                run.RunId,dungeon,definition.ResourceHash,[run.CharacterId])}
                :run with {BlackPurgatoryEntry=new(run.RunId,run.RunId,run.SharedPartyGeneration,6,dungeon,definition.MazeIndex,
                    definition.ResourceHash,definition.ResourceHash,run.Seed,run.ActorFirst,definition.Start.X,definition.Start.Y,
                    definition.Start.MapId,[run.CharacterId])};
            await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true)
                {SpecialChannelId=channel,SelectionGeneration=1},run);
            Check.True(run.Current(account));
            using var entry=new LocalEntryModule(store,[],()=>0);
            var routes=LocalSkillsModule.Routes(entry.Routes()).ToDictionary(row=>row.Key,row=>row.Value);
            var sent=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){ChannelId=channel};
            foreach(ushort opcode in new ushort[]{120,143,120})
            {
                var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(key.Direction,1,opcode,51,opcode==120?[]:new byte[6]),key.Transport,key.Direction);
                var result=await routes[key].HandleAsync(packet,context,default);
                Check.Equal("LocalDungeonSync",result.Outcome);
                var ack=sent.Single();Check.Equal((byte)1,ack.Class);Check.Equal(opcode,ack.Opcode);Check.Equal((ushort)51,ack.Sequence);
                Check.Bytes(opcode==143?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted(),ack.Body);
                sent.Clear();Check.True(ReferenceEquals(run,session.Snapshot.Get<LocalDungeonState>()));
                Check.True(ReferenceEquals(account,player.Account));Check.Equal(0,store.Prepares);
            }
        }
    }

    private static async Task NearbyMenu(ushort channelId)
    {
        var store=new LocalPartyDungeonCoordinatorTests.MemoryStore();
        await using var world=new LocalPartyWorld();
        var a=await LocalPartyDungeonCoordinatorTests.Player.Create(1,store,channelId,inner=>new MenuAuthority(store,inner));
        var b=await LocalPartyDungeonCoordinatorTests.Player.Create(2,store,channelId,inner=>new MenuAuthority(store,inner));
        await using var first=a.Session;await using var second=b.Session;
        var definition=LocalSpecialChannelRules.Find(channelId)!;
        foreach(var player in new[]{a,b})
        {
            await player.Change(character=>character with {Town=character.Id,Gameplay=character.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}},store);
            var account=player.Account with {Phase=LocalEntryPhase.Selected};
            store.Accounts[account.Account]=new(account,store.Accounts[account.Account].Assets);
            await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(definition.Town,1,680,130,5))
                {SpecialChannelId=channelId,SelectionGeneration=1});
        }
        var sent=new List<WirePacket>();Func<bool>? queuedGuard=null;RouteContext[] peers=[];
        ValueTask Send(byte[] frame,CancellationToken token)
        {sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}
        var source=new RouteContext(a.Session,Send,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channelId,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers,
                TrySendBatch=(frames,guard)=>{queuedGuard=guard;if(!guard())return false;foreach(var frame in frames)Send(frame,default);return true;}};
        var target=new RouteContext(b.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channelId,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers};
        peers=[source,target];var module=new LocalPartyModule(world);
        byte[] body=[2,0,15,0,0,0,0,0,0,0,0,0,0];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,10,7,body),TransportKind.Game,PacketDirection.ClientToServer);
        var originalA=a.Account;var originalB=b.Account;
        await Request(true,ushort.MaxValue);
        var soloGuard=queuedGuard!;
        var party=await world.SetAsync(b.Identity,LocalPartyPreferences.Default with
            {Capacity=4,Difficulty=5,SemiRaidType=channelId==73?(byte)8:(byte)7});
        Check.True(party.Accepted,party.Reason??"Lobby party creation failed");Check.True(!soloGuard());
        await Request(true,party.Roster!.Id);
        var rosterGuard=queuedGuard!;var lobby=b.Session.Snapshot.Get<LocalChannelState>()!;
        await b.Publish(lobby with {Position=lobby.Position! with {Area=2}});
        Check.True(!rosterGuard());await Request(false);
        await b.Publish(lobby with {Ready=false});await Request(false);
        await b.Publish(lobby);await Request(true,party.Roster.Id);
        Check.True(ReferenceEquals(originalA,a.Account)&&ReferenceEquals(originalB,b.Account));

        async Task Request(bool accepted,ushort partyId=0)
        {
            sent.Clear();var result=await module.HandleAsync(packet,null,source,CancellationToken.None);
            Check.Equal(accepted?"LocalNearbyMenuQueued":"LocalNearbyMenuRejected",result.Outcome);
            Check.Bytes(accepted?[1]:[0,0,0,15],sent.Single(p=>p.Class==1&&p.Opcode==10).Body);
            Check.Equal(accepted?2:1,sent.Count);
            if(accepted)Check.Bytes([2,0,15,0,0,0,0,(byte)partyId,(byte)(partyId>>8)],sent.Single(p=>p.Class==0&&p.Opcode==7).Body);
        }
    }
    private sealed class MenuAuthority(ILocalEntryStore store,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalPartyAuthorityCommand authority?LocalPartyAuthority.ExecuteAsync(store,authority,context,token)
                :inner.ExecuteAsync(command,context,token);
    }

    private static Task PlanningStores()
    {
        var memory=new LocalPartyDungeonCoordinatorTests.MemoryStore();
        using var services=new ServiceCollection().AddSingleton<ILocalEntryStore>(memory).BuildServiceProvider();
        var dungeon=new FoundationExecutor();
        ILocalAssetsStore[] stores=[new LocalExilePlanningStore(memory),
            new LocalBlackPurgatoryPlanningStore(memory,LocalDungeonState.Empty),new LocalPartyDungeonPlanningStore(memory)];
        foreach(var store in stores)
            Check.True(ReferenceEquals(dungeon,Serve100.Host.Program.AccountItemExecutors(services,store,dungeon)));
        return Task.CompletedTask;
    }

    private static async Task Exile(uint dungeon,bool opensFortress)
    {
        var clock=new LocalPartyDungeonCoordinatorTests.ManualClock();
        await using var f=await ExileCoordinatorTests.Fixture.Create(2,1,combat:true,timeProvider:clock);
        await WirePlayer(f.Players[0],f.Memory);
        var blackCatalog=new EmptyBlackCatalog();
        var black=new LocalBlackPurgatoryCoordinator(f.World,f.Memory,f.Memory,new EmptyBlackStore(),blackCatalog);
        var module=new LocalBlackExileModule(f.World,f.Coordinator,black,f.Catalog,blackCatalog,new Quests(),f.Memory,clock);
        var lifecycle=new LocalDeathLifecycle(new ConnectedLobby(),timeProvider:clock,raids:module);
        var sink=new MemorySink();await using var server=Server(72,f.Players[0].Session,f.World,module,sink);
        await server.StartAsync();using var client=await Connect(server.GameChannelPort(72));
        await LocalEntryTests.Send(client,1816,[],1);
        Check.Bytes([1],(await Until(client,1,1816)).Body);
        var start=LocalExilePackets.ReadState((await Until(client,0,1948)).Body);
        Check.Equal((byte)1,start.StateRaw);
        Check.Equal(3,start.RemainingSeconds);
        Check.Equal(5,start.Dungeons.Count);
        await Until(client,0,1947);
        var mode=f.Catalog.Get(2)!;
        var context=server.OnlineGameContexts().Single(peer=>peer.ChannelId==72);
        clock.Advance(TimeSpan.FromMilliseconds(2999));
        await module.TickAsync(context,CancellationToken.None);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4})).Accepted);
        await LocalEntryTests.Send(client,1816,[],1);
        var replay=LocalExilePackets.ReadState((await Until(client,0,1948)).Body);
        Check.Equal((byte)1,replay.StateRaw);
        Check.Equal(1,replay.RemainingSeconds);
        await Until(client,0,1947);
        LocalExileStateView running;
        await lifecycle.OpenedAsync(TransportKind.Game,context,CancellationToken.None);
        try
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            running=LocalExilePackets.ReadState((await Until(client,0,1948)).Body);
        }
        finally {await lifecycle.ClosedAsync(TransportKind.Game,context.Session);}
        Check.Equal((byte)2,running.StateRaw);
        Check.Equal(mode.Rules.PlayTimeSeconds,running.RemainingSeconds);
        await Until(client,0,1947);
        Check.Equal(0,f.Store.Commits);
        await LocalEntryTests.Send(client,15,new byte[4],2);
        var selector=await CollectUntil(client,0,1947);
        var notices=selector.Where(packet=>packet.Class==0).ToList();
        var open=mode.Dungeons.Where(row=>row.Kind==0).Select(row=>row.Dungeon.Id).ToArray();
        int actor=notices.FindIndex(packet=>packet.Opcode==3);
        int host=notices.FindIndex(packet=>packet.Opcode==26);
        int progress=notices.FindIndex(packet=>packet.Opcode==1948);
        int prepared=notices.FindIndex(packet=>packet.Opcode==27);
        Check.True(actor>=0&&actor<host&&host<progress&&progress<prepared);
        Check.Bytes(LocalDungeonPackets.Permissions(open),notices.Single(packet=>packet.Opcode==5).Body);
        Check.Bytes(LocalDungeonPackets.State(f.Leader.Character),notices[actor].Body);
        Check.Bytes(LocalPartyP2pPackets.Host(0),notices[host].Body);
        var map=LocalExilePackets.ReadState(notices[progress].Body);
        Check.Equal((byte)2,map.StateRaw);
        Check.True(map.Dungeons.Where(row=>row.RawA==0&&row.RawC==0)
            .Select(row=>checked((uint)row.DungeonIndex)).SequenceEqual(open));
        Check.Equal(0,f.Store.Commits);
        await LocalEntryTests.Send(client,15,new PacketWriter().U32(dungeon).Bytes(),3);
        Check.Bytes([1],(await Until(client,1,15)).Body);await Until(client,0,1947);
        await LocalEntryTests.Send(client,16,Entry(dungeon,4),4);
        Check.Equal((byte)1,(await Until(client,1,16)).Body[0]);await Until(client,0,1947);
        Check.Equal(1,f.Store.Commits);Check.Equal((ushort)126,f.Players[0].Account.Selected!.Gameplay.Progression.Fatigue);
        await LocalEntryTests.Send(client,37,new byte[8],94);
        var loaded=await Until(client,1,37);
        Check.Equal((ushort)94,loaded.Sequence);Check.Bytes([1],loaded.Body);await Until(client,0,1947);
        var run=f.Coordinator.For(f.Leader)!.Run;
        byte[] death=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(death,LocalDungeonNavigation.ActorBase(run));
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Leader.Character);death[30]=1;
        await LocalEntryTests.Send(client,39,death,6);var returned=await CollectUntil(client,0,1947);
        var expected=LocalEntryModule.View(f.Players[0].Account.Selected!) with {Town=93,Area=2,X=700,Y=260,Direction=5,AreaState=0};
        Check.Bytes(LocalEntryPackets.Town(expected),returned.Single(packet=>packet.Class==0&&packet.Opcode==24).Body);
        Check.True(f.Coordinator.For(f.Leader)!.ClearedDungeons.Contains(dungeon));
        Check.Equal(LocalDungeonPhase.Idle,f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        await ConfirmRecovery(f.Players[0],f.Memory);
        await LocalEntryTests.Send(client,15,new byte[4],7);
        var reopened=await CollectUntil(client,0,1947);
        var next=LocalExilePackets.ReadState(reopened.Single(packet=>packet.Opcode==1948).Body);
        Check.Equal((byte)2,next.Dungeons.Single(row=>row.DungeonIndex==dungeon).RawC);
        Check.Bytes(LocalDungeonPackets.Permissions(mode.Dungeons.Where(row=>row.Dungeon.Id!=dungeon&&(row.Kind==0||opensFortress&&row.Kind==1))
            .Select(row=>row.Dungeon.Id).ToArray()),reopened.Single(packet=>packet.Opcode==5).Body);
        Check.Equal((ushort)126,f.Players[0].Account.Selected!.Gameplay.Progression.Fatigue);
        await LocalEntryTests.Send(client,1735,[],8);
        Check.Bytes([1],(await Until(client,1,1735)).Body);await Until(client,0,1947);
        Check.Equal(0,sink.Count("ConnectionFailure"));
        await server.StopAsync();
    }

    private static async Task NormalSoloImmediateRewardTcp()
    {
        var clock=new LocalPartyDungeonCoordinatorTests.ManualClock();
        await using var f=await ExileCoordinatorTests.Fixture.Create(0,1,combat:true,rewards:true,timeProvider:clock);
        await WirePlayer(f.Players[0],f.Memory);
        var blackCatalog=new EmptyBlackCatalog();
        var black=new LocalBlackPurgatoryCoordinator(f.World,f.Memory,f.Memory,new EmptyBlackStore(),blackCatalog);
        var module=new LocalBlackExileModule(f.World,f.Coordinator,black,f.Catalog,blackCatalog,new Quests(),f.Memory,clock);
        var lifecycle=new LocalDeathLifecycle(new ConnectedLobby(),timeProvider:clock,raids:module);
        var sink=new MemorySink();await using var server=Server(72,f.Players[0].Session,f.World,module,sink);
        await server.StartAsync();using var client=await Connect(server.GameChannelPort(72));
        await LocalEntryTests.Send(client,1816,[],1);
        Check.Bytes([1],(await Until(client,1,1816)).Body);
        await Until(client,0,1947);
        var context=server.OnlineGameContexts().Single(peer=>peer.ChannelId==72);
        await lifecycle.OpenedAsync(TransportKind.Game,context,CancellationToken.None);
        try {clock.Advance(TimeSpan.FromSeconds(3));Check.Equal((byte)2,LocalExilePackets.ReadState((await Until(client,0,1948)).Body).StateRaw);}
        finally {await lifecycle.ClosedAsync(TransportKind.Game,context.Session);}
        await Until(client,0,1947);
        var mode=f.Catalog.Get(0)!;
        uint[] route=mode.Dungeons.Where(d=>d.Slot is 0 or 3 or 4).Select(d=>d.Dungeon.Id).ToArray();
        ushort seq=2;
        foreach(uint dungeon in route)
        {
            await LocalEntryTests.Send(client,15,new byte[4],seq++);await CollectUntil(client,0,1947);
            await LocalEntryTests.Send(client,15,new PacketWriter().U32(dungeon).Bytes(),seq++);
            Check.Bytes([1],(await Until(client,1,15)).Body);await Until(client,0,1947);
            await LocalEntryTests.Send(client,16,Entry(dungeon,4),seq++);
            Check.Equal((byte)1,(await Until(client,1,16)).Body[0]);await Until(client,0,1947);
            await LocalEntryTests.Send(client,37,new byte[8],seq++);
            Check.Bytes([1],(await Until(client,1,37)).Body);await Until(client,0,1947);
            var run=f.Coordinator.For(f.Leader)!.Run;
            byte[] death=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(death,LocalDungeonNavigation.ActorBase(run));
            BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Leader.Character);death[30]=1;death[^1]=0xA5;
            await LocalEntryTests.Send(client,39,death,seq++);
            var clearBatch=await CollectUntil(client,0,1947);
            if(dungeon!=mode.FinalDungeon.Dungeon.Id)await ConfirmRecovery(f.Players[0],f.Memory);
            else Check.True(clearBatch.Any(p=>p.Class==0&&p.Opcode==13),"Final C39 must project updated inventory bag");
        }
        var state=f.Coordinator.For(f.Leader)!;
        Check.Equal(LocalExilePhase.Cleared,state.Phase);Check.True(state.RewardsClaimed);
        Check.Equal(2L,LocalItemRules.All(f.Memory.Accounts[f.Players[0].Account.Account].Assets).Where(i=>i.Template.TemplateId==500).Sum(i=>(long)i.Count));
        int commitsBeforeMovie=f.Store.Commits;
        await LocalEntryTests.Send(client,1645,[1],seq++);
        var movieBatch=await CollectUntil(client,0,1947);
        Check.Equal(commitsBeforeMovie,f.Store.Commits);
        Check.True(movieBatch.Any(p=>p.Class==0&&p.Opcode==1661),"C1645 replay must display N1661 reward window");
        Check.Equal(0,sink.Count("ConnectionFailure"));
        await server.StopAsync();
    }

    private static async Task RaidPresence()
    {
        await using var f=await ExileCoordinatorTests.Fixture.Create(0,4);
        foreach(var player in f.Players)await WirePlayer(player,f.Memory);
        await f.Players[1].Change(character=>character with {Town=2},f.Memory);
        var received=new List<byte[]>();RouteContext[] peers=[];
        var source=new RouteContext(f.Players[0].Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=72,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers,
                TrySendBatch=(_,guard)=>guard()};
        var target=new RouteContext(f.Players[1].Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=72,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers,
                TrySendBatch=(frames,guard)=>{if(!guard())return false;received.AddRange(frames);return true;}};
        peers=[source,target];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,35,1,new byte[7]),TransportKind.Game,PacketDirection.ClientToServer);
        await new LocalPartyModule(f.World).HandleAsync(packet,new MoveFixture(f.Players[0]),source,CancellationToken.None);
        Check.True(received.Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient)).Any(item=>item.Opcode==22),
            "Eligible peers in the same native lobby must see movement regardless of saved ordinary town");
    }
    private sealed class MoveFixture(LocalPartyDungeonCoordinatorTests.Player player):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var channel=player.Session.Snapshot.Get<LocalChannelState>()!;
            await player.Publish(channel with {Position=channel.Position! with {X=991}});
            return new("LocalEntrySpecialLobbyMovement");
        }
    }
    internal static async Task ConfirmRecovery(LocalPartyDungeonCoordinatorTests.Player player,ILocalAssetsStore store)
    {
        Check.True(player.Session.Snapshot.Get<LocalTownRecovery>()?.Current(player.Account)==true);
        var effect=await new LocalRevivalExecutor(store,new FoundationExecutor()).ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),
            new(player.Session.Id,player.Session.Snapshot),CancellationToken.None);
        Check.True(effect.Outcome is LocalTownRecoveryOutcome {Restored:true});
        await player.Publish(((IModuleOutcome)effect.Outcome!).StateChanges.ToArray());
    }
    internal static Task WirePlayer(LocalPartyDungeonCoordinatorTests.Player player,LocalPartyDungeonCoordinatorTests.MemoryStore store)
        =>player.Change(character=>character with {Stats=new(new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats.Values.SetItems(character.Stats.Values))},store);

    private sealed class ConnectedLobby : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }

    internal static TcpServer Server(ushort channel,GameSession owner,LocalPartyWorld world,LocalBlackExileModule module,MemorySink sink,Func<GameSession>? sessionFactory=null)
    {
        var routes=new RouteRegistry(new ushort[]{15,16,37,45,39,40,41,42,132,191,72,117,1645,1735}.Select(op=>
            new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Unexpected()))
            .Concat(LocalFateExchangeModule.Routes()));
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){{channel,0}},MaximumConnections=4,SendQueueCapacity=16};
        return new(options,routes,sink,NullLogger.Instance,sessionFactory??(()=>owner),nativePartyNotices:true,nativeChannelInformation:true,partyWorld:world,raids:module);
    }
    internal static async Task<Socket> Connect(int port)
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await socket.ConnectAsync(IPAddress.Loopback,port,timeout.Token);return socket;}
        catch{socket.Dispose();throw;}
    }
    internal static async Task<WirePacket> Until(Socket socket,byte packetClass,ushort opcode)
    {
        for(int i=0;i<128;i++)
        {var packet=await LocalEntryTests.Read(socket);if(packet.Class==packetClass&&packet.Opcode==opcode)return packet;}
        throw new InvalidDataException($"Raid TCP did not produce {packetClass}/{opcode} within a bounded batch");
    }
    internal static async Task<List<WirePacket>> CollectUntil(Socket socket,byte packetClass,ushort opcode)
    {
        var packets=new List<WirePacket>();
        for(int i=0;i<128;i++)
        {var packet=await LocalEntryTests.Read(socket);packets.Add(packet);if(packet.Class==packetClass&&packet.Opcode==opcode)return packets;}
        throw new InvalidDataException("Raid TCP batch exceeded its packet bound");
    }
    internal static byte[] Entry(uint dungeon,byte difficulty)
        =>new PacketWriter().U32(dungeon).U8(difficulty).U16(0).U8(0).U8(0).U16(ushort.MaxValue).U32(0).U8(0).U32(0).U8(0).Bytes();
    private sealed class Unexpected:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>throw new InvalidDataException("Raid packet bypassed its coordinator");}
    internal sealed class Quests:ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;}
    internal sealed class EmptyBlackCatalog:ILocalBlackPurgatoryCatalog
    {public ImmutableArray<LocalBlackPurgatoryModeDefinition> Modes=>[];public LocalBlackPurgatoryModeDefinition? Get(ushort mode)=>null;}
    private sealed class EmptyBlackStore:ILocalBlackPurgatoryStore
    {public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members,CancellationToken token)=>throw new NotSupportedException();}
}

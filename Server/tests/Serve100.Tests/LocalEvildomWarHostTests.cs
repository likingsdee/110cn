using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalEvildomWarHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom actual authenticated TCP accepts native type5 C12 and projects the actual roster",CreateParty);
        yield return ("Evildom actual TCP starts its shared admission countdown selects loads retreats and closes through the lifecycle clock",Lifecycle);
        yield return ("Evildom party visibility broadcasts channel lobby movement without using or saving the ordinary town",LobbyMovement);
        yield return ("Evildom entry counters refresh from the current committed ledger on native waiting-area changes",WaitingCounters);
        yield return ("Evildom delayed required selector remains before its committed scene entry",DelayedSelector);
        yield return ("Evildom queued committed kill notifications survive the next legal room transition",DelayedCombat);
        yield return ("Evildom delayed committed start acknowledgement survives its countdown transition",DelayedStart);
        yield return ("Evildom native retreat queued on the Host gate cannot retire a replacement scene",StaleHostRetreat);
        yield return ("Evildom existing Host clock closes a loading timeout for every actual member",LoadingExpiry);
        yield return ("Evildom native combat enters the shared Host and explicitly refuses an unprepared combat service",CombatRoute);
        yield return ("Evildom actual TCP preserves lobby C36 transfers and refuses area drift after shared admission",AdmittedAreaChange);
        yield return ("Evildom actual TCP claims the committed final movie once and returns without a failure movie",RewardLifecycle);
        yield return ("Evildom actual TCP saves self death revives with one coin and retreats on the shared death clock",PlayerLifecycle);
    }

    private static async Task CreateParty()
    {
        await using var f=await Fixture.Create();
        ushort sequence=await f.Send(12,CreateBody(2));
        var ack=await f.Read(1,12,sequence);
        Check.Bytes(LocalOculusPackets.CommandAccepted(),ack.Body);
        var roster=await f.Read(0,9,0);
        Check.True(roster.Body.Contains((byte)5));
        var identity=LocalPartyIdentity.CaptureEvildom(f.Session,54)!;
        Check.True(identity is not null);
        var actual=f.World.For(identity!)!;
        Check.Equal((byte)5,actual.Settings.SemiRaidType);Check.Equal((ushort)2,actual.Settings.SemiRaidMode);
        Check.Equal(f.Session.Id,actual.Leader);Check.Equal(1,actual.Members.Length);
        Check.Equal(f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id,actual.Members[0].Identity.Character);
    }

    private static byte[] CreateBody(ushort mode)=>new PacketWriter().U8(0).U8(0).U32(0)
        .U8(mode is 0 or 1?(byte)4:(byte)1).U32(0).U8(5).U16(0).U8(0).U8(5).U16(mode).U8(0).Bytes();

    private static async Task Lifecycle()
    {
        await using var f=await Fixture.Create();
        ushort sequence=await f.Send(12,CreateBody(2));await f.Read(1,12,sequence);await f.Read(0,9,0);
        sequence=await f.Send(1644,[]);
        Check.Bytes(LocalOculusPackets.CommandAccepted(),(await f.Read(1,1644,sequence).WaitAsync(TimeSpan.FromSeconds(3))).Body);
        var counts=await f.Read(0,537,sequence);Check.Bytes([0x34,0x15,0,0,0,0],counts.Body);
        Check.Equal((byte)1,(await f.Read(0,1659,sequence)).Body[0]);
        Check.Equal(1,f.Store.Commits);Check.True(f.Received.All(p=>p.Opcode is not (28 or 29)));
        f.Clock.Advance(TimeSpan.FromSeconds(5));Check.Equal((byte)2,(await f.Read(0,1659,0)).Body[0]);
        using var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);udp.Bind(new IPEndPoint(IPAddress.Loopback,0));
        ushort port=checked((ushort)((IPEndPoint)udp.LocalEndPoint!).Port);
        sequence=await f.Send(2,new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
            .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block([]).Bytes());
        Check.Bytes([1],(await f.Read(1,2,sequence)).Body);
        sequence=await f.Send(15,new PacketWriter().U32(5417).Bytes());Check.Bytes([1],(await f.Read(1,15,sequence)).Body);
        sequence=await f.Send(16,new PacketWriter().U32(5417).Raw(new byte[17]).Bytes());
        Check.Equal((byte)1,(await f.Read(1,16,sequence)).Body[0]);await f.Read(0,29,sequence);
        var occupied=await f.Read(0,1659,sequence).WaitAsync(TimeSpan.FromSeconds(3));
        Check.True(Enumerable.Range(0,4).Any(index=>occupied.Body[16+7*index]==1));
        sequence=await f.Send(37,new byte[8]);Check.Bytes([1],(await f.Read(1,37,sequence)).Body);await f.Read(0,120,sequence);
        Check.Equal(LocalDungeonPhase.Ready,f.Coordinator.ForSession(f.Session.Id)!.Run.Phase);
        var started=f.Coordinator.ForSession(f.Session.Id)!.Progress!.StartedAtTimestamp;
        sequence=await f.Send(72,[1,2,1]);Check.Bytes([1,1,2],(await f.Read(1,72,sequence)).Body);await f.Read(0,24,sequence);
        Check.Equal(LocalDungeonPhase.Idle,f.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(started,f.Coordinator.ForSession(f.Session.Id)!.Progress!.StartedAtTimestamp);
        sequence=await f.Send(1735,[]);Check.Bytes([1],(await f.Read(1,1735,sequence)).Body);
        Check.Equal((byte)5,(await f.Read(0,1659,sequence)).Body[0]);Check.True(!f.Coordinator.Contains(f.Session.Id));Check.Equal(1,f.Store.Commits);
    }

    private static async Task LobbyMovement()
    {
        await using var a=await Fixture.Create();await using var b=await Fixture.Create(2);
        // Connect both actual transports before exercising the projection boundary.
        ushort sequence=await a.Send(12,CreateBody(2));await a.Read(1,12,sequence);await a.Read(0,9,0);
        sequence=await b.Send(12,CreateBody(2));await b.Read(1,12,sequence);await b.Read(0,9,0);
        var before=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;var frames=new List<WirePacket>();RouteContext[] peers=[];
        RouteContext Context(GameSession session)=>new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {
            ChannelId=54,NativeChannelInformation=true,NativePartyNotices=true,OnlinePeers=()=>peers,
            TrySendBatch=(batch,guard)=>{if(guard())foreach(var raw in batch)frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return true;}
        };
        var source=Context(a.Session);var recipient=Context(b.Session);peers=[source,recipient];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,35,19,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await new LocalPartyModule(a.World).HandleAsync(packet,new MoveLobby(),source,CancellationToken.None);
        var position=frames.Single(p=>p.Opcode==22);
        Check.Equal((ushort)478,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(position.Body.AsSpan(2)));
        Check.True(ReferenceEquals(before,a.Session.Snapshot.Get<LocalAccountSnapshot>()));Check.Equal((byte)1,before.Selected!.Town);
    }
    private sealed class MoveLobby:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var channel=context.Session.Snapshot.Get<LocalChannelState>()!;
            await context.Session.SubmitAsync(new Publish([channel with {Position=channel.Position! with {X=478}}]),token);
            return new("Moved");
        }
    }
    private static async Task WaitingCounters()
    {
        await using var f=await Fixture.Create();
        ushort sequence=await f.Send(12,CreateBody(2));await f.Read(1,12,sequence);await f.Read(0,9,0);
        var packets=new List<WirePacket>();
        var context=new RouteContext(f.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,TrySendBatch=(frames,guard)=>{if(guard())foreach(var raw in frames)packets.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return true;}};
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalEntryPackets.TownChangeOpcode,44,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock).SyncCountersAsync(request,context,CancellationToken.None);
        Check.Bytes([0x34,0x15,0,0,1,1],packets.Single(p=>p.Opcode==537).Body);
    }
    private static async Task DelayedSelector()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(2);
        await f.Players[0].Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        await f.Run();var batches=new List<(WirePacket[] Packets,Func<bool> Guard)>();
        var context=new RouteContext(f.Leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,NativePartyNotices=true,NativeChannelInformation=true,
            TrySendBatch=(frames,guard)=>{batches.Add((frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToArray(),guard));return true;}};
        var host=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);
        WirePacket Request(ushort opcode,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,77,body),TransportKind.Game,PacketDirection.ClientToServer);
        await host.HandleAsync(Request(15,new PacketWriter().U32(5417).Bytes()),context,CancellationToken.None);
        var selector=batches.Single(batch=>batch.Packets.Any(packet=>packet.Opcode==27));Check.True(selector.Guard());
        await host.HandleAsync(Request(16,new PacketWriter().U32(5417).Raw(new byte[17]).Bytes()),context,CancellationToken.None);
        Check.True(selector.Guard(),"The queued native N27 was invalidated by its own successfully committed entry");
        Check.True(batches.Last().Packets.Any(packet=>packet.Opcode==29));
        var entry=batches.Last();
        await host.HandleAsync(Request(72,[1,2,1]),context,CancellationToken.None);
        Check.True(selector.Guard(),"A later committed retreat discarded the required selector prefix");
        Check.True(entry.Guard(),"A later committed retreat discarded the accepted entry prefix");
    }
    private static async Task DelayedCombat()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(2);f.Resources.SetRooms(true);
        await f.Players[0].Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        await f.Run();await f.Select();await f.Enter();await f.Load();
        var batches=new List<(WirePacket[] Packets,Func<bool> Guard)>();
        var context=new RouteContext(f.Leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,TrySendBatch=(frames,guard)=>{batches.Add((frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToArray(),guard));return true;}};
        var host=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
        var body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Leader.Character);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,91,body),TransportKind.Game,PacketDirection.ClientToServer);
        await host.HandleAsync(request,context,CancellationToken.None);
        var kill=batches.Single(batch=>batch.Packets.Any(packet=>packet.Opcode==38));Check.True(kill.Guard());
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0))).Accepted);
        Check.True(kill.Guard(),"The next room discarded committed death and experience notifications");
    }
    private static async Task DelayedStart()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(2);
        await f.Players[0].Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        var batches=new List<(WirePacket[] Packets,Func<bool> Guard)>();
        var context=new RouteContext(f.Leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,TrySendBatch=(frames,guard)=>{batches.Add((frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToArray(),guard));return true;}};
        var host=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);
        var start=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1644,81,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await host.HandleAsync(start,context,CancellationToken.None);
        var committed=batches.Single(batch=>batch.Packets.Any(p=>p is {Class:1,Opcode:1644}));Check.True(committed.Guard());
        f.Clock.Advance(TimeSpan.FromSeconds(5));Check.True(await host.TickAsync(context,CancellationToken.None));
        Check.True(committed.Guard(),"The queued committed start ACK was invalidated by its countdown clock");
        Check.Equal(1,f.Store.Commits);
    }
    private static async Task StaleHostRetreat()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(2);
        await f.Players[0].Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        await f.Run();await f.Select();await f.Enter();await f.Load();
        var packets=new List<WirePacket>();
        var context=new RouteContext(f.Leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,TrySendBatch=(frames,guard)=>{if(guard())packets.AddRange(frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));return true;}};
        var host=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);
        var control=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,191,83,[1,0]),TransportKind.Game,PacketDirection.ClientToServer);
        await host.HandleAsync(control,context,CancellationToken.None);
        Check.True(packets.Any(packet=>packet is {Class:0,Opcode:170}));
        Check.True(packets.All(packet=>packet is not {Class:1,Opcode:191}),"Native scene control has no class1 acknowledgement");
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,72,82,[1,2,1]),TransportKind.Game,PacketDirection.ClientToServer);
        var gate=LocalSessionProjectionGate.For(f.Leader.Session);await gate.WaitAsync();Task<RouteResult?> stale;
        Guid replacement;
        try
        {
            stale=host.HandleAsync(request,context,CancellationToken.None).AsTask();Check.True(!stale.IsCompleted);
            var old=f.Coordinator.For(f.Leader)!.Run.RunId;
            await f.Coordinator.ExecuteAsync(f.Leader,new LocalEvildomWarRetreatCommand(old));
            await f.Select();await f.Enter();await f.Load();replacement=f.Coordinator.For(f.Leader)!.Run.RunId;Check.True(replacement!=old);
        }
        finally{gate.Release();}
        Check.Equal("LocalEvildomWarRejected",(await stale!)!.Outcome);
        Check.Equal(replacement,f.Coordinator.For(f.Leader)!.Run.RunId);Check.Equal(1,f.Store.Commits);
    }
    private static async Task LoadingExpiry()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(0);
        foreach(var player in f.Players)await player.Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        await f.Run();await f.Select();await f.Enter();var received=new Dictionary<Guid,List<WirePacket>>();RouteContext[] peers=[];
        peers=f.Players.Select(player=>new RouteContext(player.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,OnlinePeers=()=>peers,TrySendBatch=(frames,guard)=>
            {if(guard())received[player.Session.Id]=frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)).ToList();return true;}}).ToArray();
        var host=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);f.Clock.Advance(LocalEvildomWarCoordinator.LoadingTimeout);
        Check.True(await host.TickAsync(peers[1],CancellationToken.None));Check.Equal(0,received.Count);
        Check.True(await host.TickAsync(peers[0],CancellationToken.None));Check.Equal(4,received.Count);
        foreach(var player in f.Players)
        {
            Check.True(received[player.Session.Id].Any(packet=>packet.Opcode==1659&&packet.Body[0]==5));
            Check.True(received[player.Session.Id].Any(packet=>packet.Opcode==24));
            Check.Equal(LocalDungeonState.Empty,player.Session.Snapshot.Get<LocalDungeonState>()!);
            Check.Equal(LocalEvildomWarMemberState.Empty,player.Session.Snapshot.Get<LocalEvildomWarMemberState>()!);
        }
        Check.True(!f.Coordinator.Contains(f.Leader.Session.Id));Check.Equal(1,f.Store.Commits);
    }
    private static async Task CombatRoute()
    {
        await using var f=await LocalEvildomWarRuntimeTests.Fixture.Create(2);
        await f.Players[0].Change(c=>c with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats},f.Store);
        await f.Run();await f.Select();await f.Enter();await f.Load();
        var packets=new List<WirePacket>();
        var context=new RouteContext(f.Leader.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {ChannelId=54,TrySendBatch=(frames,guard)=>{if(guard())packets.AddRange(frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));return true;}};
        byte[] body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,402);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,84,body),TransportKind.Game,PacketDirection.ClientToServer);
        var result=await new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock).HandleAsync(request,context,CancellationToken.None);
        Check.True(result is not null,"The real native combat request escaped the shared Host");
        Check.Equal("LocalEvildomWarRejected",result!.Outcome);
        Check.Bytes(LocalDungeonPackets.DeathRejected(402),packets.Single(packet=>packet is {Class:1,Opcode:39}).Body);
        Check.True(packets.All(packet=>packet.Opcode is not (31 or 35 or 46 or 1661)));
    }
    private static async Task AdmittedAreaChange()
    {
        await using var f=await Fixture.Create();
        static byte[] Change(byte from,byte to)=>new PacketWriter().U32(67).U8(to).U16(468).U16(208).U8(0)
            .U32(67).U8(from).Raw(new byte[6]).Bytes();
        ushort sequence=await f.Send(36,Change(2,1));await f.Read(0,24,sequence);await f.Read(0,537,sequence);
        Check.Equal((ushort)1,f.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        sequence=await f.Send(36,Change(1,2));await f.Read(0,24,sequence);await f.Read(0,537,sequence);
        Check.Equal((ushort)2,f.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        sequence=await f.Send(12,CreateBody(2));await f.Read(1,12,sequence);await f.Read(0,9,0);
        sequence=await f.Send(1644,[]);await f.Read(1,1644,sequence);await f.Read(0,1659,sequence);
        var before=f.Session.Snapshot.Get<LocalChannelState>();
        sequence=await f.Send(36,Change(2,1));
        Check.Bytes(LocalEntryPackets.TownChangeRejected(67,1),(await f.Read(1,36,sequence).WaitAsync(TimeSpan.FromSeconds(3))).Body);
        Check.True(ReferenceEquals(before,f.Session.Snapshot.Get<LocalChannelState>()));
        Check.True(f.Coordinator.Contains(f.Session.Id));Check.Equal(1,f.Store.Commits);
    }

    private static async Task RewardLifecycle()
    {
        await using var f=await Fixture.Create(rewards:true);
        ushort sequence=await f.Send(12,CreateBody(2));await f.Read(1,12,sequence);await f.Read(0,9,0);
        sequence=await f.Send(1644,[]);await f.Read(1,1644,sequence);await f.Read(0,1659,sequence);
        f.Clock.Advance(TimeSpan.FromSeconds(5));await f.Read(0,1659,0);
        using var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);udp.Bind(new IPEndPoint(IPAddress.Loopback,0));
        ushort port=checked((ushort)((IPEndPoint)udp.LocalEndPoint!).Port);
        sequence=await f.Send(2,new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
            .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block([]).Bytes());await f.Read(1,2,sequence);
        foreach(var kind in new[]{LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal,LocalEvildomWarDungeonAttribute.Final})
        {
            uint route=f.Coordinator.ForSession(f.Session.Id)!.Progress!.Dungeons.Single(row=>row.Attribute==kind).DungeonId;
            sequence=await f.Send(15,new PacketWriter().U32(route).Bytes());await f.Read(1,15,sequence);
            sequence=await f.Send(16,new PacketWriter().U32(route).Raw(new byte[17]).Bytes());await f.Read(1,16,sequence);await f.Read(0,1659,sequence);
            sequence=await f.Send(37,new byte[8]);await f.Read(1,37,sequence);await f.Read(0,120,sequence);
            f.Clock.Advance(TimeSpan.FromSeconds(1));
            ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.ForSession(f.Session.Id)!.Run);
            var body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
            sequence=await f.Send(39,body);await f.Read(0,38,sequence);
            var progress=await f.Read(0,1659,sequence);Check.Equal(kind==LocalEvildomWarDungeonAttribute.Final?(byte)3:(byte)2,progress.Body[0]);
            var confirmation=new byte[39];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(confirmation,f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),actor);
            sequence=await f.Send(117,confirmation);
            Check.Bytes(LocalDungeonSettlementPackets.ObjectConfirmed(actor),(await f.Read(0,115,sequence)).Body);
        }
        Check.True(f.Coordinator.ForSession(f.Session.Id)!.Progress!.Completed);
        sequence=await f.Send(1645,[1]);var awarded=await f.Read(0,1661,sequence);
        Check.Bytes(new PacketWriter().U32(3000).U8(1).U8(0).U8(1).U8(0).U32(100).U32(3).U32(0).Bytes(),awarded.Body);
        Check.Equal(3U,f.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(row=>row.Template.TemplateId==100).Count);
        int writes=f.Store.Commits;sequence=await f.Send(1645,[1]);Check.Bytes(awarded.Body,(await f.Read(0,1661,sequence)).Body);Check.Equal(writes,f.Store.Commits);
        sequence=await f.Send(72,[1,2,1]);await f.Read(1,72,sequence);await f.Read(0,24,sequence);
        Check.True(!f.Coordinator.Contains(f.Session.Id));
        Check.True(f.Received.All(packet=>packet.Opcode is not (31 or 35)||packet.Class!=0));
        Check.True(f.Received.All(packet=>packet is not {Class:1,Opcode:1645}));
        Check.True(f.Received.All(packet=>packet.Opcode!=1659||packet.Body[0]!=5),"A successful reward exit projected the failure movie");
    }

    private static async Task PlayerLifecycle()
    {
        await using var f=await Fixture.Create();var initial=f.Store.Accounts.Values.Single();
        var funded=initial.Assets with {Coin=3};f.Store.Accounts[initial.Account.Account]=initial with {Assets=funded};
        await f.Session.SubmitAsync(new Publish([funded]));
        ushort sequence=await f.Send(12,CreateBody(2));await f.Read(1,12,sequence);await f.Read(0,9,0);
        sequence=await f.Send(1644,[]);await f.Read(1,1644,sequence);await f.Read(0,1659,sequence);
        f.Clock.Advance(TimeSpan.FromSeconds(5));await f.Read(0,1659,0);
        using var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);udp.Bind(new IPEndPoint(IPAddress.Loopback,0));
        ushort port=checked((ushort)((IPEndPoint)udp.LocalEndPoint!).Port);
        sequence=await f.Send(2,new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
            .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block([]).Bytes());await f.Read(1,2,sequence);
        sequence=await f.Send(15,new PacketWriter().U32(5417).Bytes());await f.Read(1,15,sequence);
        sequence=await f.Send(16,new PacketWriter().U32(5417).Raw(new byte[17]).Bytes());await f.Read(1,16,sequence);await f.Read(0,1659,sequence);
        sequence=await f.Send(37,new byte[8]);await f.Read(1,37,sequence);await f.Read(0,120,sequence);
        ushort character=f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
        sequence=await f.Send(40,new PacketWriter().U16(10).U16(20).U16(character).Bytes());
        Check.Bytes(LocalRevivalPackets.State(character,false),(await f.Read(0,32,sequence)).Body);
        Check.Equal(0U,f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        sequence=await f.Send(41,new PacketWriter().U16(character).Bytes());
        Check.Bytes(LocalRevivalPackets.Accepted(character),(await f.Read(1,41,sequence)).Body);
        await f.Read(0,32,sequence);await f.Read(0,14,sequence);Check.Equal(2L,f.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        int notices=f.Received.Count(packet=>packet.Opcode==32),writes=f.Store.Commits;
        sequence=await f.Send(41,new PacketWriter().U16(character).Bytes());Check.Bytes(LocalRevivalPackets.Rejected(),(await f.Read(1,41,sequence)).Body);
        Check.Equal(notices,f.Received.Count(packet=>packet.Opcode==32));Check.Equal(writes,f.Store.Commits);
        sequence=await f.Send(40,new PacketWriter().U16(10).U16(20).U16(character).Bytes());await f.Read(0,32,sequence);
        f.Clock.Advance(TimeSpan.FromSeconds(10));await f.Read(0,24,0).WaitAsync(TimeSpan.FromSeconds(3));
        Check.True(f.Coordinator.Contains(f.Session.Id));Check.Equal(LocalDungeonPhase.Idle,f.Coordinator.ForSession(f.Session.Id)!.Run.Phase);
        Check.True(f.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp>0);Check.Equal(2L,f.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
    }

    private sealed class Fixture : IAsyncDisposable,IConnectionLifecycle
    {
        private readonly ushort _id;
        private Fixture(ushort id)=>_id=id;
        private readonly CancellationTokenSource _stop=new(TimeSpan.FromSeconds(30));
        private readonly byte[] _key=RandomNumberGenerator.GetBytes(32);
        private readonly Socket _socket=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        private ushort _sequence;
        public GameSession Session {get;private set;}=null!;
        public LocalPartyWorld World {get;}=new();
        public LocalEvildomWarRuntimeTests.MemoryStore Store {get;}=new();
        public LocalEvildomWarRuntimeTests.ManualClock Clock {get;}=new();
        public LocalEvildomWarCoordinator Coordinator {get;private set;}=null!;
        public List<WirePacket> Received {get;}=[];
        public TcpServer Server {get;private set;}=null!;
        private LocalEntryModule? _entry;
        public static async Task<Fixture> Create(ushort id=1,bool rewards=false)
        {
            var f=new Fixture(id);
            try
            {
                f._entry=new(f.Store,[],()=>f.Server.GamePort);
                var routes=LocalOculusModule.Routes(f._entry.Routes(),new EmptyOculus());
                var catalog=new LocalEvildomWarRuntimeTests.Catalog(2);
                if(rewards)
                {
                    LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
                    {var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room]}};}
                    catalog.Mode=catalog.Mode with {RewardGroupIds=[0],Rules=catalog.Mode.Rules with {RewardGroups=[new(0,[ImmutableArray.Create(0,0,100,3,10000)])]},
                        Dungeons=catalog.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(catalog.Mode.HiddenDungeon)};
                }
                f.Coordinator=new(f.World,f.Store,f.Store,f.Store,catalog,f.Clock,
                    combat:new(new LocalEvildomWarRuntimeTests.CombatQuests(),new LocalEvildomWarRuntimeTests.CombatProgression(),new LocalEvildomWarRuntimeTests.CombatExperience()),
                    rewards:rewards?new LocalEvildomWarRuntimeTests.RewardCatalog():null);
                var war=new LocalEvildomWarHost(f.World,f.Coordinator,f.Store,f.Clock);
                f.Server=new(new(){GamePort=0,ChannelPort=0,AdditionalGameChannels=new Dictionary<int,int>{{54,0}}},
                    RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,
                    ()=>f.Session=new GameSession(16,new Publisher(new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),new LobbyRoutes()))),
                    new LocalDeathLifecycle(f,timeProvider:f.Clock,evildomWar:war),nativePartyNotices:true,nativeChannelInformation:true,
                    cloudAdmission:new CloudTunnelAdmission(f._key),partyWorld:f.World,evildomWar:war);
                await f.Server.StartAsync(f._stop.Token);
                await f._socket.ConnectAsync(IPAddress.Loopback,f.Server.GameChannelPort(54),f._stop.Token);
                var ticket=CloudTunnelTicket.Create(f._key,"cloud:"+id,DateTimeOffset.UtcNow);
                await f._socket.SendAsync(ticket,SocketFlags.None,f._stop.Token);
                byte[] proof=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
                int read=0;while(read<proof.Length)read+=await f._socket.ReceiveAsync(proof.AsMemory(read),SocketFlags.None,f._stop.Token);
                Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(proof));return f;
            }
            catch{await f.DisposeAsync();throw;}
        }
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;
            var source=LocalEvildomWarAdmissionTests.Source(_id);
            var character=source.Account.Selected! with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats};
            var account=source.Account with {OwnerGuid=context.Session.Id,Selected=character,Characters=[character]};
            var assets=source.Assets with {Owner=context.Session.Id};Store.Accounts.Add(account.Account,new(account,assets));
            await context.Session.SubmitAsync(new Publish([account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,2,468,208,0))
                {SpecialChannelId=54,SelectionGeneration=1}]),token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
        public async Task<ushort> Send(ushort opcode,byte[] body)
        {
            ushort sequence=++_sequence;var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);
            int sent=0;while(sent<raw.Length)sent+=await _socket.SendAsync(raw.AsMemory(sent),SocketFlags.None,_stop.Token);return sequence;
        }
        public async Task<WirePacket> Read(byte packetClass,ushort opcode,ushort sequence)
        {
            while(true)
            {
                var packet=await LocalEntryTests.Read(_socket);
                Received.Add(packet);
                if(packet.Class==packetClass&&packet.Opcode==opcode&&packet.Sequence==sequence)return packet;
                if(packet.Class==1)throw new InvalidDataException($"Unexpected TCP ACK {packet.Opcode}/{packet.Sequence}; expected {opcode}/{sequence}");
            }
        }
        public async ValueTask DisposeAsync()
        {
            _socket.Dispose();if(Server is not null)await Server.DisposeAsync();
            if(Session is not null)await Session.DisposeAsync();await World.DisposeAsync();_entry?.Dispose();_stop.Dispose();
        }
    }
    private sealed record Publish(ImmutableArray<IModuleState> States):SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"FixturePublished";}
    private sealed class Publisher(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Publish p?ValueTask.FromResult(new CommandEffect("Fixture",new Published(p.States))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class EmptyOculus:ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes=>[];
        public LocalOculusModeDefinition? Get(ushort mode)=>null;
    }
    private sealed class LobbyRoutes:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==67&&area is 1 or 2&&x<2000&&y<600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>from.Town==67&&to.Town==67
            &&from.Area!=to.Area&&AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
}

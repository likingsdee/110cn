using Serve100.Host;
using Serve100.Protocol;
using Serve100.Game;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static class LocalClientReportTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native client reports expose only twenty-seven evidenced command routes",Routes);
        yield return("Native client report independent fields reject truncated counted and conditional tails",Vectors);
        yield return("Native client reports allow preauthentication observations but never authorize connection checks",EarlyReports);
        yield return("Unknown security report subtypes remain unavailable without parsed fields or replies",UnknownSecurity);
        yield return("Inform notice opcodes 495/469 are observed without a guessed reply",InformNotices);
        yield return("Client100 handshake 1554 637 use exact success bodies",Handshake);
        yield return("Client100 aura teleport 462 sends exact success with area and town projections",()=>AuraHandshake(true));
        yield return("Client100 aura teleport 462 sends exact rejection when no aura is worn",()=>AuraHandshake(false));
        yield return("Native client report TCP preserves authentication and rejects unavailable features without extra ACK",Tcp);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Native client reports check durable owners without selected character or writes",DurableOwner);}
    private static Task Routes()
    {
        var routes=LocalClientReportModule.Routes();
        Check.True(routes.Select(row=>row.Key).ToHashSet().SetEquals(
            new ushort[]{1270,123,171,1256,1314,1563,1134,468,585,433,943,1566,744,1419,1280,1281,250,279,194,862,1499,1532,1927,465,417,682,122}
                .Select(op=>new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,op))));
        return Task.CompletedTask;
    }
    private static readonly (ushort Opcode,string Hex)[] Reports=
    [
        (123,"010000000200000003000000040000000500000006000000"),
        (171,"800104014433221188776655020403020108070605030A0000000B000000040C0000000D000000"),
        (1256,"0102030405060708090A0B0C0D0200000003040506"),
        (1314,"0102030405060708090A0B0C0D01000000020000000300000004000000"),
        (1563,"02000000010000006400000002000000C8000000"),
        (1134,"01000000E903000002000000010300000004000000"),
        (468,"01020403020111112222333344440502"),
        (585,"320000000C000000616263646566313233343536")
    ];
    private static readonly (ushort Opcode,byte[] Body)[] NativeReports=
    [
        (1566,[17,0,0,0]),
        (744,new byte[744]),
        (1419,new PacketWriter().U32(11).U16(4).Raw(new byte[168]).Bytes()),
        (1280,[0x58,0x1A,0x62,0x1D]),
        (1281,Convert.FromHexString("010097E1F5050B040040B64014")),
        (250,Convert.FromHexString("010000530000000100D210000002000000000003000000000004007E00000005000000000006000000000009003C2900000700000008000000")),
        (279,[2,0,0]),
        (585,Convert.FromHexString("0E000000220000000B000000")),
        (194,new byte[362]),
        (194,[..new byte[361],0x01,..Convert.FromHexString("01B50D4000")]),
        (194,[..new byte[361],0x04,..new byte[20]]),
        (862,[0xFF]),
        (1499,Convert.FromHexString("01000100")),
        (1532,Convert.FromHexString("0100680001")),
        (1532,Convert.FromHexString("0200090001007F0001")),
        (1532,Convert.FromHexString("03000800010048000100490001")),
        (1532,Convert.FromHexString("0400080002004800050049000400F50002")),
        (1927,new byte[17]),
        (465,new byte[6]),
        (465,new byte[10]),
        (417,[0,12,0,0,0,.."hotkey.apply"u8]),
        (417,[0,11,0,0,0,.."hotkey.open"u8]),
        (682,[1]),
        (122,[2,0,0,9,0,0,0,4,0,0,0,0xB9,0xFE,0xB9,0xFE]),
        (122,[3,0,0,5,0,0,0,2,0,0,0,0x41,0x42])
    ];
    private static Task Vectors()
    {
        Check.Equal(6,LocalClientReportPackets.Read(123,Convert.FromHexString(Reports[0].Hex)).Values.Length);
        Check.Equal(3u,LocalClientReportPackets.Read(123,Convert.FromHexString(Reports[0].Hex)).Values[2]);
        foreach(var (op,hex) in Reports)
        {
            byte[] body=Convert.FromHexString(hex);
            Check.True(LocalClientReportPackets.Read(op,body).Available);
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(op,body[..^1]));
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(op,[..body,0]));
        }
        Check.Equal(4,LocalClientReportPackets.Read(171,Convert.FromHexString(Reports[1].Hex)).Count);
        Check.Equal(2u,LocalClientReportPackets.Read(1256,Convert.FromHexString(Reports[2].Hex)).Values[0]);
        foreach(ushort op in new ushort[]{1563,1134})
        {
            Check.Equal(0,LocalClientReportPackets.Read(op,new byte[4]).Count);
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(op,[255,255,255,255]));
        }
        Check.Equal(64,LocalClientReportPackets.Read(1563,[64,0,0,0,..new byte[512]]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1563,[65,0,0,0,..new byte[520]]));
        Check.Equal(55,LocalClientReportPackets.Read(1134,[55,0,0,0,..new byte[935]]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1134,[56,0,0,0,..new byte[952]]));
        var badSpec=Convert.FromHexString(Reports[1].Hex);badSpec[2]=3;
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(171,badSpec));
        Check.True(LocalClientReportPackets.Read(1270,[]).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1270,[0]));
        Check.True(!LocalClientReportPackets.Read(433,[6,1,2,3,4,5,6]).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(433,[6,1,2]));
        Check.True(!LocalClientReportPackets.Read(943,new byte[15]).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(943,new byte[14]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(943,new byte[16]));
        foreach(uint subtype in new uint[]{15,48,79})
        {
            byte[] b=new PacketWriter().U32(subtype).U32(1).Bytes();
            Check.Equal(subtype,LocalClientReportPackets.Read(585,b).Subtype!.Value);
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,b[..^1]));
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,[..b,0]));
        }
        Check.True(LocalClientReportPackets.Read(585,Convert.FromHexString("370000000100000002000000")).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,Convert.FromHexString("3700000001000000")));
        Check.True(LocalClientReportPackets.Read(585,Convert.FromHexString("4E000000020000002701")).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,Convert.FromHexString("4E0000000100000027")));
        Check.True(LocalClientReportPackets.Read(585,new PacketWriter().U32(78).Block(new byte[256]).Bytes()).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,new PacketWriter().U32(78).Block(new byte[258]).Bytes()));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,Convert.FromHexString("32000000FFFFFFFF")));
        foreach(uint subtype in new uint[]{0,1,2,3,6,19,41,42,49,56,58,61,84})
        {
            byte[] b=new PacketWriter().U32(subtype).U32(1).Bytes();
            Check.True(LocalClientReportPackets.Read(585,b).Available);
            Check.Equal(1u,LocalClientReportPackets.Read(585,b).Values.Single());
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,b[..^1]));
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,[..b,0]));
        }
        foreach(uint subtype in new uint[]{14,62,63})
        {
            byte[] b=new PacketWriter().U32(subtype).U32(1).U32(2).Bytes();
            Check.True(LocalClientReportPackets.Read(585,b).Available);
            Check.Equal(2u,LocalClientReportPackets.Read(585,b).Values[1]);
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,b[..^1]));
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,[..b,0]));
        }
        var security14=LocalClientReportPackets.Read(585,Convert.FromHexString("0E000000220000000B000000"));
        Check.True(security14.Available);Check.Equal(14u,security14.Subtype!.Value);
        Check.Equal(34u,security14.Values[0]);Check.Equal(11u,security14.Values[1]);
        Check.True(!LocalClientReportPackets.Read(585,[255,255,0,0]).Available);
        var telemetry362=LocalClientReportPackets.Read(194,new byte[362]);
        Check.True(telemetry362.Available);Check.Equal(0,telemetry362.Count);
        var telemetry367=LocalClientReportPackets.Read(194,[..new byte[361],0x01,..Convert.FromHexString("01B50D4000")]);
        Check.True(telemetry367.Available);Check.Equal(1,telemetry367.Count);
        var telemetry382=LocalClientReportPackets.Read(194,[..new byte[361],0x04,..new byte[20]]);
        Check.True(telemetry382.Available);Check.Equal(4,telemetry382.Count);
        Check.Equal(6,LocalClientReportPackets.Read(194,[..new byte[361],0x06,..new byte[30]]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(194,new byte[361]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(194,new byte[363]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(194,[..new byte[361],0x01,1,2,3,4]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(194,[..new byte[361],0x01,1,2,3,4,5,6]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(194,[..new byte[361],65,..new byte[65*5]]));
        Check.Equal(0xFFu,LocalClientReportPackets.Read(862,[0xFF]).Values.Single());
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(862,[]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(862,[1,2]));
        Check.Equal(0x00010001u,LocalClientReportPackets.Read(1499,Convert.FromHexString("01000100")).Values.Single());
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1499,new byte[3]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1499,new byte[5]));
        var r1532_1=LocalClientReportPackets.Read(1532,Convert.FromHexString("0100680001"));
        Check.Equal(1,r1532_1.Count);Check.Equal(0x68u,r1532_1.Values[1]);Check.Equal(1u,r1532_1.Values[2]);
        var r1532_2=LocalClientReportPackets.Read(1532,Convert.FromHexString("0200090001007F0001"));
        Check.Equal(2,r1532_2.Count);Check.Equal(0x7Fu,r1532_2.Values[4]);
        var r1532_3=LocalClientReportPackets.Read(1532,Convert.FromHexString("03000800010048000100490001"));
        Check.Equal(3,r1532_3.Count);Check.Equal(0x49u,r1532_3.Values[7]);
        var r1532_4=LocalClientReportPackets.Read(1532,Convert.FromHexString("0400080002004800050049000400F50002"));
        Check.Equal(4,r1532_4.Count);Check.Equal(0xF5u,r1532_4.Values[10]);Check.Equal(2u,r1532_4.Values[11]);
        Check.Equal(64,LocalClientReportPackets.Read(1532,[64,..new byte[256]]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,[]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,[0]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,[0,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,[65,..new byte[260]]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,Convert.FromHexString("01006800")));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1532,Convert.FromHexString("010068000100")));
        Check.True(LocalClientReportPackets.Read(1927,new byte[17]).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1927,new byte[16]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1927,new byte[18]));
        Check.True(LocalClientReportPackets.Read(465,new byte[6]).Available);
        Check.True(LocalClientReportPackets.Read(465,new byte[10]).Available);
        foreach(int badLength in new[]{0,5,7,8,9,11})
            Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(465,new byte[badLength]));
        var metric=LocalClientReportPackets.Read(417,[0,12,0,0,0,.."hotkey.apply"u8]);
        Check.True(metric.Available);Check.Equal(12,metric.Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,1,2,3]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[1,11,0,0,0,.."hotkey.open"u8]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,10,0,0,0,.."hotkey.open"u8]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,12,0,0,0,.."hotkey.open"u8]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,4,0,0,0,(byte)'a',0,(byte)'b',(byte)'c']));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,2,0,0,0,0x1F,(byte)'a']));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,2,0,0,0,0x7F,(byte)'a']));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(417,[0,2,0,0,0,0x80,(byte)'a']));
        Check.Equal(1u,LocalClientReportPackets.Read(682,[1]).Values.Single());
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(682,[]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(682,[1,2]));
        var monologue=LocalClientReportPackets.Read(122,[2,0,0,7,0,0,0,3,0,0,0,0x41,0x42,0x43]);
        Check.True(monologue.Available);Check.Equal(3,monologue.Count);
        Check.True(LocalClientReportPackets.Read(122,[3,0,0,7,0,0,0,1,0,0,0,0x41]).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,new byte[10]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,[1,0,0,7,0,0,0,1,0,0,0,0x41]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,[4,0,0,7,0,0,0,1,0,0,0,0x41]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,[2,1,0,7,0,0,0,1,0,0,0,0x41]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,[2,0,0,7,0,0,0,2,0,0,0,0x41]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(122,[2,0,0,7,0,0,0,1,0,0,0,0x41,0x42]));
        Check.Equal(17u,LocalClientReportPackets.Read(1566,[17,0,0,0]).Values.Single());
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1566,new byte[3]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1566,new byte[5]));
        Check.Equal(37,LocalClientReportPackets.Read(744,new byte[744]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(744,new byte[743]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(744,new byte[745]));
        byte[] statistics1419=new PacketWriter().U32(11).U16(4).Raw(new byte[168]).Bytes();
        Check.Equal(4,LocalClientReportPackets.Read(1419,statistics1419).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1419,statistics1419[..^1]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1419,[..statistics1419,0]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1419,new PacketWriter().U32(11).U16(65).Raw(new byte[65*42]).Bytes()));
        Check.Equal(0x1D621A58u,LocalClientReportPackets.Read(1280,Convert.FromHexString("581A621D")).Values.Single());
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1280,new byte[3]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1280,new byte[5]));
        var wishItem=LocalClientReportPackets.Read(1281,Convert.FromHexString("010097E1F5050B040040B64014"));
        Check.Equal(1,wishItem.Count);Check.Equal(0x05F5E197u,wishItem.Values[0]);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1281,Convert.FromHexString("010097E1F5050B040040B640")));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(1281,Convert.FromHexString("020097E1F5050B040040B64014")));
        Check.True(LocalClientReportPackets.Read(250,Convert.FromHexString(
            "010000530000000100D210000002000000000003000000000004007E00000005000000000006000000000009003C2900000700000008000000")).Available);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(250,new byte[54]));
        Check.Equal(0,LocalClientReportPackets.Read(279,[0]).Count);
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(279,[]));
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(280,[]));
        Check.Bytes([0,0,0],LocalClientReportPackets.Unavailable());
        return Task.CompletedTask;
    }
    private static async Task UnknownSecurity()
    {
        await using var session=new GameSession(8,new FoundationExecutor());var sent=new List<byte[]>();
        var context=new RouteContext(session,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var routes=new RouteRegistry(ModuleRoutes());
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,585),out var handler));
        foreach(byte[] body in new byte[][]{[255,255,0,0],[255,255,0,0,1,2,3],[255,255,0,0,..new byte[4092]]})
        {
            var report=LocalClientReportPackets.Read(585,body);
            Check.True(!report.Available);Check.True(report.Values.IsEmpty);Check.True(report.Opaque.IsEmpty);
            Check.Equal("LocalClientReportUnavailable",(await handler.HandleAsync(Packet(585,body),context,default)).Outcome);
        }
        Check.Throws<ProtocolException>(()=>LocalClientReportPackets.Read(585,[255,255,0,0,..new byte[4093]]));
        Check.Equal(0,sent.Count);Check.True(session.Snapshot.Get<LocalAccountSnapshot>() is null);
    }
    private static async Task InformNotices()
    {
        await using var session=new GameSession(8,new FoundationExecutor());
        var sent=new List<byte[]>();var details=new List<string?>();
        var context=new RouteContext(session,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,d)=>{details.Add(d);return ValueTask.CompletedTask;});
        var routes=new RouteRegistry(LocalInformNoticeModule.Routes());
        foreach(ushort opcode in new ushort[]{495,469})
        {
            Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),out var handler));
            var result=await handler.HandleAsync(Packet(opcode,new byte[]{0x34,0x12,0,0}),context,default);
            Check.Equal("LocalInformNoticeObserved",result.Outcome);
            Check.Throws<ProtocolException>(()=>LocalInformNoticeModule.Read(new byte[3]));
        }
        Check.Equal(0,sent.Count);Check.True(details.Count>=2);
    }
    private static async Task Handshake()
    {
        await using var session=new GameSession(8,new FoundationExecutor());
        var sent=new List<byte[]>();
        var context=new RouteContext(session,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var routes=new RouteRegistry(LocalClient100HandshakeModule.Routes());
        foreach(var (opcode,expected) in new (ushort,byte[])[]{
            (1554,[1]),(637,[1,0])})
        {
            Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),out var handler));
            await handler.HandleAsync(Packet(opcode,[]),context,default);
            var reply=PacketCodec.Decode(sent[^1],TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)1,reply.Class);Check.Equal(opcode,reply.Opcode);Check.Bytes(expected,reply.Body);
        }
    }
    private static async Task AuraHandshake(bool seed)
    {
        var bootstrap=new Bootstrap();
        await using var session=new GameSession(8,bootstrap);
        await using var f=await LocalGmGameTests.New(seed?"handshake-aura":"handshake-aura-missing",session.Id);
        var before=LocalTownRules.Point(f.Account.Selected!);
        if(seed)await LocalAuraTeleportTests.Seed(f);
        bootstrap.Account=f.Account;
        bootstrap.Executor=new LocalTeleportExecutor(f.AssetsStore,new LocalAuraTeleportTests.Catalog(),
            new LocalTeleportTests.Towns(),new FoundationExecutor(),()=>2000000000000);
        await session.SubmitAsync(new ObserveFrameCommand("ReportSeed"));
        var sent=new List<byte[]>();
        var context=new RouteContext(session,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var routes=new RouteRegistry(LocalClient100HandshakeModule.Routes());
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalAuraTeleportPackets.Opcode),out var handler));
        await handler.HandleAsync(Packet(LocalAuraTeleportPackets.Opcode,LocalAuraTeleportTests.WorldMapBody()[..18]),context,default);
        if(seed)
        {
            Check.Equal(3,sent.Count);
            var ack=PacketCodec.Decode(sent[0],TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)1,ack.Class);Check.Equal(LocalAuraTeleportPackets.Opcode,ack.Opcode);
            Check.Bytes(LocalAuraTeleportPackets.Accepted(),ack.Body);
            Check.Equal((byte)0,PacketCodec.Decode(sent[1],TransportKind.Game,PacketDirection.ServerToClient).Class);
            Check.Equal((ushort)23,PacketCodec.Decode(sent[1],TransportKind.Game,PacketDirection.ServerToClient).Opcode);
            Check.Equal((ushort)24,PacketCodec.Decode(sent[2],TransportKind.Game,PacketDirection.ServerToClient).Opcode);
            Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
        }
        else
        {
            Check.Equal(1,sent.Count);
            var ack=PacketCodec.Decode(sent[0],TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)1,ack.Class);Check.Equal(LocalAuraTeleportPackets.Opcode,ack.Opcode);
            Check.Bytes(LocalAuraTeleportPackets.Rejected(),ack.Body);
            Check.Equal(before,LocalTownRules.Point(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
        }
    }
    private static async Task EarlyReports()
    {
        await using var session=new GameSession(8,new FoundationExecutor());
        var sent=new List<byte[]>();var details=new List<string?>();
        var context=new RouteContext(session,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,d)=>{details.Add(d);return ValueTask.CompletedTask;});
        var routes=new RouteRegistry(ModuleRoutes());
        foreach(var (op,hex) in Reports)
        {
            Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),out var handler));
            Check.Equal("LocalClientReportObserved",(await handler.HandleAsync(Packet(op,Convert.FromHexString(hex)),context,default)).Outcome);
        }
        foreach(var (op,body) in NativeReports)
        {
            Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),out var handler));
            Check.Equal("LocalClientReportObserved",(await handler.HandleAsync(Packet(op,body),context,default)).Outcome);
        }
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>() is null);Check.Equal(0,sent.Count);
        Check.True(!string.Join("",details).Contains("abcdef123456",StringComparison.Ordinal));
        Check.True(!string.Join("",details).Contains("hotkey.apply",StringComparison.Ordinal));
        // 1927 is C2S class 1 only; S2C or class 0 frames are never accepted as client login check reports.
        Check.True(!routes.TryGet(new(TransportKind.Game,PacketDirection.ServerToClient,0,1927),out _));
        Check.True(!routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,0,1927),out _));
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,1927),out var loginCheck));
        var wrongClass=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,0,1927,2,new byte[17]),
            TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<ProtocolException>(async()=>await loginCheck.HandleAsync(wrongClass,context,default));
        var wrongDirection=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1927,2,new byte[17]),
            TransportKind.Game,PacketDirection.ServerToClient);
        await Check.ThrowsAsync<ProtocolException>(async()=>await loginCheck.HandleAsync(wrongDirection,context,default));
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,1270),out var check));
        await Check.ThrowsAsync<ProtocolException>(async()=>await check.HandleAsync(Packet(1270,[]),context,default));
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(16,bootstrap);
        var account=new LocalAccountSnapshot("local",owner.Id,7,LocalEntryPhase.Authenticated,[],null);
        var store=new ReadStore(account);bootstrap.Account=account;bootstrap.Executor=new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates());
        await owner.SubmitAsync(new ObserveFrameCommand("ReportSeed"));
        using var entry=new LocalEntryModule(store,[],()=>0);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(entry.Routes().Concat(ModuleRoutes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        foreach(var (op,hex) in Reports)await LocalEntryTests.Send(socket,op,Convert.FromHexString(hex),10);
        foreach(var (op,body) in NativeReports)await LocalEntryTests.Send(socket,op,body,10);
        await LocalEntryTests.Send(socket,1270,[],11);
        await LocalEntryTests.Send(socket,1270,[],11);
        await LocalEntryTests.Send(socket,433,[6,1,2,3,4,5,6],12);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,433,12)).Body);
        await LocalEntryTests.Send(socket,943,new byte[15],13);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,943,13)).Body);
        await LocalEntryTests.Send(socket,1715,new byte[17],14);
        await LocalEntryTests.ReadExpected(socket,1,1715,14);
        await Check.Eventually(()=>sink.Traces.Any(t=>t.Outcome=="LocalPing"));
        Check.Equal(3,sink.Count("Sent"));Check.Equal(2,sink.Count("LocalClientFeatureUnavailable"));
        Check.Equal(0,sink.Count("UnsupportedOpcode"));Check.Equal(account,owner.Snapshot.Get<LocalAccountSnapshot>());
        Check.True(store.Reads>=12);await server.StopAsync();
    }
    private static async Task DurableOwner()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
        using(var save=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Authenticated,Selected=null},false,default))
        {save.Commit();f.Account=save.Proposed;}
        bootstrap.Account=f.Account;bootstrap.Executor=new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates());
        await owner.SubmitAsync(new ObserveFrameCommand("ReportSeed"));
        async Task<byte[]> Facts()=>(byte[])(await f.ReadMySqlScalarAsync("SELECT CONCAT_WS('|',revision,level,stats_json,gameplay_json,gold,coin) FROM local_entry_characters WHERE id="+f.Account.Characters.Single().Id))!;
        byte[] before=await Facts();var routes=new RouteRegistry(ModuleRoutes());var sent=new List<byte[]>();
        var context=new RouteContext(owner,(b,_)=>{sent.Add(b);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        foreach(ushort op in new ushort[]{1256,171,1270})
        {
            byte[] body=op==1270?[]:Convert.FromHexString(Reports.Single(x=>x.Opcode==op).Hex);
            Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),out var handler));
            await handler.HandleAsync(Packet(op,body),context,default);
        }
        Check.Bytes(before,await Facts());Check.Equal(f.Account,owner.Snapshot.Get<LocalAccountSnapshot>());Check.Equal(0,sent.Count);
        await f.Reconnect(Guid.NewGuid());
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,1270),out var check));
        await Check.ThrowsAsync<ProtocolException>(async()=>await check.HandleAsync(Packet(1270,[]),context,default));
        Check.True(routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,943),out var unavailable));
        await Check.ThrowsAsync<ProtocolException>(async()=>await unavailable.HandleAsync(Packet(943,new byte[15]),context,default));
        Check.Equal(0,sent.Count);
    }
    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> ModuleRoutes()
    {
        return LocalClientReportModule.Routes();
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,2,body),TransportKind.Game,PacketDirection.ClientToServer);
    private sealed record Seed(LocalAccountSnapshot Account):IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Account];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public LocalAccountSnapshot Account=null!;
        public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ReportSeed"}?ValueTask.FromResult(new CommandEffect("Seed",new Seed(Account))):Executor.ExecuteAsync(command,context,token);
    }
    private sealed class ReadStore(LocalAccountSnapshot current):ILocalEntryStore
    {
        public int Reads;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token){Reads++;return Task.FromResult(current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
}

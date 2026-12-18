using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalChannelTests
{
    private const string Prefix="[dungeon]\n`[pvp]`\n`Synthetic duel`\n[/dungeon]\n";
    private const string Town="19 `Synthetic town` 1 `[town]` 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 ``";
    private const string Free="501 `Synthetic free` 13 `[pvp]` 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 ``";
    // Distinct opaque fields catch off-by-one edits around the native min/max columns.
    private const string Ranked="252 `Synthetic ranked` 8 `[pvp]` 1 2 3 4 5 50 90 8 9 10 11 ``";
    private const string RankedPublished="252 `Synthetic ranked` 8 `[pvp]` 1 2 3 4 5 50 100 8 9 10 11 ``";
    private static string Script=>Prefix+"[server] 1\n"+Town+"\n251 `Synthetic unused` 40 `[crack]` 0\n"+Free+"\n"+Ranked+"\n[/server]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Local channel catalog preserves confirmed ids and types and refuses invalid source rows",Catalog);
        yield return("Local channel directory has independent fixed byte fields and distinct actual ports",DirectoryBytes);
        yield return("Local channel endpoints reject duplicate configured ports",EndpointConfiguration);
        yield return("Local legacy501 configuration preserves endpoint and rejects ambiguous aliases",LegacyConfiguration);
        yield return("Real TCP legacy501 configuration starts published251 listener only",LegacyEndpoint);
        yield return("Real TCP local channel endpoints retain their identities and disposal releases every listener",Endpoints);
        yield return("Real TCP every special channel retains its identity and releases its listener",SpecialEndpoints);
    }

    private static async Task SpecialEndpoints()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var options=new ServerOptions{ChannelPort=0,GamePort=0};options.ConfigureLocalGameChannels(true);
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        await using var server=new TcpServer(options,new RouteRegistry([]),sink,NullLogger.Instance,lifecycle:lifecycle,nativeChannelInformation:true);
        await server.StartAsync(timeout.Token);
        var ports=new List<int>();
        foreach(var definition in LocalSpecialChannelRules.Channels)
        {
            int port=server.GameChannelPort(definition.Id);ports.Add(port);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,port,timeout.Token);
            await IdentityReply(socket,definition.Id,1,0,timeout.Token);
        }
        Check.Equal(14,ports.Distinct().Count());
        await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        foreach(int port in ports)
        {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static Task Catalog()
    {
        var catalog=LocalChannelCatalog.Parse(Script);
        Check.True(catalog.Entries.Select(c=>(c.Id,c.Type)).SequenceEqual(new (ushort,byte)[]{(19,22),(251,13),(252,8)}));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string published=Encoding.GetEncoding(54936).GetString(catalog.ChannelScript);
        Check.Equal(Prefix+"[server]\n0\n"+Town.Replace("19 `Synthetic town` 1","19 `普通频道` 22",StringComparison.Ordinal)+"\n"+Free.Replace("501 `Synthetic free`","251 `自由决斗场`",StringComparison.Ordinal)+"\n"+RankedPublished.Replace("`Synthetic ranked`","`排位决斗场`",StringComparison.Ordinal)+"\n[/server]\n",published);
        // Independently read the native level columns; the old 50..90 row must
        // reject level100 while the published row admits both supported edges.
        var fields=published.Split('\n').Single(line=>line.StartsWith("252 ",StringComparison.Ordinal))
            .Split("`[pvp]`",StringSplitOptions.None)[1].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        int minimum=int.Parse(fields[5]),maximum=int.Parse(fields[6]);
        int legacyMaximum=int.Parse(Ranked.Split("`[pvp]`",StringSplitOptions.None)[1]
            .Split(' ',StringSplitOptions.RemoveEmptyEntries)[6]);
        Check.True(100>legacyMaximum && 50>=minimum && 50<=maximum && 100>=minimum && 100<=maximum);
        Check.True(49<minimum && 101>maximum);
        Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Parse(published).ChannelScript);
        var mutable=catalog.ChannelScript;mutable[0]=0;Check.Equal((byte)'[',catalog.ChannelScript[0]);
        foreach(string invalid in new[]{Script.Replace(Free+"\n","",StringComparison.Ordinal),
            Script.Replace(Free,Free+"\n"+Free,StringComparison.Ordinal),
            Script.Replace("13 `[pvp]`","8 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("8 `[pvp]`","15 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("1 `[town]`","8 `[town]`",StringComparison.Ordinal),
            Script.Replace(Free,"501 malformed",StringComparison.Ordinal),
            Script.Replace(Ranked,"252 `ranked` 8 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("50 90","50 bad",StringComparison.Ordinal),
            Script.Replace("[/server]","",StringComparison.Ordinal),Script+"[server] 2\n[/server]\n"})
            Check.Throws<InvalidDataException>(()=>LocalChannelCatalog.Parse(invalid));
        string path=Path.Combine(Program.Work,"synthetic-channel-"+Guid.NewGuid().ToString("N")+".etc");
        File.WriteAllText(path,Script,new UTF8Encoding(false));Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Read(path).ChannelScript);
        File.WriteAllBytes(path,[0xFF]);Check.Throws<DecoderFallbackException>(()=>LocalChannelCatalog.Read(path));
        Check.Throws<InvalidDataException>(()=>LocalChannelCatalog.Parse(new string('x',65537)));
        return Task.CompletedTask;
    }

    private static Task DirectoryBytes()
    {
        // Independent synthetic plaintext: channel group 0, three rows, Fixed20 name,
        // capacity/load U32, Fixed16 loopback, actual-port U32. No production builder for the expected bytes.
        byte[] expected=Convert.FromHexString("020000000000000003000000"+
            "2363682e31390000000000000000000000000000f4010000000000003132372e302e302e310000000000000023270000"+
            "2363682e32353100000000000000000000000000f4010000000000003132372e302e302e310000000000000005290000"+
            "2363682e32353200000000000000000000000000f4010000000000003132372e302e302e31000000000000000c280000"+
            "0100000000000000"); // Local guild certification realm 1, no channel endpoints.
        var catalog=LocalChannelCatalog.Parse(Script);
        Check.Bytes(expected,catalog.Directory(id=>id switch {19=>10019,251=>10501,252=>10252,_=>throw new InvalidOperationException()}));
        Check.Throws<ProtocolException>(()=>catalog.Directory(_=>0));
        Check.Throws<ProtocolException>(()=>catalog.Directory(_=>65536));
        Check.Throws<ProtocolException>(()=>ChannelDirectoryPackets.Directory([new(19,10019),new(19,10501)]));
        return Task.CompletedTask;
    }

    private static Task EndpointConfiguration()
    {
        new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0}}.Validate();
        foreach(var invalid in new[]{
            new ServerOptions{ChannelPort=7001,GamePort=10019,AdditionalGameChannels=new(){[251]=10019}},
            new ServerOptions{ChannelPort=7001,GamePort=10019,AdditionalGameChannels=new(){[251]=7001}},
            new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=10501,[252]=10501}},
            new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[19]=0}}})
            Check.Throws<InvalidOperationException>(invalid.Validate);
        return Task.CompletedTask;
    }

    private static Task LegacyConfiguration()
    {
        foreach(int port in new[]{10501,12501,0})
        {
            var options=new ServerOptions{AdditionalGameChannels=new(){[501]=port,[63]=12063}};
            options.Validate(); // The same initial validation as the real startup path.
            options.ConfigureLocalGameChannels();
            Check.True(!options.AdditionalGameChannels.ContainsKey(501));
            Check.Equal(port,options.AdditionalGameChannels[251]);
            Check.Equal(12063,options.AdditionalGameChannels[63]);
            Check.Equal(3,options.AdditionalGameChannels.Count);
            options.ConfigureLocalGameChannels();
            Check.Equal(port,options.AdditionalGameChannels[251]);
            Check.Equal(3,options.AdditionalGameChannels.Count);
        }
        var current=new ServerOptions{AdditionalGameChannels=new(){[251]=12501}};
        current.ConfigureLocalGameChannels();Check.Equal(12501,current.AdditionalGameChannels[251]);
        foreach(int port in new[]{10501,12501})
        {
            var ambiguous=new ServerOptions{AdditionalGameChannels=new(){[501]=10501,[251]=port}};
            Check.Throws<InvalidOperationException>(ambiguous.ConfigureLocalGameChannels);
            Check.Equal(2,ambiguous.AdditionalGameChannels.Count);
            Check.Equal(10501,ambiguous.AdditionalGameChannels[501]);
            Check.Equal(port,ambiguous.AdditionalGameChannels[251]);
        }
        Check.Throws<InvalidOperationException>(()=>new ServerOptions{AdditionalGameChannels=new(){[501]=10019}}.ConfigureLocalGameChannels());
        return Task.CompletedTask;
    }

    private static async Task LegacyEndpoint()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[501]=0}};
        options.Validate();options.ConfigureLocalGameChannels();
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        await using var server=new TcpServer(options,new RouteRegistry([]),sink,NullLogger.Instance,
            lifecycle:lifecycle,nativeChannelInformation:true);
        await server.StartAsync(timeout.Token);
        int[] ports=[server.ChannelPort,server.GamePort,server.GameChannelPort(251),server.GameChannelPort(252),server.GameChannelPort(63)];
        Check.Equal(5,ports.Distinct().Count());
        Check.Throws<InvalidOperationException>(()=>server.GameChannelPort(501));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await client.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(251),timeout.Token);
        await IdentityReply(client,251,1,0,timeout.Token);
        await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        Check.Equal(0,server.ActiveConnections);
        foreach(int port in ports)
        {
            using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            released.Bind(new IPEndPoint(IPAddress.Loopback,port));
        }
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private sealed class IdentityLifecycle:IConnectionLifecycle,IFrameHandler
    {
        public ConcurrentDictionary<int,Guid> Opened { get; }=new();
        public ConcurrentDictionary<Guid,bool> Closed { get; }=new();
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return ValueTask.CompletedTask;
            Check.True(Opened.TryAdd(context.ChannelId,context.Session.Id));
            return Reply(context,1,0,token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {
            if(transport==TransportKind.Game)Closed.TryAdd(session.Id,!session.Snapshot.Active && session.Completion.IsCompleted);
            return ValueTask.CompletedTask;
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Check.Equal(Opened[context.ChannelId],context.Session.Id);
            await Reply(context,packet.Opcode,packet.Sequence,token);return new("SyntheticChannelIdentity");
        }
        private static ValueTask Reply(RouteContext context,ushort opcode,ushort sequence,CancellationToken token)
        {
            var body=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(body,context.ChannelId);
            return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
        }
    }

    private static async Task Endpoints()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        var routes=new RouteRegistry([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,37),lifecycle)]);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0}},
            routes,sink,NullLogger.Instance,lifecycle:lifecycle);
        var clients=new List<Socket>();
        try
        {
            await server.StartAsync(timeout.Token);
            int[] ids=[19,251,252];int[] ports=ids.Select(server.GameChannelPort).ToArray();
            Check.Equal(server.GamePort,ports[0]);Check.Equal(4,ports.Append(server.ChannelPort).Distinct().Count());Check.True(ports.All(p=>p>0));
            Check.Throws<InvalidOperationException>(()=>server.GameChannelPort(999));
            byte[] directory=LocalChannelCatalog.Parse(Script).Directory(id=>server.GameChannelPort(id));
            for(int index=0;index<ids.Length;index++)
            {
                Check.Equal((uint)ports[index],BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(12+index*48+44,4)));
                var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};clients.Add(client);
                await client.ConnectAsync(IPAddress.Loopback,ports[index],timeout.Token);
                await IdentityReply(client,ids[index],1,0,timeout.Token);
                byte[] request=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,37,7,[]);
                int sent=0;
                while(sent<request.Length)
                {
                    int count=await client.SendAsync(request.AsMemory(sent),SocketFlags.None,timeout.Token);
                    Check.True(count>0);sent+=count;
                }
                await IdentityReply(client,ids[index],37,7,timeout.Token);
            }
            Check.Equal(3,lifecycle.Opened.Count);Check.Equal(3,lifecycle.Opened.Values.Distinct().Count());
            await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
            Check.Equal(0,server.ActiveConnections);Check.Equal(3L,server.ClosedConnections);
            Check.Equal(3,lifecycle.Closed.Count);Check.True(lifecycle.Closed.Values.All(value=>value));
            foreach(int port in ports.Append(server.ChannelPort))
            {
                using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                released.Bind(new IPEndPoint(IPAddress.Loopback,port));Check.True(true);
            }
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
        finally {timeout.Cancel();foreach(var client in clients)client.Dispose();}
    }

    private static async Task IdentityReply(Socket client,int channelId,ushort opcode,ushort sequence,CancellationToken token)
    {
        byte[] raw=new byte[WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient)+4];int received=0;
        while(received<raw.Length)
        {
            int count=await client.ReceiveAsync(raw.AsMemory(received),SocketFlags.None,token);
            Check.True(count>0,"Channel endpoint closed before its identity reply");received+=count;
        }
        var reply=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((byte)1,reply.Class);Check.Equal(opcode,reply.Opcode);Check.Equal(sequence,reply.Sequence);
        Check.Equal(channelId,BinaryPrimitives.ReadInt32LittleEndian(reply.Body));
    }
}

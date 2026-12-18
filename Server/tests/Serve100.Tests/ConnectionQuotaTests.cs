using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ConnectionQuotaTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("TCP quota 1 admits channel client while game listener is idle",()=>IdleListener(TransportKind.Channel));
        yield return("TCP quota 1 admits game client while channel listener is idle",()=>IdleListener(TransportKind.Game));
        yield return("TCP shared quota bounds cross-port competition and hands off after exit",Competition);
        yield return("TCP stop closes both listeners' pending sockets and restores all quota",StopPending);
        yield return("TCP session factory failure closes accepted socket and returns admission quota",FactoryFailure);
        yield return("TCP peer reset retains closure evidence and returns admission quota", PeerReset);
        yield return("TCP disconnected quota waiter exits on admission without leaking its permit",DisconnectedWaiter);
    }
    private static TcpServer Server(MemorySink sink,Func<GameSession>? factory=null,int maximum=1)=>new(
        new(){ChannelPort=0,GamePort=0,MaximumConnections=maximum,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
        RouteRegistry.Foundation(),sink,NullLogger.Instance,factory);
    private static async Task<Socket> Client(int port)
    {var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await client.ConnectAsync(IPAddress.Loopback,port);return client;}
    private static byte[] Frame(TransportKind kind)=>kind==TransportKind.Channel
        ?PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]):ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");
    private static int Port(TcpServer server,TransportKind kind)=>kind==TransportKind.Channel?server.ChannelPort:server.GamePort;
    private static Task Send(Socket socket,TransportKind kind)=>CounterTests.Write(socket,Frame(kind));
    private static async Task Closed(Socket socket)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try {Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
        catch(SocketException ex) when(ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown)
        {Check.True(true);}
    }
    private static void Bind(int port)
    {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));Check.True(true);}
    private static void Returned(TcpServer server,int maximum=1)
    {Check.Equal(0,server.ActiveConnections);Check.Equal(0,server.WaitingForConnectionSlot);Check.Equal(maximum,server.AvailableConnectionSlots);}

    private static async Task PeerReset()
    {
        var sink = new MemorySink();
        await using var server = new TcpServer(
            new() { ChannelPort = 0, GamePort = 0, MaximumConnections = 1 },
            RouteRegistry.Foundation(), new FilteringDiagnosticSink(sink, errorsOnly: true), NullLogger.Instance);
        await server.StartAsync();
        using var client = await Client(server.ChannelPort);
        await Check.Eventually(() => server.ActiveConnections == 1);
        client.LingerState = new LingerOption(true, 0);
        client.Dispose();
        await Check.Eventually(() => server.ClosedConnections == 1L);
        Returned(server);

        // Receive and Peek race: either can observe reset/EOF first and cancel the
        // other. The final Disconnected event is mandatory; a reset detail is not.
        var closed = sink.Traces.Where(t => t.Outcome is "PeerDisconnected" or "Disconnected").ToArray();
        Check.True(closed.Length > 0, string.Join("; ", sink.Traces.Select(t => t.Outcome + ":" + t.Detail)));
        Check.True(closed.All(t => t.Exception is null));
        Check.True(closed.Where(t => t.Outcome == "PeerDisconnected")
            .All(t => t.Detail is null or "ConnectionReset"));
        Check.Equal(0, sink.Count("SocketError"));
        Check.Equal(0, sink.Count("ConnectionFailure"));
    }

    private static async Task IdleListener(TransportKind kind)
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();
        // No actual clients: neither of the two idle AcceptAsync calls may reserve the sole permit.
        Check.Equal(1,server.AvailableConnectionSlots);Check.Equal(0,server.WaitingForConnectionSlot);
        using var client=await Client(Port(server,kind));await Send(client,kind);
        await Check.Eventually(()=>sink.Count("PENDING")==1);
        Check.Equal(1,server.ActiveConnections);Check.Equal(0,server.AvailableConnectionSlots);
        Check.Equal(kind.ToString(),sink.Traces.Single(t=>t.Outcome=="Received").Transport);
        await server.StopAsync();await Closed(client);Returned(server);Check.Equal(1L,server.ClosedConnections);
    }

    private static async Task Competition()
    {
        for(int pass=0;pass<2;pass++)
        {
            TransportKind first=pass==0?TransportKind.Channel:TransportKind.Game,other=pass==0?TransportKind.Game:TransportKind.Channel;
            var sessions=new ConcurrentQueue<GameSession>();var sink=new MemorySink();
            await using var server=Server(sink,()=>{var session=new GameSession(1,new FoundationExecutor());sessions.Enqueue(session);return session;});
            await server.StartAsync();using var a=await Client(Port(server,first));await Send(a,first);
            await Check.Eventually(()=>sink.Count("PENDING")==1);
            using var b=await Client(Port(server,other));await Send(b,other);
            await Check.Eventually(()=>server.WaitingForConnectionSlot==1);
            Check.Equal(1,server.ActiveConnections);Check.Equal(0,server.AvailableConnectionSlots);Check.Equal(1,sessions.Count);
            Check.Equal(1,sink.Count("Received")); // The pending socket has no session or receive task yet.
            a.Dispose();await Check.Eventually(()=>sink.Count("PENDING")==2 && server.ClosedConnections==1);
            Check.Equal(1,server.ActiveConnections);Check.Equal(0,server.WaitingForConnectionSlot);Check.Equal(2,sessions.Count);
            Check.True(!sessions.First().Snapshot.Active);Check.True(sessions.Last().Snapshot.Active);
            Check.Equal(1L,server.ClosedConnections);
            using var replacement=await Client(Port(server,first));await Send(replacement,first);
            await Check.Eventually(()=>server.WaitingForConnectionSlot==1);b.Dispose();
            await Check.Eventually(()=>sink.Count("PENDING")==3 && server.ClosedConnections==2);
            Check.Equal(3,sessions.Count);Check.Equal(1,server.ActiveConnections);Check.Equal(2L,server.ClosedConnections);
            await server.StopAsync();await Closed(replacement);Returned(server);Check.Equal(3L,server.ClosedConnections);
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
    }

    private static async Task StopPending()
    {
        var sink=new MemorySink();int factories=0;await using var server=Server(sink,()=>
        {Interlocked.Increment(ref factories);return new GameSession(1,new FoundationExecutor());});
        await server.StartAsync();int channelPort=server.ChannelPort,gamePort=server.GamePort;
        using var active=await Client(gamePort);await Send(active,TransportKind.Game);
        await Check.Eventually(()=>sink.Count("PENDING")==1);
        using var channelWaiting=await Client(channelPort);using var gameWaiting=await Client(gamePort);
        await Check.Eventually(()=>server.WaitingForConnectionSlot==2);
        Check.Equal(1,server.ActiveConnections);Check.Equal(1,factories);Check.Equal(0,server.AvailableConnectionSlots);
        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await Task.WhenAll(Closed(active),Closed(channelWaiting),Closed(gameWaiting));Returned(server);
        Check.Equal(1,factories);Check.Equal(1L,server.ClosedConnections);Check.Equal(0,sink.Count("ConnectionFailure"));
        Bind(channelPort);Bind(gamePort);
    }

    private static async Task FactoryFailure()
    {
        var sink=new MemorySink();int calls=0;await using var server=Server(sink,()=>
        {
            int current=Interlocked.Increment(ref calls);
            if(current==1)throw new InvalidOperationException("Injected admission factory failure");
            if(current==2)return null!; // Runtime factory validation cannot rely on nullable annotations.
            return new GameSession(1,new FoundationExecutor());
        });
        await server.StartAsync();
        foreach(int port in new[]{server.ChannelPort,server.GamePort})
        {
            using var rejected=await Client(port);await Closed(rejected);
            await Check.Eventually(()=>server.AvailableConnectionSlots==1);
            Returned(server);Check.Equal(0L,server.ClosedConnections);
        }
        Check.Equal(2,sink.Count("ConnectionAdmissionFailure"));
        using var accepted=await Client(server.GamePort);await Send(accepted,TransportKind.Game);
        await Check.Eventually(()=>sink.Count("PENDING")==1);Check.Equal(3,calls);Check.Equal(1,server.ActiveConnections);
        await server.StopAsync();Returned(server);Check.Equal(1L,server.ClosedConnections);Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task DisconnectedWaiter()
    {
        var sink=new MemorySink();int factories=0;await using var server=Server(sink,()=>
        {Interlocked.Increment(ref factories);return new GameSession(1,new FoundationExecutor());});
        await server.StartAsync();using var active=await Client(server.ChannelPort);await Send(active,TransportKind.Channel);
        await Check.Eventually(()=>sink.Count("PENDING")==1);
        using var waiting=await Client(server.GamePort);await Check.Eventually(()=>server.WaitingForConnectionSlot==1);
        waiting.Shutdown(SocketShutdown.Both);waiting.Dispose();active.Dispose();
        await Check.Eventually(()=>server.ClosedConnections==2);Returned(server);Check.Equal(2,factories);
        using var replacement=await Client(server.GamePort);await Send(replacement,TransportKind.Game);
        await Check.Eventually(()=>sink.Count("PENDING")==2);Check.Equal(3,factories);
        await server.StopAsync();Returned(server);Check.Equal(3L,server.ClosedConnections);Check.Equal(0,sink.Count("ConnectionFailure"));
    }
}

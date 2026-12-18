using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalProjectionGateTests
{
    private const ushort Opcode=65010;
    private static readonly TimeSpan Deadline=TimeSpan.FromSeconds(5);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Real TCP independent projection owners reply while another owner remains blocked",IndependentOwners);
        yield return("Same owner projection stays serialized across distinct route contexts and with copies",ContextCopies);
        yield return("Projection gate waiter cancellation and TCP stop drain every owned operation",CancellationAndStop);
        yield return("Projection gate serialization is idempotent and C823 or op251 routes never double-wrap or deadlock",IdempotentSerializeAndModuleRoutes);
    }

    private sealed class ProbeHandler:IFrameHandler
    {
        internal TaskCompletionSource<Guid> Holding {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Guid> Following {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Exited {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body[0]==1)
            {
                Holding.TrySetResult(context.Session.Id);
                try{await Release.Task.WaitAsync(token);}
                finally{Exited.TrySetResult();}
            }
            else Following.TrySetResult(context.Session.Id);
            await context.Session.SubmitAsync(new ObserveFrameCommand("projection-probe"),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,Opcode,packet.Sequence,[packet.Body[0]]),token);
            return new("ProjectionProbe");
        }
    }

    private static IFrameHandler Wrapped(ProbeHandler handler)=>LocalRevivalModule.Routes(
        [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),handler)])
        .Single(route=>route.Key.Opcode==Opcode).Value;

    private static TcpServer Server(ProbeHandler handler,MemorySink sink,Func<GameSession>? factory=null)=>new(
        new(){ChannelPort=0,GamePort=0,MaximumConnections=4,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
        new RouteRegistry([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),Wrapped(handler))]),
        sink,NullLogger.Instance,factory);

    private static async Task<Socket> Connect(int port,CancellationToken token)
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(IPAddress.Loopback,port,token);return socket;}
        catch{socket.Dispose();throw;}
    }

    private static WirePacket Packet(byte action,ushort sequence)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,Opcode,sequence,[action]),TransportKind.Game,PacketDirection.ClientToServer);

    private static RouteContext Context(GameSession session)=>new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);

    private static async Task IndependentOwners()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));var token=deadline.Token;
        var handler=new ProbeHandler();var sink=new MemorySink();
        await using var server=Server(handler,sink);
        try
        {
            await server.StartAsync(token);
            using var first=await Connect(server.GamePort,token);using var second=await Connect(server.GamePort,token);
            await LocalEntryTests.Send(first,Opcode,[1],11);
            Guid firstOwner=await handler.Holding.Task.WaitAsync(Deadline,token);
            await LocalEntryTests.Send(second,Opcode,[2],22);
            // A held signal is the barrier, not a throughput/timing benchmark.
            // The old process-wide semaphore cannot enter the second handler.
            Guid secondOwner=await handler.Following.Task.WaitAsync(Deadline,token);
            Check.True(firstOwner!=secondOwner);
            Check.True(!handler.Release.Task.IsCompleted,"The first owner must still be holding its projection scope");
            Check.Bytes([2],(await LocalEntryTests.ReadExpected(second,1,Opcode,22)).Body);
            handler.Release.TrySetResult();
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(first,1,Opcode,11)).Body);
            await server.StopAsync();
            Check.Equal(0,server.ActiveConnections);Check.Equal(0,sink.Count("ConnectionFailure"));
        }
        finally{handler.Release.TrySetResult();}
    }

    private static async Task ContextCopies()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var token=deadline.Token;
        await using var session=new GameSession(2,new FoundationExecutor());
        var handler=new ProbeHandler();var wrapped=Wrapped(handler);var context=Context(session);
        Task<RouteResult> first=wrapped.HandleAsync(Packet(1,1),context,token).AsTask();
        try
        {
            await handler.Holding.Task.WaitAsync(Deadline,token);
            // Lifecycle and foreground code may hold separate context records.
            // The Session, rather than the context record, identifies the lock.
            var separate=Context(session);
            Task<RouteResult> second=wrapped.HandleAsync(Packet(2,2),separate,token).AsTask();
            Task<RouteResult> third=wrapped.HandleAsync(Packet(3,3),context with {ChannelId=63},token).AsTask();
            Check.True(!second.IsCompleted&&!third.IsCompleted&&!handler.Following.Task.IsCompleted);
            handler.Release.TrySetResult();
            await Task.WhenAll(first,second,third).WaitAsync(Deadline,token);
            Check.Equal(3L,session.Snapshot.ProcessedCommands);
        }
        finally{handler.Release.TrySetResult();await first;}
    }

    private static async Task CancellationAndStop()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));var token=deadline.Token;
        await using(var session=new GameSession(2,new FoundationExecutor()))
        {
            var handler=new ProbeHandler();var wrapped=Wrapped(handler);var context=Context(session);
            Task<RouteResult> first=wrapped.HandleAsync(Packet(1,1),context,token).AsTask();
            try
            {
                await handler.Holding.Task.WaitAsync(Deadline,token);
                using var waiter=new CancellationTokenSource();
                Task<RouteResult> canceled=wrapped.HandleAsync(Packet(2,2),context with {},waiter.Token).AsTask();
                Check.True(!canceled.IsCompleted);waiter.Cancel();
                await Check.ThrowsAsync<OperationCanceledException>(async()=>await canceled.WaitAsync(Deadline,token));
                Check.True(!handler.Following.Task.IsCompleted,"A canceled gate waiter must not enter its handler");
                handler.Release.TrySetResult();await first.WaitAsync(Deadline,token);
                await wrapped.HandleAsync(Packet(3,3),Context(session),token);
                Check.Equal(2L,session.Snapshot.ProcessedCommands);
            }
            finally{handler.Release.TrySetResult();await first;}
        }

        var blocked=new ProbeHandler();var sink=new MemorySink();var sessions=new ConcurrentBag<GameSession>();
        await using var server=Server(blocked,sink,()=>
        {var session=new GameSession(1,new FoundationExecutor());sessions.Add(session);return session;});
        try
        {
            await server.StartAsync(token);using var socket=await Connect(server.GamePort,token);
            await LocalEntryTests.Send(socket,Opcode,[1],10);await blocked.Holding.Task.WaitAsync(Deadline,token);
            await server.StopAsync().WaitAsync(Deadline,token);
            await blocked.Exited.Task.WaitAsync(Deadline,token);
            Check.Equal(0,server.ActiveConnections);
            foreach(var session in sessions)
            {Check.True(session.Completion.IsCompleted);Check.True(!session.Snapshot.Active);Check.Equal(0L,session.Snapshot.ProcessedCommands);}
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
        finally{blocked.Release.TrySetResult();}
    }

    private static async Task IdempotentSerializeAndModuleRoutes()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));var token=deadline.Token;
        // Double-wrapping through LocalRevivalModule.Routes must be idempotent and never self-deadlock.
        var handler=new ProbeHandler();
        var once=Wrapped(handler);
        var twice=LocalRevivalModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Opcode),once)])
            .Single(route=>route.Key.Opcode==Opcode).Value;
        Check.True(ReferenceEquals(once,twice),"LocalSessionProjectionGate.Serialize must be idempotent.");
        await using(var session=new GameSession(2,new FoundationExecutor()))
        {
            var result=await twice.HandleAsync(Packet(2,7),Context(session),token).AsTask().WaitAsync(Deadline,token);
            Check.Equal("ProjectionProbe",result.Outcome);
            Check.Equal(1L,session.Snapshot.ProcessedCommands);
        }

        // C823 (LocalMedalGemModule) and op=251 (LocalRaidEffectCoinModule) are both wrapped by LocalRevivalModule.Routes
        // in GameplayRoutes. Neither module may pre-wrap with LocalSessionProjectionGate or deadlock on dispatch.
        var gateType=typeof(LocalRevivalModule).Assembly.GetType("Serve100.Host.LocalSessionProjectionGate",throwOnError:true)!;
        var serializedType=gateType.GetNestedType("SerializedHandler",System.Reflection.BindingFlags.NonPublic)!;
        var medalRoute=LocalMedalGemModule.Routes().Single();
        Check.True(medalRoute.Value.GetType()!=serializedType,"LocalMedalGemModule must not pre-wrap its handler.");
        var wrappedMedal=LocalRevivalModule.Routes([medalRoute]).Single(route=>route.Key.Opcode==LocalMedalPackets.EquipGemOpcode).Value;
        Check.True(wrappedMedal.GetType()==serializedType);

        var coinModule=typeof(LocalRevivalModule).Assembly.GetType("Serve100.Host.LocalRaidEffectCoinModule",throwOnError:true)!;
        var coinRoutes=(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>>)coinModule
            .GetMethod("Routes",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static)!.Invoke(null,null)!;
        var coinRoute=coinRoutes.Single();
        Check.True(coinRoute.Value.GetType()!=serializedType,"LocalRaidEffectCoinModule must not pre-wrap its handler.");
        var wrappedCoin=LocalRevivalModule.Routes([coinRoute]).Single(route=>route.Key.Opcode==251).Value;
        Check.True(wrappedCoin.GetType()==serializedType);

        var sent=new List<WirePacket>();
        await using(var session=new GameSession(2,new FoundationExecutor()))
        {
            var ctx=new RouteContext(session,(frame,_)=>{sent.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            var badMedal=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalMedalPackets.EquipGemOpcode,1,[0x01]),
                TransportKind.Game,PacketDirection.ClientToServer);
            var medalResult=await wrappedMedal.HandleAsync(badMedal,ctx,token).AsTask().WaitAsync(Deadline,token);
            Check.Equal("LocalMedalGemRejected",medalResult.Outcome);
            Check.Equal(1,sent.Count);
            Check.Equal(LocalMedalPackets.EquipGemOpcode,sent[0].Opcode);
        }
    }
}

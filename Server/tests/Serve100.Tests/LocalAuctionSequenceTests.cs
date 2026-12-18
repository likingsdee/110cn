using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAuctionSequenceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native request positions follow every header through long gaps full ushort wraps and recent replay",Positions);
        yield return("Native request positions reach actual TCP handlers across unsupported frames and sequence wrap",Tcp);
    }
    private static Task Positions()
    {
        var sequence=new NativeRequestSequence();Check.Equal(100L,sequence.Observe(100));
        long current=100;
        for(int i=1;i<=65536;i++)
        {current=sequence.Observe(unchecked((ushort)(100+i)));if(i==40000)Check.Equal(40100L,current);}
        Check.Equal(65636L,current);
        Check.Equal(65535L+100,sequence.Observe(99));
        Check.True(!sequence.IsNew);
        Check.Equal(65536L+101,sequence.Observe(101));
        Check.True(sequence.IsNew);
        var old=new NativeRequestSequence();old.Observe(100);
        for(int i=101;i<=40100;i++)old.Observe((ushort)i);
        Check.Equal(-1L,old.Observe(100));Check.True(!old.IsNew);
        Check.Equal(40101L,old.Observe(40101));Check.True(old.IsNew);
        Check.Equal(40100L,old.Observe(40100));Check.True(!old.IsNew);
        return Task.CompletedTask;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                new PacketWriter().I64(context.NativeRequestPosition??throw new InvalidOperationException("Missing connection position"))
                    .U8(context.NativeRequestIsNew==true?(byte)1:(byte)0).Bytes()),token);
            return new("NativeSequenceObserved");
        }
    }
    private static async Task Tcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var route=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1544),new Handler());
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry([route]),new MemorySink(),NullLogger.Instance);
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await Request(65534,65534,true);
        await LocalEntryTests.Send(socket,65000,[],65535);
        await Request(0,65536,true);
        await Request(65534,65534,false);
        await Request(4,-1,false);
        await Request(1,65537,true);
        await server.StopAsync();
        async Task Request(ushort sequence,long expected,bool isNew)
        {
            await LocalEntryTests.Send(socket,1544,[],sequence);
            var response=await LocalEntryTests.ReadExpected(socket,1,1544,sequence);
            Check.Equal(expected,BinaryPrimitives.ReadInt64LittleEndian(response.Body));
            Check.Equal(isNew?(byte)1:(byte)0,response.Body[8]);
        }
    }
}

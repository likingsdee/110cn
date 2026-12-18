using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPartyTcpRelayTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Party native TCP relay forwards split and coalesced 100 frames only between current peers",Forwarding);
        yield return ("Party native TCP relay responds to 110CN type-5 keepalive pings with type-4 pongs without disconnecting",KeepalivePingPong);
        yield return ("Party native TCP relay drops unroutable zero-dest or self-dest type-1 frames without disconnecting",DropsUnroutableForwardWithoutDisconnect);
        yield return ("Party native TCP relay rejects duplicate, unbound and malformed registrations",Registration);
        yield return ("Party native TCP relay allows same-owner reconnect takeover after idle without permitting active hijack",ReconnectTakeoverAfterIdle);
        yield return ("Party native TCP relay supports primary/secondary source takeover and non-blocking async write fanout",PrimarySecondarySourceAndAsyncFanout);
        yield return ("Party native TCP relay accepts only complete bounded native 13-byte headers",HeaderBoundaries);
    }

    // Independent synthetic 100 wire vectors. The two keys are deliberately asymmetric.
    private const uint A=0x12345678, B=0xDEADBEEF;
    private static readonly byte[] RegisterA=Convert.FromHexString("00000D00785634127856341200");
    private static readonly byte[] RegisterB=Convert.FromHexString("00000D00EFBEADDEEFBEADDE00");
    private static readonly byte[] PingA=Convert.FromHexString("0500110078563412785634120044332211");
    private static readonly byte[] PongA=Convert.FromHexString("0400110078563412785634120044332211");
    private static readonly byte[] PingB=Convert.FromHexString("05001100EFBEADDEEFBEADDE0088776655");
    private static readonly byte[] Raw=Convert.FromHexString("0100110078563412EFBEADDE00A1B2C3D4");
    private static readonly byte[] Packed=Convert.FromHexString("0100100078563412EFBEADDE01090807");
    private static readonly byte[] Reply=Convert.FromHexString("01000F00EFBEADDE7856341200CDAB");

    private static Task HeaderBoundaries()
    {
        byte[] maximum=Convert.FromHexString("0100002078563412EFBEADDE01");
        Check.True(LocalPartyTcpRelayPackets.TryReadHeader(maximum,out var frame));
        Check.Equal((ushort)8192,frame.Length);
        Check.True(!frame.Registration&&!frame.Ping);Check.Equal(A,frame.Source);Check.Equal(B,frame.Destination);
        Check.True(LocalPartyTcpRelayPackets.TryReadHeader(PingA.AsSpan(0,LocalPartyTcpRelayPackets.HeaderLength),out var ping));
        Check.Equal((ushort)LocalPartyTcpRelayPackets.PingLength,ping.Length);
        Check.True(!ping.Registration&&ping.Ping);Check.Equal(A,ping.Source);Check.Equal(A,ping.Destination);
        foreach(string hex in new[]{
            "00000C007856341278563412","00000D00785634127856341201","00000D0078563412EFBEADDE00",
            "0100012078563412EFBEADDE00","01000D0078563412EFBEADDE00","0100100078563412EFBEADDE02",
            "0200100078563412EFBEADDE00","0100100000000000EFBEADDE00","01001000785634127856341200",
            "05001000785634127856341200","05001200785634127856341200","0500110078563412EFBEADDE00",
            "05001100785634127856341201","04001100785634127856341200"})
            Check.True(!LocalPartyTcpRelayPackets.TryReadHeader(Convert.FromHexString(hex),out _));
        return Task.CompletedTask;
    }

    private static async Task<TcpClient> Connect(int port,CancellationToken token)
    {
        var client=new TcpClient(AddressFamily.InterNetwork);
        try {await client.ConnectAsync(IPAddress.Loopback,port,token);return client;}
        catch {client.Dispose();throw;}
    }

    private static async Task ExpectEof(TcpClient client,CancellationToken token)
    {
        try {Check.Equal(0,await client.GetStream().ReadAsync(new byte[1],token));}
        catch(IOException error) when(error.InnerException is SocketException
            {SocketErrorCode:SocketError.ConnectionReset or SocketError.ConnectionAborted}) { }
    }

    private static async Task Forwarding()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        int peers=1;
        var owners=new ConcurrentDictionary<uint,string>();
        owners[A]="first";owners[B]="second";
        var denied=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleOwner=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,8,
            (key,address)=>address.Equals(IPAddress.Loopback)?owners.GetValueOrDefault(key):null,
            (source,id,target,other)=>
            {
                bool allowed=Volatile.Read(ref peers)!=0 && owners.GetValueOrDefault(source)==id
                    && owners.GetValueOrDefault(target)==other;
                if(!allowed)denied.TrySetResult();
                if(owners.GetValueOrDefault(source)!=id)staleOwner.TrySetResult();
                return allowed;
            });
        relay.Start();
        using var first=await Connect(relay.Port,token);
        using var second=await Connect(relay.Port,token);
        var sender=first.GetStream();var receiver=second.GetStream();
        await sender.WriteAsync(RegisterA.AsMemory(0,7),token);
        await sender.WriteAsync(RegisterA.AsMemory(7),token);
        await receiver.WriteAsync(RegisterB,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"first")&&relay.IsRegistered(B,"second"));
        Check.True(!relay.IsRegistered(A,"second"));
        byte[] two=[..Raw,..Packed];
        await sender.WriteAsync(two.AsMemory(0,10),token);
        await sender.WriteAsync(two.AsMemory(10),token);
        var received=new byte[two.Length];await receiver.ReadExactlyAsync(received,token);Check.Bytes(two,received);
        await receiver.WriteAsync(Reply,token);
        received=new byte[Reply.Length];await sender.ReadExactlyAsync(received,token);Check.Bytes(Reply,received);

        // Observe actual authorization of the denied frame before opening the party again.
        Volatile.Write(ref peers,0);
        await sender.WriteAsync(Raw,token);await denied.Task.WaitAsync(token);
        Volatile.Write(ref peers,1);
        await sender.WriteAsync(Packed,token);
        received=new byte[Packed.Length];await receiver.ReadExactlyAsync(received,token);Check.Bytes(Packed,received);

        // Source binding cannot move to a different owner, even if the source address agrees.
        owners[A]="relogin";
        await sender.WriteAsync(Raw,token);await staleOwner.Task.WaitAsync(token);
        relay.Unregister(A,"first");
        await ExpectEof(first,token);
        using var replacement=await Connect(relay.Port,token);
        await replacement.GetStream().WriteAsync(RegisterA,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"relogin"));
        relay.Unregister(A,"first");
        Check.True(relay.IsRegistered(A,"relogin"));
        await replacement.GetStream().WriteAsync(Packed,token);
        await receiver.ReadExactlyAsync(received,token);Check.Bytes(Packed,received);
        await replacement.GetStream().WriteAsync(Reply,token); // Claims to be B.
        await ExpectEof(replacement,token);
        await Check.Eventually(()=>!relay.IsRegistered(A,"relogin"));
    }

    private static async Task Registration()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,4,
            (key,address)=>key==A&&address.Equals(IPAddress.Loopback)?"owner":null,(_,_,_,_)=>false);
        relay.Start();
        using var owner=await Connect(relay.Port,token);
        await owner.GetStream().WriteAsync(RegisterA,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"owner"));
        byte[] badTail=[..RegisterA];badTail[^1]=1;
        byte[] badKey=[..RegisterA];badKey[8]=0;
        foreach(byte[] refused in new[]{RegisterA,RegisterB,badTail,badKey,Raw,PingA})
        {
            using var client=await Connect(relay.Port,token);
            await client.GetStream().WriteAsync(refused,token);
            await ExpectEof(client,token);
            Check.True(relay.IsRegistered(A,"owner"));
        }
        // Shutdown drains an already-authenticated peer and an incomplete registration.
        using var partial=await Connect(relay.Port,token);
        await partial.GetStream().WriteAsync(RegisterB.AsMemory(0,2),token);
        await relay.DisposeAsync().AsTask().WaitAsync(token);
        await ExpectEof(owner,token);await ExpectEof(partial,token);
        Check.True(!relay.IsRegistered(A,"owner"));
    }

    private static async Task ReconnectTakeoverAfterIdle()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,6,
            (key,address)=>address.Equals(IPAddress.Loopback)?(key==A?"ownerA":key==B?"ownerB":null):null,
            (s,so,t,to)=>s==A&&so=="ownerA"&&t==B&&to=="ownerB"||s==B&&so=="ownerB"&&t==A&&to=="ownerA",
            reconnectTakeoverIdle:TimeSpan.FromMilliseconds(80));
        relay.Start();
        Check.True(relay.IsListening);
        using var oldA=await Connect(relay.Port,token);
        using var peerB=await Connect(relay.Port,token);
        await oldA.GetStream().WriteAsync(RegisterA,token);
        await peerB.GetStream().WriteAsync(RegisterB,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"ownerA")&&relay.IsRegistered(B,"ownerB"));

        // Immediate duplicate while active (<80ms) is rejected.
        using (var activeDup=await Connect(relay.Port,token))
        {
            await activeDup.GetStream().WriteAsync(RegisterA,token);
            await ExpectEof(activeDup,token);
        }

        // After idle (>80ms), same-owner reconnect takes over seamlessly and evicts the stale half-open socket.
        await Task.Delay(120,token);
        using var newA=await Connect(relay.Port,token);
        await newA.GetStream().WriteAsync(RegisterA,token);
        await ExpectEof(oldA,token);
        Check.True(relay.IsRegistered(A,"ownerA"));
        await newA.GetStream().WriteAsync(Raw,token);
        var received=new byte[Raw.Length];
        await peerB.GetStream().ReadExactlyAsync(received,token);
        Check.Bytes(Raw,received);
    }

    private static async Task KeepalivePingPong()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        int peers=0;
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,8,
            (key,address)=>address.Equals(IPAddress.Loopback)?(key==A?"first":key==B?"second":null):null,
            (s,so,t,to)=>Volatile.Read(ref peers)!=0&&(s==A&&so=="first"&&t==B&&to=="second"||s==B&&so=="second"&&t==A&&to=="first"));
        relay.Start();
        using var first=await Connect(relay.Port,token);
        using var second=await Connect(relay.Port,token);
        var streamA=first.GetStream();var streamB=second.GetStream();
        await streamA.WriteAsync(RegisterA,token);
        await streamB.WriteAsync(RegisterB,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"first")&&relay.IsRegistered(B,"second"));

        // 110CN sends type-5 keepalive immediately upon connecting (even before forming a party).
        await streamA.WriteAsync(PingA.AsMemory(0,9),token);
        await streamA.WriteAsync(PingA.AsMemory(9),token);
        var pong=new byte[PongA.Length];
        await streamA.ReadExactlyAsync(pong,token);
        Check.Bytes(PongA,pong);
        Check.True(relay.IsRegistered(A,"first"));
        Check.Equal(0L,relay.ForwardedFrames);

        // Coalesced keepalive + peer forward succeeds once in a party, and bidirectional relay stays intact.
        Volatile.Write(ref peers,1);
        byte[] coalesced=[..PingA,..Raw];
        await streamA.WriteAsync(coalesced,token);
        await streamA.ReadExactlyAsync(pong,token);
        Check.Bytes(PongA,pong);
        var forwarded=new byte[Raw.Length];
        await streamB.ReadExactlyAsync(forwarded,token);
        Check.Bytes(Raw,forwarded);
        await streamB.WriteAsync(Reply,token);
        var reply=new byte[Reply.Length];
        await streamA.ReadExactlyAsync(reply,token);
        Check.Bytes(Reply,reply);
        await Check.Eventually(()=>relay.ForwardedFrames==2L);

        // Spoofed source key in keepalive still drops the misbehaving connection.
        await streamA.WriteAsync(PingB,token);
        await ExpectEof(first,token);
        await Check.Eventually(()=>!relay.IsRegistered(A,"first"));
    }

    private static async Task DropsUnroutableForwardWithoutDisconnect()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,8,
            (key,address)=>address.Equals(IPAddress.Loopback)?(key==A?"first":key==B?"second":null):null,
            (s,so,t,to)=>s==A&&so=="first"&&t==B&&to=="second"||s==B&&so=="second"&&t==A&&to=="first");
        relay.Start();
        using var first=await Connect(relay.Port,token);
        using var second=await Connect(relay.Port,token);
        var streamA=first.GetStream();var streamB=second.GetStream();
        await streamA.WriteAsync(RegisterA,token);
        await streamB.WriteAsync(RegisterB,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"first")&&relay.IsRegistered(B,"second"));

        // 110CN residual type-1 frames with dest=0 (49B) and dest=self (21B) must be drained and dropped without closing TCP.
        byte[] zeroDest=new byte[49];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(zeroDest.AsSpan(0,2),LocalPartyTcpRelayPackets.ForwardType);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(zeroDest.AsSpan(2,2),(ushort)zeroDest.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(zeroDest.AsSpan(4,4),A);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(zeroDest.AsSpan(8,4),0u);
        zeroDest[12]=0;
        for(int i=13;i<zeroDest.Length;i++)zeroDest[i]=(byte)(i^0x5A);

        byte[] selfDest=new byte[21];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfDest.AsSpan(0,2),LocalPartyTcpRelayPackets.ForwardType);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(selfDest.AsSpan(2,2),(ushort)selfDest.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(selfDest.AsSpan(4,4),A);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(selfDest.AsSpan(8,4),A);
        selfDest[12]=1;
        for(int i=13;i<selfDest.Length;i++)selfDest[i]=(byte)(i^0xA5);

        byte[] coalesced=[..zeroDest,..selfDest,..PingA,..Raw];
        await streamA.WriteAsync(coalesced,token);

        var pong=new byte[PongA.Length];
        await streamA.ReadExactlyAsync(pong,token);
        Check.Bytes(PongA,pong);

        var forwarded=new byte[Raw.Length];
        await streamB.ReadExactlyAsync(forwarded,token);
        Check.Bytes(Raw,forwarded);
        Check.True(relay.IsRegistered(A,"first"));
        await Check.Eventually(()=>relay.ForwardedFrames==1L);

        // Spoofed source key must still terminate the connection immediately.
        await streamA.WriteAsync(Reply,token);
        await ExpectEof(first,token);
        await Check.Eventually(()=>!relay.IsRegistered(A,"first"));
    }

    private static async Task PrimarySecondarySourceAndAsyncFanout()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=deadline.Token;
        int isPrimaryMode=0;
        await using var relay=new LocalPartyTcpRelayServer(IPAddress.Loopback,0,8,
            (_, _)=>null,
            (s,so,t,to)=>(s==A&&so=="ownerA"&&t==B&&to=="ownerB")||(s==B&&so=="ownerB"&&t==A&&to=="ownerA"),
            reconnectTakeoverIdle:TimeSpan.FromSeconds(5),
            resolveRegistrationDetailed:(key,_)=>key switch
            {
                A=>new LocalPartyTcpRelayRegistration("ownerA",Volatile.Read(ref isPrimaryMode)!=0),
                B=>new LocalPartyTcpRelayRegistration("ownerB",IsPrimarySource:true),
                _=>null
            });
        relay.Start();

        // 1) Secondary (STUN/accelerator) source registers cleanly.
        using var secA=await Connect(relay.Port,token);
        using var peerB=await Connect(relay.Port,token);
        await secA.GetStream().WriteAsync(RegisterA,token);
        await peerB.GetStream().WriteAsync(RegisterB,token);
        await Check.Eventually(()=>relay.IsRegistered(A,"ownerA")&&relay.IsRegistered(B,"ownerB"));

        // 2) Primary TCP-IP connection supersedes secondary IMMEDIATELY (even within 5s idle window).
        Volatile.Write(ref isPrimaryMode,1);
        using var priA=await Connect(relay.Port,token);
        await priA.GetStream().WriteAsync(RegisterA,token);
        await ExpectEof(secA,token);
        Check.True(relay.IsRegistered(A,"ownerA"));

        // 3) Secondary source CANNOT evict an active primary registration (C4 anti-hijack).
        Volatile.Write(ref isPrimaryMode,0);
        using var hijackSec=await Connect(relay.Port,token);
        await hijackSec.GetStream().WriteAsync(RegisterA,token);
        await ExpectEof(hijackSec,token);
        Check.True(relay.IsRegistered(A,"ownerA"));

        // 4) Async write coalescing forwards burst frames + ping-pong cleanly.
        byte[] burst=[..Raw,..Packed,..PingA];
        await priA.GetStream().WriteAsync(burst,token);
        var pong=new byte[PongA.Length];
        await priA.GetStream().ReadExactlyAsync(pong,token);
        Check.Bytes(PongA,pong);
        var recv=new byte[Raw.Length+Packed.Length];
        await peerB.GetStream().ReadExactlyAsync(recv,token);
        Check.Bytes([..Raw,..Packed],recv);
    }
}

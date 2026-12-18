using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    public static IEnumerable<(string,Func<Task>)> RelayCases()
    {
        yield return ("Party real cloud TCP login and formation publish working native UDP legs and TCP fallback",NativePartyRelay);
        yield return ("Party direct publishes the verified public IP to each remote player",PublicDirectRows);
        yield return ("Party TCP fallback remains reachable when both NAT5 registrations lack a UDP mapping",NativeTcpOnly);
    }

    internal static (uint Key,IPEndPoint Endpoint) ReadRelayLogin(byte[] login)
    {
        Check.Equal((byte)1,login[0]);
        uint key=U32(login,5);Check.True(key!=0);
        int length=checked((int)U32(login,9));Check.True(length is >=7 and <=15);
        var address=IPAddress.Parse(Encoding.ASCII.GetString(login,13,length));
        int port=checked((ushort)U32(login,13+length));
        Check.True(port>0);Check.Equal((uint)port,U32(login,17+length));
        return (key,new(address,port));
    }

    internal static IPEndPoint ReadRelayRow(byte[] body,int slot,ushort character,uint key)
    {
        Check.Equal(45,body.Length);Check.Equal((byte)2,body[0]);int offset=1+22*slot;
        Check.Equal(character,U16(body,offset));Check.Equal(key,U32(body,offset+12));
        Check.Equal(1500U,U32(body,offset+17));
        var inner=new IPAddress(body.AsSpan(offset+2,4));var outer=new IPAddress(body.AsSpan(offset+6,4));
        Check.Equal(inner,outer);
        return new(outer,BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset+10,2)));
    }

    internal static byte[] RelayFrame(uint source,uint target,byte[] payload)=>new PacketWriter()
        .U16(payload.Length==0?(ushort)0:(ushort)1).U16(checked((ushort)(13+payload.Length)))
        .U32(source).U32(target).U8(0).Raw(payload).Bytes();

    private static async Task RegisterDiscoveredEndpoint(Fixture fixture,Peer peer,UdpClient client,CancellationToken token)
    {
        var listener=Identify(fixture.ChannelInformation[peer.Session.Id]);
        var identify=new IPEndPoint(IPAddress.Parse(listener.Address),listener.PrimaryPort);
        var own=(IPEndPoint)client.Client.LocalEndPoint!;
        await client.SendAsync(new byte[]{1},identify,token);
        var reply=await client.ReceiveAsync(token);
        Check.Equal(identify,reply.RemoteEndPoint);Check.Equal(7,reply.Buffer.Length);Check.Equal((byte)2,reply.Buffer[0]);
        var observed=reply.Buffer[1..5];Array.Reverse(observed);
        Check.Equal(own.Address,new IPAddress(observed));ushort port=U16(reply.Buffer,5);
        Check.Equal(own.Port,(int)port);
        byte[] c2=new PacketWriter().U8(0).Raw(own.Address.GetAddressBytes()).Raw(observed)
            .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block("party-relay"u8).Bytes();
        ushort sequence=await peer.Send(2,c2);Check.Bytes([1],(await peer.Expect(1,2,sequence)).Body);
    }

    private static async Task PublicDirectRows()
    {
        await using var fixture=await Fixture.Create(enableDirect:true);
        var witness=await fixture.Open(3,false,IPAddress.Loopback);
        var native=ReadRelayLogin(fixture.LoginBodies[witness.Session.Id]);
        using var registered=new TcpClient(new IPEndPoint(IPAddress.Loopback,0));
        await registered.ConnectAsync(native.Endpoint);
        await registered.GetStream().WriteAsync(RelayFrame(native.Key,native.Key,[]));
        await Check.Eventually(()=>fixture.Server.IsNativePartyTcpRegistered(native.Key,witness.Session.Id));
        var ipA=IPAddress.Parse("1.48.0.2");var ipB=IPAddress.Parse("1.50.0.3");
        var a=await fixture.Open(1,false,ipA);var b=await fixture.Open(2,false,ipB);
        async Task Register(Peer peer,IPAddress outer,ushort port)
        {
            byte[] c2=new PacketWriter().U8(2).Raw([10,1,2,3]).Raw(outer.GetAddressBytes())
                .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block([]).Bytes();
            var seq=await peer.Send(2,c2);
            Check.Bytes([1],(await peer.Expect(1,2,seq)).Body);
        }
        await Register(a,ipA,21501);await Register(b,ipB,21502);
        await Invite(a,b);await Answer(b,a,true);
        var aList=(await a.Expect(0,11,0)).Body;
        var bList=(await b.Expect(0,11,0)).Body;
        var first=ReadRelayLogin(fixture.LoginBodies[a.Session.Id]);
        var second=ReadRelayLogin(fixture.LoginBodies[b.Session.Id]);
        Check.Equal(new IPEndPoint(ipB,21502),ReadRelayRow(aList,1,b.Character,second.Key));
        Check.Equal(new IPEndPoint(ipA,21501),ReadRelayRow(bList,0,a.Character,first.Key));
        await Rosters(1,0,[(0,a),(1,b)],a,b);
    }

    private static async Task NativeTcpOnly()
    {
        await using var fixture=await Fixture.Create(forceRelay:true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=timeout.Token;
        var source=IPAddress.Parse("127.0.0.2");
        var a=await fixture.Open(1,false,source);
        var b=await fixture.Open(2,false,source);
        var first=ReadRelayLogin(fixture.LoginBodies[a.Session.Id]);
        var second=ReadRelayLogin(fixture.LoginBodies[b.Session.Id]);
        byte[] local=source.GetAddressBytes();
        byte[] c2=new PacketWriter().U8(5).Raw(local).Raw(local).U16(0).U32(1500).Block([]).Bytes();
        foreach(var peer in new[]{a,b})
        {
            var sequence=await peer.Send(2,c2);
            Check.Bytes([1],(await peer.Expect(1,2,sequence)).Body);
        }
        await Invite(a,b);await Answer(b,a,true);
        var aList=(await a.Expect(0,11,0)).Body;
        var bList=(await b.Expect(0,11,0)).Body;
        Check.Equal(0,ReadRelayRow(aList,1,b.Character,second.Key).Port);
        Check.Equal(0,ReadRelayRow(bList,0,a.Character,first.Key).Port);
        await Rosters(1,0,[(0,a),(1,b)],a,b);
        using var from=new TcpClient(new IPEndPoint(source,0));
        using var to=new TcpClient(new IPEndPoint(source,0));
        await from.ConnectAsync(first.Endpoint,token);
        await to.ConnectAsync(second.Endpoint,token);
        await from.GetStream().WriteAsync(RelayFrame(first.Key,first.Key,[]),token);
        await to.GetStream().WriteAsync(RelayFrame(second.Key,second.Key,[]),token);
        await Check.Eventually(()=>fixture.Server.IsNativePartyTcpRegistered(first.Key,a.Session.Id)
            &&fixture.Server.IsNativePartyTcpRegistered(second.Key,b.Session.Id));
        byte[] frame=RelayFrame(first.Key,second.Key,[0x51,0x82]);
        await from.GetStream().WriteAsync(frame,token);
        var received=new byte[frame.Length];
        await to.GetStream().ReadExactlyAsync(received,token);
        Check.Bytes(frame,received);
    }

    private static async Task NativePartyRelay()
    {
        await using var f=await Fixture.Create(forceRelay:true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));var token=timeout.Token;
        var firstAddress=IPAddress.Parse("127.0.0.2");var secondAddress=IPAddress.Parse("127.0.0.3");
        var a=await f.Open(1,false,firstAddress);var b=await f.Open(2,false,secondAddress);
        var first=ReadRelayLogin(f.LoginBodies[a.Session.Id]);var second=ReadRelayLogin(f.LoginBodies[b.Session.Id]);
        Check.Equal(first.Endpoint,second.Endpoint);Check.True(first.Endpoint.Port!=f.Server.GamePort);
        Check.Equal(IPAddress.Loopback,first.Endpoint.Address);Check.True(first.Key!=second.Key);
        using var aTcp=new TcpClient(new IPEndPoint(firstAddress,0));
        using var bTcp=new TcpClient(new IPEndPoint(secondAddress,0));
        await aTcp.ConnectAsync(first.Endpoint,token);await bTcp.ConnectAsync(second.Endpoint,token);
        await aTcp.GetStream().WriteAsync(RelayFrame(first.Key,first.Key,[]),token);
        await bTcp.GetStream().WriteAsync(RelayFrame(second.Key,second.Key,[]),token);
        await Check.Eventually(()=>f.Server.IsNativePartyTcpRegistered(first.Key,a.Session.Id)
            &&f.Server.IsNativePartyTcpRegistered(second.Key,b.Session.Id));
        Check.True(f.For(a) is null&&f.For(b) is null);

        using var aUdp=new UdpClient(new IPEndPoint(firstAddress,0));
        using var bUdp=new UdpClient(new IPEndPoint(secondAddress,0));
        await RegisterDiscoveredEndpoint(f,a,aUdp,token);await RegisterDiscoveredEndpoint(f,b,bUdp,token);
        await Invite(a,b);await Answer(b,a,true);
        byte[] aList=(await a.Expect(0,11,0)).Body;byte[] bList=(await b.Expect(0,11,0)).Body;
        await Rosters(1,0,[(0,a),(1,b)],a,b);
        Check.Bytes(aList,(await a.Expect(0,11,0)).Body);Check.Bytes(bList,(await b.Expect(0,11,0)).Body);
        Check.Equal((IPEndPoint)aUdp.Client.LocalEndPoint!,ReadRelayRow(aList,0,a.Character,first.Key));
        Check.Equal((IPEndPoint)bUdp.Client.LocalEndPoint!,ReadRelayRow(bList,1,b.Character,second.Key));
        var aLeg=ReadRelayRow(aList,1,b.Character,second.Key);var bLeg=ReadRelayRow(bList,0,a.Character,first.Key);
        Check.Equal(IPAddress.Loopback,aLeg.Address);Check.Equal(IPAddress.Loopback,bLeg.Address);
        Check.True(aLeg.Port!=bLeg.Port);

        // With UDP unconnected and no learned source ports, the native TCP frame still arrives intact.
        byte[] fallback=RelayFrame(first.Key,second.Key,[0xD0,0x0D,0x2C]);
        await aTcp.GetStream().WriteAsync(fallback,token);
        var received=new byte[fallback.Length];await bTcp.GetStream().ReadExactlyAsync(received,token);Check.Bytes(fallback,received);

        // Both real sockets teach their own leg before the first retained exchange.
        // Repeated probes tolerate either order of the two asynchronous listeners.
        byte[] aProbe=[0xA1],bProbe=[0xB1];
        var learned=aUdp.ReceiveAsync(token).AsTask();
        while(!learned.IsCompleted)
        {
            await aUdp.SendAsync(aProbe,aLeg,token);await bUdp.SendAsync(bProbe,bLeg,token);
            await Task.WhenAny(learned,Task.Delay(10,token));
        }
        var probe=await learned;Check.Equal(aLeg,probe.RemoteEndPoint);Check.Bytes(bProbe,probe.Buffer);
        byte[] datagram=[0xA2,0xF7,0x12];await aUdp.SendAsync(datagram,aLeg,token);
        UdpReceiveResult actual;
        do {actual=await bUdp.ReceiveAsync(token);Check.Equal(bLeg,actual.RemoteEndPoint);}
        while(actual.Buffer.AsSpan().SequenceEqual(aProbe));
        Check.Bytes(datagram,actual.Buffer);

        ushort leave=await b.Send(13,new byte[4]);Check.Bytes([1],(await b.Expect(1,13,leave)).Body);
        await b.Removed(1);await b.Barrier();Check.True(f.For(b) is null);
        await aTcp.GetStream().WriteAsync(fallback,token);
        using var deny=CancellationTokenSource.CreateLinkedTokenSource(token);
        deny.CancelAfter(TimeSpan.FromMilliseconds(350));
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await bTcp.GetStream().ReadExactlyAsync(received,deny.Token));
        Check.True(!token.IsCancellationRequested&&f.Server.IsNativePartyTcpRegistered(second.Key,b.Session.Id));
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}

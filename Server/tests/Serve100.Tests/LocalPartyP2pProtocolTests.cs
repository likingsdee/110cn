using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPartyP2pProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party native N11 endpoint rows preserve raw addresses network ports and peer keys",Endpoints);
        yield return("Party native endpoint builders reject ambiguous identities and retain complete reply bodies",Boundaries);
        yield return("Party native identify only accepts one byte probes and returns the observed network endpoint",Identify);
        yield return("Party native C2 registration validates the complete identity tail and mixed address byte order",Register);
        yield return("Party NAT 5 keeps an unmapped port and its TCP key in the native endpoint row",UnmappedPort);
    }

    private static Task Endpoints()
    {
        // Literal independent vector: two22B native rows with deliberately
        // different address octets, BE ports, LE keys, NAT/MTU and condition.
        LocalPartyP2pPeerView a=new(0x1234,0x04030201,0x08070605,0x2345,0xA1B2C3D4,5,1500,100);
        LocalPartyP2pPeerView b=new(0x5678,0x0C0B0A09,0x100F0E0D,0x6789,0x11223344,2,1200,73);
        Check.Bytes(Convert.FromHexString("02341201020304050607082345D4C3B2A105DC050000647856090A0B0C0D0E0F1067894433221102B004000049"),LocalPartyP2pPackets.Peers([a,b]));
        Check.Equal(89,LocalPartyP2pPackets.Peers([a,b,a with {Uid=3,PeerKey=3},b with {Uid=4,PeerKey=4}]).Length);
        Check.Bytes([0],LocalPartyP2pPackets.Peers([]));
        return Task.CompletedTask;
    }

    private static Task UnmappedPort()
    {
        var report=LocalPartyP2pPackets.ReadRegister(Convert.FromHexString("050A0000070A00000700000002000000000000"));
        LocalPartyP2pPeerView peer=new(0x1234,report.InnerAddress,report.OuterAddress,report.Port,
            0x11223344,report.NatType,report.Mtu,100);
        Check.Bytes(Convert.FromHexString("0134120A0000070A000007000044332211050002000064"),
            LocalPartyP2pPackets.Peers([peer]));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Peers([peer with {PeerKey=0}]));
        foreach(byte type in new byte[]{0,1,2,3,4,6,255})
            Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Peers([peer with {NatType=type}]));
        return Task.CompletedTask;
    }

    private static Task Boundaries()
    {
        LocalPartyP2pPeerView a=new(1,0,0,1,1,0,0,0);
        foreach(LocalPartyP2pPeerView[] peers in new LocalPartyP2pPeerView[][]{
            [a,a],[a,a with {Uid=2}],[a,a with {PeerKey=2}],
            [a with {Uid=0}],[a with {PeerKey=0}],[a with {Port=0}],
            [a,a,a,a,a]})
            Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Peers(peers));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Peers(null!));
        Check.Bytes([1],LocalPartyP2pPackets.RegisterReply(true));
        Check.Bytes([0,0x34,0x12],LocalPartyP2pPackets.RegisterReply(false,0x1234));
        for(byte slot=0;slot<4;slot++)Check.Bytes([slot],LocalPartyP2pPackets.Host(slot));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Host(4));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.Host(255));
        return Task.CompletedTask;
    }

    private static Task Identify()
    {
        Check.True(LocalPartyP2pPackets.IsIdentifyRequest([1]));
        foreach(byte[] invalid in new byte[][]{[],[0],[2],[5],[6],[1,0],[1,1]})
            Check.True(!LocalPartyP2pPackets.IsIdentifyRequest(invalid));
        Check.Bytes(Convert.FromHexString("02040302014523"),LocalPartyP2pPackets.IdentifyReply(0x04030201,0x2345));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.IdentifyReply(0x04030201,0));
        return Task.CompletedTask;
    }

    private static Task Register()
    {
        byte[] body=Convert.FromHexString("0101020304050607082345DC05000003000000696431");
        var request=LocalPartyP2pPackets.ReadRegister(body);
        Check.Equal((byte)1,request.NatType);Check.Equal(0x04030201U,request.InnerAddress);
        Check.Equal(0x08070605U,request.OuterAddress);Check.Equal((ushort)0x2345,request.Port);
        Check.Equal(1500U,request.Mtu);Check.Bytes([0x69,0x64,0x31],request.Identity);
        Check.Bytes(Convert.FromHexString("01341201020304050607082345D4C3B2A101DC05000064"),
            LocalPartyP2pPackets.Peers([new(0x1234,request.InnerAddress,request.OuterAddress,request.Port,0xA1B2C3D4,request.NatType,request.Mtu,100)]));
        for(int size=0;size<body.Length;size++)
            Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.ReadRegister(body[..size]));
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.ReadRegister([..body,0]));
        byte[] zeroTail=body[..19];zeroTail[15]=0;
        Check.Equal(0,LocalPartyP2pPackets.ReadRegister(zeroTail).Identity.Length);
        byte[] oversized=new byte[19+LocalPartyP2pPackets.MaximumIdentityBytes+1];
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.ReadRegister(oversized));
        byte[] invalidLength=(byte[])body.Clone();invalidLength[15]=4;
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.ReadRegister(invalidLength));
        invalidLength[15]=2;
        Check.Throws<ProtocolException>(()=>LocalPartyP2pPackets.ReadRegister(invalidLength));
        return Task.CompletedTask;
    }
}

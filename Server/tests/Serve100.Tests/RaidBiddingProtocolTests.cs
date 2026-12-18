using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidBiddingProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid bidding C1901 has two exact native fields and no caller supplied lot identity",Bid);
        yield return("Raid bidding native ACK success has complete UID name index raw values price and outcome",Acknowledgement);
        yield return("Raid bidding notifications retain complete start items and actual UID join rows",Notices);
    }
    private static Task Bid()
    {
        Check.Equal(new LocalRaidBiddingBidRequest(0,0x11223344),LocalRaidBiddingPackets.ReadBid(Convert.FromHexString("0044332211")));
        Check.Equal(new LocalRaidBiddingBidRequest(1,uint.MaxValue),LocalRaidBiddingPackets.ReadBid(Convert.FromHexString("01FFFFFFFF")));
        foreach(var body in new byte[][]{[],[0,1,2,3],new byte[6],[2,0,0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.ReadBid(body));
        Check.Equal((ushort)1901,LocalRaidBiddingPackets.BidOpcode);
        return Task.CompletedTask;
    }
    private static Task Acknowledgement()
    {
        Check.Bytes(Convert.FromHexString("01341201000000410204030201403020104433221101"),
            LocalRaidBiddingPackets.BidAccepted(new(0x1234,[0x41],2,0x01020304,0x10203040,0x11223344,1)));
        Check.Bytes(Convert.FromHexString("001200"),LocalRaidBiddingPackets.BidRejected(18));
        Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.BidAccepted(new(1,new byte[32],0,0,0,1,0)));
        Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.BidAccepted(new(1,[65,0],0,0,0,1,0)));
        // No-bid outcome can carry the native zero UID and empty name; it is not a fictitious participant.
        Check.Equal(21,LocalRaidBiddingPackets.BidAccepted(new(0,[],0,0,0,0,2)).Length);
        return Task.CompletedTask;
    }
    private static Task Notices()
    {
        Check.Bytes(Convert.FromHexString("7856341244332211DDCCBBAA"),LocalRaidBiddingPackets.Start(new(0x12345678,0x11223344,0xAABBCCDD)));
        Check.Bytes(Convert.FromHexString("02000000010000000200000000030000000400000005"),LocalRaidBiddingPackets.Items([new(1,2,0),new(3,4,5)]));
        Check.Bytes(Convert.FromHexString("02000000341201785600"),LocalRaidBiddingPackets.JoinState([new(0x1234,true),new(0x5678,false)]));
        Check.Bytes(new byte[4],LocalRaidBiddingPackets.Items([]));Check.Bytes(new byte[4],LocalRaidBiddingPackets.JoinState([]));
        Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.JoinState([new(1,true),new(1,false)]));
        Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.Items([new(0,1,0)]));
        Check.Throws<ProtocolException>(()=>LocalRaidBiddingPackets.Items([new(1,0,0)]));
        Check.Equal((ushort)2067,LocalRaidBiddingPackets.StartOpcode);Check.Equal((ushort)2068,LocalRaidBiddingPackets.ItemsOpcode);
        Check.Equal((ushort)2069,LocalRaidBiddingPackets.JoinStateOpcode);
        return Task.CompletedTask;
    }
}

namespace Serve100.Protocol;

public sealed record LocalRaidBiddingBidRequest(byte KindRaw,uint Price);
public sealed record LocalRaidBiddingBidView(ushort UserId,byte[] EncodedName,byte LotIndex,
    uint RawA,uint RawB,uint Price,byte Outcome);
public sealed record LocalRaidBiddingStartView(uint TemplateId,uint Raw4,uint StartPrice);
public sealed record LocalRaidBiddingItemView(uint TemplateId,uint Count,byte Raw8);
public sealed record LocalRaidBiddingJoinView(ushort UserId,bool Eligible);

/// <summary>Complete matching-client auction bodies. The command carries no lot
/// identity: the shared raid owner must bind it to the admitted current lot.
/// Raw fields are preserved independently of business interpretation.</summary>
public static class LocalRaidBiddingPackets
{
    public const ushort BidOpcode=1901,StartOpcode=2067,ItemsOpcode=2068,JoinStateOpcode=2069;
    public static LocalRaidBiddingBidRequest ReadBid(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte kind=reader.U8();uint price=reader.U32();reader.End();
        // The quick-increment sender writes zero; the typed/confirmed sender writes one.
        if(kind>1)throw new ProtocolException("Unsupported native auction bid kind");
        return new(kind,price);
    }
    public static byte[] BidAccepted(LocalRaidBiddingBidView bid)
    {
        if(bid.EncodedName.Length>31||bid.EncodedName.Contains((byte)0)||bid.Outcome>2)
            throw new ProtocolException("Auction bid name or outcome exceeds its native consumer");
        return Writer().U8(1).U16(bid.UserId).Block(bid.EncodedName).U8(bid.LotIndex)
            .U32(bid.RawA).U32(bid.RawB).U32(bid.Price).U8(bid.Outcome).Bytes();
    }
    public static byte[] BidRejected(ushort error)=>Writer().U8(0).U16(error).Bytes();
    public static byte[] Start(LocalRaidBiddingStartView lot)=>Writer().U32(lot.TemplateId).U32(lot.Raw4).U32(lot.StartPrice).Bytes();
    public static byte[] Items(IReadOnlyList<LocalRaidBiddingItemView> items)
    {
        Count(items.Count);var writer=Writer().U32((uint)items.Count);
        foreach(var item in items)
        {
            if(item.TemplateId==0||item.Count==0)throw new ProtocolException("Auction item requires a real positive source item");
            writer.U32(item.TemplateId).U32(item.Count).U8(item.Raw8);
        }
        return writer.Bytes();
    }
    public static byte[] JoinState(IReadOnlyList<LocalRaidBiddingJoinView> members)
    {
        Count(members.Count);
        if(members.Any(member=>member.UserId==0)||members.Select(member=>member.UserId).Distinct().Count()!=members.Count)
            throw new ProtocolException("Auction participation requires distinct real UIDs");
        var writer=Writer().U32((uint)members.Count);
        foreach(var member in members)writer.U16(member.UserId).U8(member.Eligible?(byte)1:(byte)0);
        return writer.Bytes();
    }
    private static PacketWriter Writer()=>new(WireRules.MaximumFrameBytes-16);
    private static void Count(int count)
    {
        if(count is <0 or >255)throw new ProtocolException("Auction notification count exceeds the bounded native collection");
    }
}

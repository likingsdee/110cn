namespace Serve100.Protocol;

public readonly record struct LocalBlackExileRewardItemView(byte CardKindRaw,uint ItemIndex,uint Count,uint Raw2);
public sealed record LocalBlackExileRewardMemberView(byte Slot,IReadOnlyList<LocalBlackExileRewardItemView> Items);

/// <summary>Shared native N1661 body. Card grouping and extra value stay explicit caller choices.</summary>
public static class LocalBlackExileRewardPackets
{
    public const ushort RewardsOpcode=1661;
    public const byte NotificationClass=0;
    // Same-hash consumer033FB1C0..033FB2EB, registered0341F1DB/E2.
    // No channel branch changes its wire grammar. UI compatibility remains unobserved.
    public static byte[] Rewards(uint elapsedMilliseconds,IReadOnlyList<LocalBlackExileRewardMemberView> members)
        =>Write(elapsedMilliseconds,members,extra110:null);

    // Native 110CN N1661 (0x3fd6510..0x3fd6666): inserts U32 extra110 (default 0)
    // immediately after elapsedMilliseconds and before memberCount; member/item rows are unchanged.
    public static byte[] Build110(uint elapsedMilliseconds,IReadOnlyList<LocalBlackExileRewardMemberView> members,uint extra110=0)
        =>Write(elapsedMilliseconds,members,extra110);

    private static byte[] Write(uint elapsedMilliseconds,IReadOnlyList<LocalBlackExileRewardMemberView> members,uint? extra110)
    {
        if(members is null||members.Count is <1 or >4||members.Any(member=>member is null||member.Slot>3
            ||member.Items is null||member.Items.Count>byte.MaxValue)
            ||members.Select(member=>member.Slot).Distinct().Count()!=members.Count)
            throw new ProtocolException("SemiRaid1661 requires one to four distinct actual member slots");
        var writer=new PacketWriter().U32(elapsedMilliseconds);
        if(extra110 is {} extra)writer.U32(extra);
        writer.U8((byte)members.Count);
        foreach(var member in members)
        {
            writer.U8(member.Slot).U8((byte)member.Items.Count);
            foreach(var item in member.Items)
            {
                if(item.CardKindRaw>4||item.ItemIndex==0||item.Count==0)
                    throw new ProtocolException("SemiRaid1661 requires complete real item rows and explicit native card grouping");
                writer.U8(item.CardKindRaw).U32(item.ItemIndex).U32(item.Count).U32(item.Raw2);
            }
        }
        return writer.Bytes();
    }
}

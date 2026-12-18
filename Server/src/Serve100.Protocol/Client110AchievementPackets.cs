using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110AchievementRequest(int Kind, int Category);
public readonly record struct Client110AchievementWireRow(int Id, int Stage, int Value);

public static class Client110AchievementPackets
{
    public const ushort RequestOpcode = 1982;
    public const int RequestBytes = 8;
    public const ushort NoticeOpcode = 2176;
    public const ushort OtherNoticeOpcode = 2177;
    public const ushort CategoryLevelUpNoticeOpcode = 2178;

    public static Client110AchievementRequest Read(ReadOnlySpan<byte> body)
    {
        if (body.Length != RequestBytes)
            throw new ProtocolException("C1982 must contain a kind and category");
        return new(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body[4..]));
    }

    public static byte[] Ack(IReadOnlyList<Client110AchievementWireRow> categories,
        IReadOnlyList<Client110AchievementWireRow> achievements)
        => new PacketWriter(checked(9 + (categories.Count + achievements.Count) * 12))
            .U8(1).Raw(Lists(categories, achievements, 0).Bytes()).Bytes();

    public static byte[] Reject() => new PacketWriter(3).U8(0).U16(3).Bytes();

    public static byte[] Notice(IReadOnlyList<Client110AchievementWireRow> categories,
        IReadOnlyList<Client110AchievementWireRow> achievements)
        => Lists(categories, achievements, 6).U32(0).U16(0).Bytes();

    // Native 110CN N2177 (0x141245140 -> 0x141245160(cl=1)): identical payload to N2176, populates other-character manager.
    public static byte[] OtherNotice(IReadOnlyList<Client110AchievementWireRow> categories,
        IReadOnlyList<Client110AchievementWireRow> achievements)
        => Notice(categories, achievements);

    // Native 110CN N2178 (0x141245be0): fixed 4B = U16(kind=1) + U16(actorId) -> plays AdvAchivementAlarm_backgrounds.ani.
    public static byte[] CategoryLevelUpNotice(ushort actorId, ushort kind = 1)
        => new PacketWriter(4).U16(kind).U16(actorId).Bytes();

    private static PacketWriter Lists(IReadOnlyList<Client110AchievementWireRow> categories,
        IReadOnlyList<Client110AchievementWireRow> achievements, int tailBytes)
    {
        var packet = new PacketWriter(checked(8 + (categories.Count + achievements.Count) * 12 + tailBytes));
        void Rows(IReadOnlyList<Client110AchievementWireRow> rows)
        {
            packet.U32(checked((uint)rows.Count));
            foreach (var row in rows)
                packet.U32(checked((uint)row.Id)).U32(checked((uint)row.Stage)).U32(checked((uint)row.Value));
        }
        Rows(categories);
        Rows(achievements);
        return packet;
    }
}

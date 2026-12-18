using System.Collections.Immutable;

namespace Serve100.Protocol;

public readonly record struct LocalCardUpgradeRequest(ushort TargetSlot, ImmutableArray<ushort> MaterialSlots);

public static class LocalCardUpgradePackets
{
    public const ushort Opcode = 595;

    public static LocalCardUpgradeRequest Read(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7 || body[0] != 0 || body[3] is < 1 or > 4)
            throw new ProtocolException("Invalid monster card upgrade request header");

        byte count = body[3];
        int length = 4 + count * 3;
        if (body.Length != length && (body.Length != ((length + 3) & ~3) || body[length..].ContainsAnyExcept((byte)0)))
            throw new ProtocolException("Invalid monster card upgrade request length");

        var reader = new PacketReader(body[..length]);
        reader.U8();
        ushort target = reader.U16();
        reader.U8();
        if (target > short.MaxValue)
            throw new ProtocolException("Invalid monster card upgrade target slot");

        var materials = ImmutableArray.CreateBuilder<ushort>(count);
        for (int index = 0; index < count; index++)
        {
            byte list = reader.U8();
            ushort slot = reader.U16();
            if (list != 0 || slot > short.MaxValue)
                throw new ProtocolException("Invalid monster card upgrade material slot");
            materials.Add(slot);
        }
        return new(target,materials.MoveToImmutable());
    }

    public static byte[] Accepted(bool upgraded,uint item,byte level) =>
        new PacketWriter(7).U8(1).U8(upgraded ? (byte)1 : (byte)0).U32(item).U8(level).Bytes();

    public static byte[] Rejected() => [0,22,0];
}

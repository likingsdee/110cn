namespace Serve100.Protocol;

public sealed record LocalExpertJobShopCreateRequest(
    byte Kind, byte Level, uint Fee, ushort X, ushort Y, ushort PlacementToken);

public static class LocalExpertJobShopPackets
{
    public const ushort CreateOpcode = 590, EnterOpcode = 591, CloseOpcode = 592;
    public const ushort OpenedOpcode = 525, ClosedOpcode = 526, UpdatedOpcode = 531;
    public const ushort DisassemblyServedOpcode = 203, EnchantServedOpcode = 519;
    public const byte DisassemblyKind = 0, EnchantKind = 3, DeployedState = 1;

    // 030A90EE..030A918A writes the store level as a one-byte DSTR.
    public static LocalExpertJobShopCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte kind = reader.U8();
        var level = reader.Block(1);
        if (level.Length != 1)
            throw new ProtocolException("Expert shop level must contain one byte");
        ValidateKindAndLevel(kind, level[0]);
        var request = new LocalExpertJobShopCreateRequest(
            kind, level[0], reader.U32(), reader.U16(), reader.U16(), reader.U16());
        reader.End();
        return request;
    }

    public static ushort ReadEnter(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort owner = reader.U16();
        reader.End();
        return owner;
    }

    // 100 级为空包 (0B)；110CN DNF.exe (0x3ccf38d / 0x3cd18ed) 固定写入 1B (U8 flag)。
    public static void ReadClose(ReadOnlySpan<byte> body, bool allowClient110Flag = false)
    {
        if (allowClient110Flag && body.Length == 1)
            return;
        LocalExpertJobPackets.ReadEmpty(body);
    }

    public static byte[] Created() => [1];

    // 034258A0 applies the notification to an already known actor.
    public static byte[] Opened(byte kind, ushort owner, byte level, int town, int area, ushort x, ushort y,
        int fee, byte renderMode, IReadOnlyList<byte> rarities)
    {
        if (fee < 0)
            throw new ProtocolException("Invalid expert shop fee");
        var writer = WriteShop(kind, owner, level);
        writer.I32(town).I32(area).U16(x).U16(y).I32(fee).U8(renderMode);
        return WriteRarities(writer, kind, rarities).Bytes();
    }

    // 033A7C50 reads distinct tails for the two store types.
    public static byte[] EnteredDisassembly(byte level, int fee, int durability)
    {
        ValidateKindAndLevel(DisassemblyKind, level);
        if (fee < 0 || durability < 0)
            throw new ProtocolException("Invalid disassembly shop state");
        return new PacketWriter().U8(1).U8(DisassemblyKind).U8(level).I32(fee).I32(durability).Bytes();
    }

    public static byte[] EnteredEnchant(ushort owner, int durability)
    {
        if (durability < 0)
            throw new ProtocolException("Invalid enchant shop durability");
        return new PacketWriter().U8(1).U8(EnchantKind).U16(owner).I32(durability).Bytes();
    }

    // C592 has no registered ACK. N526 removes the actor's shop.
    public static byte[] Closed(ushort owner) => new PacketWriter().U16(owner).Bytes();

    public static byte[] Updated(byte kind, ushort owner, byte level, IReadOnlyList<byte> rarities) =>
        WriteRarities(WriteShop(kind, owner, level), kind, rarities).Bytes();

    // N203 -> 0342FAB0. The first byte selects the committed-service branch.
    public static byte[] DisassemblyServed(uint gold, int durability, int feeReceived)
    {
        if (durability < 0 || feeReceived < 0)
            throw new ProtocolException("Invalid disassembly shop settlement");
        return new PacketWriter().U8(1).U32(gold).I32(durability).I32(feeReceived).Bytes();
    }

    // N519 -> 034350D0. The second word is read but unused in this consumer.
    public static byte[] EnchantServed(uint gold, int opaque) => new PacketWriter().U32(gold).I32(opaque).Bytes();

    private static PacketWriter WriteShop(byte kind, ushort owner, byte level)
    {
        ValidateKindAndLevel(kind, level);
        return new PacketWriter().U8(kind).U16(owner).U32(1).U8(level);
    }

    private static PacketWriter WriteRarities(PacketWriter writer, byte kind, IReadOnlyList<byte> rarities)
    {
        if (rarities.Count > byte.MaxValue || (kind == DisassemblyKind && rarities.Count != 0))
            throw new ProtocolException("Invalid expert shop rarities");
        if (kind == EnchantKind)
        {
            writer.U8((byte)rarities.Count);
            foreach (byte rarity in rarities)
                writer.U8(rarity);
        }
        return writer;
    }

    private static void ValidateKindAndLevel(byte kind, byte level)
    {
        if (kind is not (DisassemblyKind or EnchantKind) || level is < 1 or > 11)
            throw new ProtocolException("Invalid expert shop kind or level");
    }
}

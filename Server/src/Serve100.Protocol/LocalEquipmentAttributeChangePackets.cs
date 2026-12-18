namespace Serve100.Protocol;

public sealed record LocalEquipmentAttributeChangeRequest(ushort TargetSlot, byte MaterialMode, ushort MaterialSlot);

public static class LocalEquipmentAttributeChangePackets
{
    public const ushort Opcode = 1740;

    public static LocalEquipmentAttributeChangeRequest Read(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        var request = new LocalEquipmentAttributeChangeRequest(reader.U16(), reader.U8(), reader.U16());
        reader.End();
        if (request.MaterialMode > 1)
            throw new ProtocolException("Unknown attribute change material mode");
        if (request.TargetSlot >= 0x8000 || request.MaterialSlot >= 0x8000 || request.TargetSlot == request.MaterialSlot)
            throw new ProtocolException("Attribute change requires distinct ordinary bag slots");
        return request;
    }

    public static byte[] Succeeded() => [1];

    public static byte[] Rejected(ushort error) => LocalEquipmentCraftPackets.Rejected(error);
}

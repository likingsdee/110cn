namespace Serve100.Protocol;

public sealed record LocalEquipmentAmalgamationRequest(
    ushort TargetSlot, uint TargetTemplateId, ushort MaterialSlot, uint MaterialTemplateId);

public static class LocalEquipmentAmalgamationPackets
{
    public const ushort Opcode = 1738;

    // C1B772 native sender A74EB0 is shared by the weapon and equipment tabs.
    public static LocalEquipmentAmalgamationRequest Read(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        var request = new LocalEquipmentAmalgamationRequest(
            reader.U16(), reader.U32(), reader.U16(), reader.U32());
        reader.End();
        ValidateReference(request.TargetSlot, request.TargetTemplateId);
        ValidateReference(request.MaterialSlot, request.MaterialTemplateId);
        if (request.TargetSlot == request.MaterialSlot)
            throw new ProtocolException("Amalgamation requires distinct target and material slots");
        return request;
    }

    // ACK A6E8E0 resolves the result from the already-updated ordinary bag.
    public static byte[] Succeeded(ushort slot, uint templateId)
    {
        ValidateReference(slot, templateId);
        return new PacketWriter(7).U8(1).U16(slot).U32(templateId).Bytes();
    }

    public static byte[] Rejected(ushort error) => new PacketWriter(3).U8(0).U16(error).Bytes();

    private static void ValidateReference(ushort slot, uint templateId)
    {
        if (slot >= 0x8000 || templateId is 0 or uint.MaxValue)
            throw new ProtocolException("Invalid amalgamation item reference");
    }
}

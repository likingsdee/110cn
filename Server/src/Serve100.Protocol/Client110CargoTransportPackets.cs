namespace Serve100.Protocol;

public sealed record Client110CargoTransportRequest(
    ushort StoneSlot,
    ushort EquipmentSlot,
    bool Creature,
    uint CharacterSlot,
    byte Mode);

/// <summary>
/// Native 110CN equipment cargo transport (C549 / ACK549, ENUM_CMDPACKET_CARGO_TRANSPORT_ITEM).
/// Verified against unpacked 110CN DNF.exe:
/// - C549 producers: RVA 0x30a1e80 (NPC mode=2, U16(0) + U16(equipSlot) + U8(2) + U32(0xFFFFFFFE))
///   and RVA 0x40f83d0 (CargoTransportStoneWindow, U16(stoneSlot) + U16(equipSlot) + U8(mode) + U32(charSlot)),
///   Slot 3 (Twofish256, BlockSize=16B), logical body = 9B (padded with 7 zero bytes to 16B on wire).
/// - ACK549 consumer: RVA 0x40f2ac0.
///   Failure (3B): U8(0) + U16(errorCode) (4=cargo closed/full, 7=generic, 17=equip absent, 22=stone insufficient, 214=locked).
///   Success (10B): U8(1) + U16(stoneSlot) + U16(equipSlot) + U16(remaining) + U16(destSlot) + U8(reason).
///   For reason=0, consumer reads list0[equipSlot] &amp; list0[stoneSlot], clears [item+0x74]=0 &amp; [item+0x97]=0,
///   moves the local object to list12[destSlot], and updates/deletes list0[stoneSlot].
/// </summary>
public static class Client110CargoTransportPackets
{
    public const ushort Opcode = LocalCargoTransportPackets.Opcode; // 549 (0x225), Slot 3 (Twofish256, BS=16)
    public const int RequestBytes = 9;
    public const int AcceptedBytes = 10;
    public const int RejectedBytes = 3;

    public static Client110CargoTransportRequest Read(ReadOnlySpan<byte> body)
    {
        var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Opcode, body, RequestBytes);
        var (stoneSlot, equipmentSlot, creature, characterSlot, mode) = LocalCargoTransportPackets.Read(trimmed);
        return new Client110CargoTransportRequest(stoneSlot, equipmentSlot, creature, characterSlot, mode);
    }

    public static byte[] Accepted(ushort source, ushort target, uint remaining, ushort destination, byte reason = 0)
        => LocalCargoTransportPackets.Accepted(source, target, remaining, destination, reason);

    public static byte[] Rejected(byte error)
        => LocalCargoTransportPackets.Rejected(error);
}

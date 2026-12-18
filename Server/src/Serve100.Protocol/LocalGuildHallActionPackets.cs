using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalGuildHallAction(uint Action,uint NpcId);

public static class LocalGuildHallActionPackets
{
    public const ushort Opcode=1762;
    public const uint Upgrade=1;

    public static LocalGuildHallAction Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=69)throw new ProtocolException("Invalid guild hall action length");
        // The original sender copies its 13-byte prefix from local state.
        // Upgrade has no parameters after the NPC ID.
        uint action=BinaryPrimitives.ReadUInt32LittleEndian(body[13..]);
        uint npc=BinaryPrimitives.ReadUInt32LittleEndian(body[17..]);
        if(action is <1 or >6||npc==0||action==Upgrade&&body[21..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid guild hall action payload");
        return new(action,npc);
    }

    public static byte[] Result(uint action,uint error=0)
        =>new PacketWriter().U8(1).U32(action).U32(error).Bytes();
}

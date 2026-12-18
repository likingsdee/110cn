using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110ReturnRequest(int Operation, int Parameter);
public readonly record struct Client110ReturnMissionView(int Id, int Progress, int State);

public static class Client110ReturnPackets
{
    public const ushort Opcode = 1758;
    public const int RequestBytes = 21;
    public const ushort StatusOpcode = 1807;
    public const ushort MissionsOpcode = 1808;
    public const ushort DailyOpcode = 1977;
    public const ushort AccumulatedOpcode = 1978;

    public static Client110ReturnRequest Read(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (RequestBytes or 24) || body[RequestBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("C1758 must contain its 21-byte native request");
        return new(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17, 4)));
    }

    public static byte[] Ack(bool accepted)
    {
        // The common result is followed by twelve native bytes which the consumer only copies.
        var writer = new PacketWriter(15).U8(accepted ? (byte)1 : (byte)0);
        if (!accepted) writer.U16(3);
        return writer.Raw(new byte[12]).Bytes();
    }

    public static byte[] Status(bool active, uint ends, bool panelOpened, bool welcomeClaimed = false)
    {
        // DNF.exe 0x1c1adc0 / 0x20b1fb0 实证：+0x06 (U16) 为赛丽亚欢迎礼状态 (0=灰置不可领, 1=可领亮起+红点, 2=已领印章)
        ushort welcomeState = !active ? (ushort)0 : welcomeClaimed ? (ushort)2 : (ushort)1;
        return new PacketWriter(18)
            .U32(active ? 1u : 0u)
            .U16(0)
            .U16(welcomeState)
            .U32(0)
            .U32(ends)
            .U16(panelOpened ? (ushort)1 : (ushort)0)
            .Bytes();
    }

    public static byte[] Missions(IReadOnlyList<Client110ReturnMissionView> rows)
    {
        if (rows.Count > 100 || rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new ProtocolException("C1758 mission list exceeds its fixed native capacity");
        var packet = new PacketWriter(1200);
        foreach (var row in rows)
            packet.U32(checked((uint)row.Id)).U32(checked((uint)row.Progress)).U32(checked((uint)row.State));
        // DNF.exe 0x6189190 / 0x1c1b0c0 实证：原版 chn_returnsystem.evt L1568 多余 [/mission] 会插入幽灵任务 id=0，
        // 空槽必须填 id = 0xFFFFFFFF (-1)，避免 0x1c1b0c0 命中 id=0 导致出现 tier=0 与空白 0/0 金币幽灵格。
        for (int empty = rows.Count; empty < 100; empty++)
            packet.U32(uint.MaxValue).U32(0).U32(0);
        return packet.Bytes();
    }

    public static byte[] Daily(Client110ReturnMissionView mission)
        => new PacketWriter(10).U32(checked((uint)mission.Id)).U16(checked((ushort)mission.Progress))
            .U32(checked((uint)mission.State)).Bytes();

    public static byte[] Accumulated(ushort cleared, uint first, uint second, uint third)
        => new PacketWriter(14).U16(cleared).U32(first).U32(second).U32(third).Bytes();
}

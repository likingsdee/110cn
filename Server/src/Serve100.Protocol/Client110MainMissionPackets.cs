using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110MainMissionRequest(int Operation, int Target);
public readonly record struct Client110MainMissionView(int Slot, int Index, int Progress, bool Claimed, bool RestBonus = false);

public static class Client110MainMissionPackets
{
    public const ushort Command = 1981;
    public const int RequestBytes = 21;
    public const ushort WeeklyNotice = 2172;
    public const ushort DailyNotice = 2173;
    public const ushort ResetDailyNotice = 2268;

    public static Client110MainMissionRequest Read(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (21 or 24) || body[21..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("C1981 requires a 21-byte Main Mission request");
        return new(BinaryPrimitives.ReadInt32LittleEndian(body[13..]), BinaryPrimitives.ReadInt32LittleEndian(body[17..]));
    }

    public static byte[] Ack(int operation, int applicationResult)
        => new PacketWriter(13).U8(1).I32(operation).I32(applicationResult).I32(0).Bytes();

    public static byte[] Reject() => new PacketWriter(3).U8(0).U16(3).Bytes();

    public static byte[] Daily(int rest, int changes, int points, int rewardTier, byte claimedFirst, byte claimedSecond,
        int changedSlot, IReadOnlyList<Client110MainMissionView> rows)
        => WriteRows(new PacketWriter(182).I32(rest).I32(changes).I32(points).I32(rewardTier)
            .U8(claimedFirst).U8(claimedSecond).I32(changedSlot), rows);

    public static byte[] Weekly(int points, int rewardTier, bool claimed,
        IReadOnlyList<Client110MainMissionView> rows)
        => WriteRows(new PacketWriter(169).I32(points).I32(rewardTier).U8(claimed ? (byte)1 : (byte)0), rows);

    private static byte[] WriteRows(PacketWriter writer, IReadOnlyList<Client110MainMissionView> rows)
    {
        if (rows.Any(row => row.Slot is < 0 or > 3 || row.Index < 0 || row.Progress < 0) ||
            rows.Select(row => row.Slot).Distinct().Count() != rows.Count)
            throw new ProtocolException("Invalid Main Mission projection slots");
        for (int slot = 0; slot < 4; slot++)
        {
            int index = -1, progress = 0, status = 0;
            foreach (var row in rows)
            {
                if (row.Slot != slot) continue;
                index = row.Index;
                progress = row.Progress;
                status = row.Claimed ? (row.RestBonus ? 2 : 1) : 0;
                break;
            }
            writer.I32(index).I32(progress).Raw(new byte[28]).I32(status);
        }
        return writer.Bytes();
    }
}

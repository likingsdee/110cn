using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110TrainingSkillWireRow(ushort SkillIndex, ushort HitCount, ulong Damage);

public sealed record Client110TrainingBaseWireRow(
    uint MonsterId,
    uint StopwatchMs,
    uint StopwatchFlag,
    ulong[] ModeDamages,
    uint[] ModeFlags);

public sealed record Client110TrainingDetailRequest(uint MonsterId, byte ModeType);

public sealed record Client110TrainingDetailReport(
    uint MonsterId,
    byte ModeType,
    byte TotalParts,
    byte PartIndex,
    Client110TrainingSkillWireRow[] Entries,
    bool IsSpecialFlag);

public sealed record Client110TrainingStopwatchReport(uint MonsterId, uint StopwatchMs, bool IsSpecialFlag);

/// <summary>
/// Native 110CN training-room damage record packets verified against DNF.exe:
///   C1526 (0B) -> ACK1526 (0x4172750): U8(1) + U8(count) + count * 72B + U8(isSpecialFlag)
///   C1527 (5B) -> ACK1527 (0x4172990): U8(1) + U32(monsterId) + U8(modeType) + U8(count) + count * 12B + U32(unitFlag)
///   C1528 (0x690a70, 9+12*n B, no ACK): chunked skill damage report (max 10/chunk)
///   C1529 (0x4176350, 9B, no ACK): stopwatch time record
///   C1531 (0x690910/0x690f80, 2+330*n B, no ACK): telemetry damage log
/// </summary>
public static class Client110TrainingRoomPackets
{
    public const ushort BaseInfoOpcode = 1526;
    public const ushort DetailInfoOpcode = 1527;
    public const ushort DetailDamageReportOpcode = 1528;
    public const ushort StopwatchOpcode = 1529;
    public const ushort DamageLogOpcode = 1531;

    public const int DetailInfoRequestBytes = 5;
    public const int StopwatchReportBytes = 9;
    public const int DamageLogRecordBytes = 330;

    public static byte[] EncodeBaseInfoAck(IReadOnlyList<Client110TrainingBaseWireRow> rows, bool isSpecialFlag)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = Math.Min(rows.Count, byte.MaxValue);
        var writer = new PacketWriter(3 + count * 72)
            .U8(1)
            .U8(checked((byte)count));

        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            writer.U32(row.MonsterId)
                .U32(row.StopwatchMs)
                .U32(row.StopwatchFlag);
            for (int m = 0; m < 5; m++)
            {
                ulong dmg = row.ModeDamages is not null && m < row.ModeDamages.Length ? row.ModeDamages[m] : 0;
                uint flag = row.ModeFlags is not null && m < row.ModeFlags.Length ? row.ModeFlags[m] : 1u;
                writer.U64(dmg).U32(flag);
            }
        }
        writer.U8(isSpecialFlag ? (byte)1 : (byte)0);
        return writer.Bytes();
    }

    public static Client110TrainingDetailRequest ReadDetailInfoRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != DetailInfoRequestBytes)
            throw new ProtocolException("110CN training room detail request requires 5 bytes");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body), body[4]);
    }

    // Native ACK 1527 (0x4172990): unitFlag=1 preserves raw U64 damage (unitFlag==0 multiplies by 0.001f).
    public static byte[] EncodeDetailInfoAck(
        uint monsterId,
        byte modeType,
        IReadOnlyList<Client110TrainingSkillWireRow> skills,
        uint unitFlag = 1)
    {
        ArgumentNullException.ThrowIfNull(skills);
        int count = Math.Min(skills.Count, byte.MaxValue);
        var writer = new PacketWriter(11 + count * 12)
            .U8(1)
            .U32(monsterId)
            .U8(modeType)
            .U8(checked((byte)count));
        for (int i = 0; i < count; i++)
        {
            var s = skills[i];
            writer.U16(s.SkillIndex).U16(s.HitCount).U64(s.Damage);
        }
        writer.U32(unitFlag);
        return writer.Bytes();
    }

    public static byte[] EncodeDetailInfoRejected(ushort errorCode = 1)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    public static int? TryDetailDamageLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 9) return null;
        int entryCount = body[7];
        if (entryCount > 64) return null;
        int logical = 9 + entryCount * 12;
        return logical <= body.Length ? logical : null;
    }

    public static Client110TrainingDetailReport ReadDetailDamageReport(ReadOnlySpan<byte> body)
    {
        if (body.Length < 9)
            throw new ProtocolException("110CN training room detail damage report is truncated");
        uint monsterId = BinaryPrimitives.ReadUInt32LittleEndian(body);
        byte modeType = body[4];
        byte totalParts = body[5];
        byte partIndex = body[6];
        byte entryCount = body[7];
        int expected = 9 + entryCount * 12;
        if (body.Length != expected)
            throw new ProtocolException("110CN training room detail damage report length mismatch");
        var entries = new Client110TrainingSkillWireRow[entryCount];
        int at = 8;
        for (int i = 0; i < entryCount; i++)
        {
            ushort skillIdx = BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
            ushort hitCount = BinaryPrimitives.ReadUInt16LittleEndian(body[(at + 2)..]);
            ulong damage = BinaryPrimitives.ReadUInt64LittleEndian(body[(at + 4)..]);
            entries[i] = new(skillIdx, hitCount, damage);
            at += 12;
        }
        bool isSpecialFlag = body[at] != 0;
        return new(monsterId, modeType, totalParts, partIndex, entries, isSpecialFlag);
    }

    public static Client110TrainingStopwatchReport ReadStopwatchReport(ReadOnlySpan<byte> body)
    {
        if (body.Length != StopwatchReportBytes)
            throw new ProtocolException("110CN training room stopwatch report requires 9 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            body[8] != 0);
    }

    public static int? TryDamageLogLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2) return null;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (count is 0 or > 16) return null;
        int logical = 2 + count * DamageLogRecordBytes;
        return logical <= body.Length ? logical : null;
    }
}

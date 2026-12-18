using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110AccountFriendAddRequest(string TargetAdventureName, string Message, byte GroupIndex, string Memo);
public sealed record Client110AccountFriendAcceptRequest(string TargetAdventureName, byte GroupIndex, string Memo);
public sealed record Client110AccountFriendRefuseCancelRequest(byte ActionType, string TargetAdventureName);
public sealed record Client110AccountFriendUpdateInfoRequest(string TargetAdventureName, string Memo, byte GroupIndex);
public sealed record Client110AccountFriendGroupWireRow(byte IconIndex, string Name);

public sealed record Client110AccountFriendInfoWireRow(
    ushort AreaId,
    byte ServerId,
    string CharName,
    byte Level,
    byte Job,
    byte GrowTypeByte,
    ushort ChannelNo,
    string AdventureName,
    string Memo,
    uint OfflineSeconds,
    bool IsOfflineMode,
    byte GroupIndex,
    byte StatusFlags = 0,
    uint ExtraFlag = 0);

public sealed record Client110AccountFriendRequestWireRow(
    byte RequestType, // 0=incoming, 1=outgoing
    string AdventureName,
    string Message,
    uint ExpireUnix);

/// <summary>
/// Native 110CN Account Friend (冒险团好友) packets verified against DNF.exe:
///   C1431/ACK1431 (add), C1432/ACK1432 (accept), C1433/ACK1433 (delete),
///   C1434/ACK1434 (refuse=4/cancel=5), C1435/ACK1435 (update memo+group),
///   C1675/ACK1675 (update 4 groups, fixed 61B C2S), C1676 (refresh, 0B),
///   N1364 (friend info), N1365 (requests snapshot), N1366 (delete notice), N1690 (4 groups).
/// Note: ReadStringBlock (0x5921540) requires 0 < byteLen < maxLen; empty string writes U32(0).
/// </summary>
public static class Client110AccountFriendPackets
{
    public const ushort AddRequestOpcode = 1431;
    public const ushort AcceptOpcode = 1432;
    public const ushort DeleteOpcode = 1433;
    public const ushort RefuseCancelOpcode = 1434;
    public const ushort UpdateInfoOpcode = 1435;
    public const ushort UpdateGroupOpcode = 1675;
    public const ushort RefreshOpcode = Client110PreferencePackets.AccountFriendRefreshOpcode; // 1676

    public const ushort FriendInfoNoticeOpcode = 1364;
    public const ushort RequestInfoNoticeOpcode = 1365;
    public const ushort DeleteNoticeOpcode = 1366;
    public const ushort GroupInfoNoticeOpcode = 1690;

    // Strict max byte lengths (< ReadStringBlock maxLen)
    public const int MaxAdventureNameBytes = 16; // maxLen=17
    public const int MaxCharNameBytes = 29;      // maxLen=30
    public const int MaxMemoBytes = 40;          // maxLen=41
    public const int MaxGroupNameBytes = 10;     // maxLen=11
    public const int UpdateGroupRequestBytes = 61; // 13 zero pad + 4*U8 icons + 4*11B CP936 names

    private static readonly Encoding WireEncoding = CreateEncoding();

    // --- C2S Length helpers for Client110PacketCodec ---

    public static int? TryAddRequestLength(ReadOnlySpan<byte> body)
    {
        if (TrySkipStringBlock(body, 0, MaxAdventureNameBytes + 8) is not int p1) return null;
        if (TrySkipStringBlock(body, p1, MaxMemoBytes + 8) is not int p2) return null;
        if (p2 + 1 > body.Length) return null;
        return TrySkipStringBlock(body, p2 + 1, MaxMemoBytes + 8);
    }

    public static int? TryAcceptLength(ReadOnlySpan<byte> body)
    {
        if (TrySkipStringBlock(body, 0, MaxAdventureNameBytes + 8) is not int p1) return null;
        if (p1 + 1 > body.Length) return null;
        return TrySkipStringBlock(body, p1 + 1, MaxMemoBytes + 8);
    }

    public static int? TryDeleteLength(ReadOnlySpan<byte> body)
        => TrySkipStringBlock(body, 0, MaxAdventureNameBytes + 8);

    public static int? TryRefuseCancelLength(ReadOnlySpan<byte> body)
        => body.Length < 5 ? null : TrySkipStringBlock(body, 1, MaxAdventureNameBytes + 8);

    public static int? TryUpdateInfoLength(ReadOnlySpan<byte> body)
    {
        if (TrySkipStringBlock(body, 0, MaxAdventureNameBytes + 8) is not int p1) return null;
        if (TrySkipStringBlock(body, p1, MaxMemoBytes + 8) is not int p2) return null;
        return p2 + 1 <= body.Length ? p2 + 1 : null;
    }

    // --- C2S Readers ---

    public static Client110AccountFriendAddRequest ReadAddRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string target = ReadText(ref reader, MaxAdventureNameBytes + 8);
        string message = ReadText(ref reader, MaxMemoBytes + 8);
        byte group = reader.U8();
        string memo = ReadText(ref reader, MaxMemoBytes + 8);
        reader.End();
        return new(target, message, group, memo);
    }

    public static Client110AccountFriendAcceptRequest ReadAccept(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string target = ReadText(ref reader, MaxAdventureNameBytes + 8);
        byte group = reader.U8();
        string memo = ReadText(ref reader, MaxMemoBytes + 8);
        reader.End();
        return new(target, group, memo);
    }

    public static string ReadDelete(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string target = ReadText(ref reader, MaxAdventureNameBytes + 8);
        reader.End();
        return target;
    }

    public static Client110AccountFriendRefuseCancelRequest ReadRefuseCancel(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte action = reader.U8();
        string target = ReadText(ref reader, MaxAdventureNameBytes + 8);
        reader.End();
        return new(action, target);
    }

    public static Client110AccountFriendUpdateInfoRequest ReadUpdateInfo(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string target = ReadText(ref reader, MaxAdventureNameBytes + 8);
        string memo = ReadText(ref reader, MaxMemoBytes + 8);
        byte group = reader.U8();
        reader.End();
        return new(target, memo, group);
    }

    // Native C1675 (0x2d6ab80): 13B zero pad + 4*U8 iconIdx + 4*11B NUL-terminated CP936 name = 61B.
    public static Client110AccountFriendGroupWireRow[] ReadUpdateGroups(ReadOnlySpan<byte> body)
    {
        if (body.Length != UpdateGroupRequestBytes)
            throw new ProtocolException("110CN account-friend group update requires 61 bytes");
        var rows = new Client110AccountFriendGroupWireRow[4];
        for (int i = 0; i < 4; i++)
        {
            byte icon = body[13 + i];
            var slice = body.Slice(17 + i * 11, 11);
            int nul = slice.IndexOf((byte)0);
            var trimmed = nul >= 0 ? slice[..nul] : slice;
            string name = trimmed.IsEmpty ? "" : DecodeSafe(trimmed);
            rows[i] = new(icon, name);
        }
        return rows;
    }

    // --- S2C ACK Writers ---

    public static byte[] RejectedAck(ushort errorCode)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    // ACK1431 (0x3f6b270) & ACK1432 (0x3f6aed0): U8(1) + StringBlock(advName<=16) + U8(group) + StringBlock(memo<=40)
    public static byte[] AddOrAcceptAcceptedAck(string adventureName, byte groupIndex, string memo)
    {
        var advBytes = EncodeBounded(adventureName, MaxAdventureNameBytes);
        var memoBytes = EncodeBounded(memo, MaxMemoBytes);
        return new PacketWriter(10 + advBytes.Length + memoBytes.Length)
            .U8(1)
            .Block(advBytes)
            .U8(groupIndex)
            .Block(memoBytes)
            .Bytes();
    }

    // ACK1433 (0x3f6b6e0): U8(1) + StringBlock(advName<=16)
    public static byte[] DeleteAcceptedAck(string adventureName)
    {
        var advBytes = EncodeBounded(adventureName, MaxAdventureNameBytes);
        return new PacketWriter(5 + advBytes.Length).U8(1).Block(advBytes).Bytes();
    }

    // ACK1434 (0x3f6b910): U8(1) + U8(actionType) + StringBlock(advName<=16)
    public static byte[] RefuseCancelAcceptedAck(byte actionType, string adventureName)
    {
        var advBytes = EncodeBounded(adventureName, MaxAdventureNameBytes);
        return new PacketWriter(6 + advBytes.Length).U8(1).U8(actionType).Block(advBytes).Bytes();
    }

    // ACK1435 (0x3fa0fe0): U8(1) + StringBlock(advName<=16) + StringBlock(memo<=40) + U8(group)
    // Note field order differs from ACK1431/ACK1432!
    public static byte[] UpdateInfoAcceptedAck(string adventureName, string memo, byte groupIndex)
    {
        var advBytes = EncodeBounded(adventureName, MaxAdventureNameBytes);
        var memoBytes = EncodeBounded(memo, MaxMemoBytes);
        return new PacketWriter(10 + advBytes.Length + memoBytes.Length)
            .U8(1)
            .Block(advBytes)
            .Block(memoBytes)
            .U8(groupIndex)
            .Bytes();
    }

    // ACK1675 (0x3f63010): U8(1)
    public static byte[] UpdateGroupsAcceptedAck() => [1];

    // --- S2C NOTI Writers ---

    // Native N1364 (0x3fcc0a0): U8(count) + count * (U16 areaId, U8 serverId, SB charName<=29, U8 lv, U8 job,
    //   U8 growType, U16 channelNo, SB advName<=16, SB memo<=40, U32 offlineSec, U8 isOfflineMode, U8 groupIdx, U8 flags, U32 extra)
    public static byte[] FriendInfoNotice(IReadOnlyList<Client110AccountFriendInfoWireRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = Math.Min(rows.Count, byte.MaxValue);
        var writer = new PacketWriter(1 + count * 64).U8(checked((byte)count));
        for (int i = 0; i < count; i++)
        {
            var r = rows[i];
            writer.U16(r.AreaId)
                .U8(r.ServerId)
                .Block(EncodeBounded(r.CharName, MaxCharNameBytes))
                .U8(r.Level)
                .U8(r.Job)
                .U8(r.GrowTypeByte)
                .U16(r.ChannelNo)
                .Block(EncodeBounded(r.AdventureName, MaxAdventureNameBytes))
                .Block(EncodeBounded(r.Memo, MaxMemoBytes))
                .U32(r.OfflineSeconds)
                .U8(r.IsOfflineMode ? (byte)1 : (byte)0)
                .U8(r.GroupIndex)
                .U8(r.StatusFlags)
                .U32(r.ExtraFlag);
        }
        return writer.Bytes();
    }

    // Native N1365 (0x3fcc980): full snapshot replacement; U8(count) + count * (U8 type, SB advName<=16, SB msg<=40, U32 expireUnix)
    public static byte[] RequestInfoNotice(IReadOnlyList<Client110AccountFriendRequestWireRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = Math.Min(rows.Count, byte.MaxValue);
        var writer = new PacketWriter(1 + count * 48).U8(checked((byte)count));
        for (int i = 0; i < count; i++)
        {
            var r = rows[i];
            writer.U8(r.RequestType)
                .Block(EncodeBounded(r.AdventureName, MaxAdventureNameBytes))
                .Block(EncodeBounded(r.Message, MaxMemoBytes))
                .U32(r.ExpireUnix);
        }
        return writer.Bytes();
    }

    // Native N1366 (0x3fcbf80): StringBlock(advName<=16)
    public static byte[] DeleteNotice(string adventureName)
    {
        var advBytes = EncodeBounded(adventureName, MaxAdventureNameBytes);
        return new PacketWriter(4 + advBytes.Length).Block(advBytes).Bytes();
    }

    // Native N1690 (0x3ffc8c0): NO count byte; strictly 4 entries of (U8 iconIndex + StringBlock(name<=10))
    public static byte[] GroupInfoNotice(IReadOnlyList<Client110AccountFriendGroupWireRow> groups)
    {
        var writer = new PacketWriter(64);
        for (int i = 0; i < 4; i++)
        {
            byte icon = i < groups.Count ? groups[i].IconIndex : (byte)i;
            string name = i < groups.Count ? groups[i].Name : "";
            writer.U8(icon).Block(EncodeBounded(name, MaxGroupNameBytes));
        }
        return writer.Bytes();
    }

    private static int? TrySkipStringBlock(ReadOnlySpan<byte> body, int offset, int maxBytes)
    {
        if (offset + 4 > body.Length) return null;
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
        if (len > (uint)maxBytes) return null;
        int end = offset + 4 + (int)len;
        return end <= body.Length ? end : null;
    }

    private static string ReadText(ref PacketReader reader, int maxBytes)
    {
        var raw = reader.Block(maxBytes);
        return raw.Length == 0 ? "" : DecodeSafe(raw);
    }

    private static string DecodeSafe(ReadOnlySpan<byte> bytes)
    {
        string text = WireEncoding.GetString(bytes);
        int nul = text.IndexOf('\0');
        return nul >= 0 ? text[..nul] : text;
    }

    private static byte[] EncodeBounded(string? text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        string clean = text.Replace("\0", "", StringComparison.Ordinal);
        if (clean.Length == 0)
            return [];
        var full = WireEncoding.GetBytes(clean);
        if (full.Length <= maxBytes)
            return full;
        // Truncate cleanly on character boundary so encoded CP936 length stays strictly <= maxBytes.
        int lo = 0, hi = clean.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (WireEncoding.GetByteCount(clean.AsSpan(0, mid)) <= maxBytes)
                lo = mid;
            else
                hi = mid - 1;
        }
        return lo == 0 ? [] : WireEncoding.GetBytes(clean[..lo]);
    }

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }
}

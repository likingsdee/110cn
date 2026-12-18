using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>ACK 754（推荐公会列表）单条记录。</summary>
public sealed record Client110GuildRecommendEntry(
    uint GuildKey,
    string GuildName,
    string PromoteMessage);

/// <summary>ACK 262（公会仓库存取历史）单条 57B 记录。</summary>
public sealed record Client110GuildCargoHistoryEntry(
    uint UnixTimestamp,
    byte ActionType,
    string CharName,
    uint ItemId,
    uint ItemCount,
    byte[]? RandomOption = null);

/// <summary>ACK 739（公会贡献/里程碑历史）单条 48B 记录。</summary>
public sealed record Client110GuildMileageHistoryEntry(
    uint UnixTimestamp,
    string CharName,
    sbyte HistoryType,
    uint ContentIndex,
    uint MileageAmount,
    byte Flag = 0);

/// <summary>N2081（进城历史公会聊天回放）单条 1040B 记录。</summary>
public sealed record Client110GuildChatHistoryEntry(
    uint UnixTimestamp,
    string SenderName,
    string Message,
    byte GradeOrColorType = 0,
    string PrefixOrServer = "",
    uint ExtraParam = 0,
    byte Flag = 0,
    byte LinkedItemCount = 0,
    byte[]? LinkedItems = null);

/// <summary>
/// 110CN 公会 P1 日常管理、外观设置、签到出勤、历史记录与上下线/聊天回放协议编解码器。
/// 严格按 DNF.exe 静态反汇编实证（spec_p1_p2.md §1–§3）逐字节对齐。
/// </summary>
public static class Client110GuildManagePackets
{
    // P1-A：成员职位、权限与外观设置
    public const ushort ChangeGradeAuthorityOpcode = 740;   // C740 / ACK740 (slot 12, block 16)
    public const ushort MemberGradeChangedNoticeOpcode = 140; // N140 (slot 0, block 16, 1B)
    public const ushort ChangeGradeNameOpcode = 741;        // C741 / ACK741 (slot 13, block 8)
    public const ushort MemberNamingOpcode = 125;           // C125 / ACK125 (slot 13, block 8)
    public const ushort ChangeMarkOpcode = 779;             // C779 / ACK779 (slot 9, block 16)
    public const ushort MarkChangedNoticeOpcode = 60;       // N60 (slot 4, block 16, 4B guildKey)
    public const ushort ChangeGuildNameOpcode = 179;        // C179 / ACK179 (slot 11, block 8)
    public const ushort GuildNameChangedNoticeOpcode = 218; // N218 (slot 8, block 8)
    public const ushort RecommendChannelOpcode = 824;       // C824 / ACK824 (slot 12, block 16)
    public const ushort FlagAuraOpcode = 826;               // C826 ONLY (slot 0, block 16, expects_ack = 0)

    // P1-B：签到出勤、推荐公会、历史记录与上下线/聊天回放
    public const ushort AttendanceDetailOpcode = 738;       // C738 / ACK738 (slot 10, block 4)
    public const ushort TodayMemberNoticeOpcode = 307;      // N307 (slot 13, block 8, 1B)
    public const ushort AchieveAttendanceNoticeOpcode = 311; // N311 (slot 3, block 16, NOOP)
    public const ushort RecommendGuildListOpcode = 754;     // C754 / ACK754 (slot 12, block 16)
    public const ushort CargoHistoryOpcode = 262;           // C262 / ACK262 (slot 10, block 4)
    public const ushort MileageHistoryOpcode = 739;         // C739 / ACK739 (slot 11, block 8)
    public const ushort MemberLoginOutNoticeOpcode = 64;    // N64 (slot 8, block 8)
    public const ushort PrevGuildChatNoticeOpcode = 2081;   // N2081 (slot 9, block 16)

    // 实证定长常量
    public const int CargoHistoryEntryBytes = 57;           // 0x39
    public const int MileageHistoryEntryBytes = 48;         // 0x30
    public const int PrevGuildChatEntryBytes = 1040;        // 0x410
    public const int PrevGuildChatMaxEntries = 20;          // 0x14（客户端栈硬上限）
    public const int PrevGuildChatLinkedItemsBytes = 720;   // 3 * 240B

    private static readonly Encoding StrictEncoding = CreateStrictEncoding();
    private static readonly Encoding SafeEncoding = CreateSafeEncoding();

    private static Encoding CreateStrictEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static Encoding CreateSafeEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
    }

    /// <summary>统一对称成功 ACK（1B）：U8(1)。</summary>
    public static byte[] Accepted() => [1];

    /// <summary>统一对称失败 ACK（3B）：U8(0) + U16(error)。</summary>
    public static byte[] Rejected(ushort error = 0)
        => new PacketWriter(3).U8(0).U16(error).Bytes();

    // =========================================================================
    // §2.1 C740 / ACK740 / N140 — 修改职位权限与成员职位变更通知
    // =========================================================================

    /// <summary>
    /// 解码 C740 (CHANGE_GUILD_GRADE, 5B)：U8(grade 2..5) + U32(authorityBitmask)。
    /// </summary>
    public static (byte Grade, uint AuthorityMask) ReadChangeGradeAuthority(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte grade = reader.U8();
        uint mask = reader.U32();
        EnsureZeroTail(ref reader);
        return (grade, mask);
    }

    /// <summary>
    /// ACK 740 成功分支（实证 0x3f74ba0）：仅 1B U8(1)，无额外载荷。
    /// </summary>
    public static byte[] ChangeGradeAuthorityAck(byte grade = 0, uint mask = 0)
    {
        _ = grade;
        _ = mask;
        return [1];
    }

    /// <summary>
    /// N140 (CHANGE_GUILD_MEMBER_GRADE, 实证 0x3fff350, 1B)：U8(newGrade)。
    /// </summary>
    public static byte[] MemberGradeChangedNotice(byte newGrade) => [newGrade];

    // =========================================================================
    // §2.2 C741 / ACK741 — 修改职位名称
    // =========================================================================

    /// <summary>
    /// 解码 C741 (CHANGE_GUILD_GRADE_NAME, 5 + len B)：U8(grade) + U32Len + CP936(newGradeName)。
    /// </summary>
    public static (byte Grade, string Name) ReadChangeGradeName(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte grade = reader.U8();
        string name = DecodeStrict(reader.Block(64), "guild grade name");
        EnsureZeroTail(ref reader);
        return (grade, name);
    }

    /// <summary>
    /// ACK 741 成功分支（实证 0x3f74c00）：仅 1B U8(1)，无额外载荷。
    /// </summary>
    public static byte[] ChangeGradeNameAck() => [1];

    // =========================================================================
    // §2.3 C125 / ACK125 — 公会成员称号/命名
    // =========================================================================

    /// <summary>
    /// 解码 C125 (GUILDMEMBER_NAMING, 8 + len1 + len2 B)：双 U32Len CP936 (targetCharName, memberTitle)。
    /// </summary>
    public static (string TargetCharName, string Title) ReadMemberNaming(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        string targetCharName = DecodeStrict(reader.Block(64), "guild member name");
        string title = DecodeStrict(reader.Block(64), "guild member title");
        EnsureZeroTail(ref reader);
        return (targetCharName, title);
    }

    /// <summary>
    /// ACK 125 成功分支（实证 0x3f5bf10）：仅 1B U8(1)，无额外载荷。
    /// </summary>
    public static byte[] MemberNamingAck() => [1];

    // =========================================================================
    // §2.4 C779 / ACK779 / N60 — 修改公会会标
    // =========================================================================

    /// <summary>
    /// 解码 C779 (CHANGE_GUILD_MARK)：兼容新版 4B U32 ((bgIndex &lt;&lt; 16) | shapeIndex) 与旧版 1B U8(markIdx)。
    /// </summary>
    public static uint ReadChangeMark(ReadOnlySpan<byte> body)
    {
        if (body.Length == 1)
            return body[0];
        if (body.Length < 4)
            throw new ProtocolException("Truncated C779 guild mark payload");

        var reader = new PacketReader(body);
        uint mark32 = reader.U32();
        EnsureZeroTail(ref reader);
        return mark32;
    }

    /// <summary>
    /// ACK 779 成功分支（实证 0x3f74c60）：仅 1B U8(1)，无额外载荷。
    /// </summary>
    public static byte[] ChangeMarkAck() => [1];

    /// <summary>
    /// N60 (GUILD_MARK_CHANGE, 实证 0x4007140, 4B)：U32(guildKey)。
    /// 客户端释放该 guildKey 对应会标缓存贴图并触发重载（需配合 N70 更新会标值）。
    /// </summary>
    public static byte[] MarkChangedNotice(uint guildKey)
        => new PacketWriter(4).U32(guildKey).Bytes();

    // =========================================================================
    // §2.5 C179 / ACK179 / N218 — 公会改名
    // =========================================================================

    /// <summary>
    /// 解码 C179 (CHANGE_GUILD_NAME, 7 + len B)：U16(itemSlot) + U8(invenTabOrFlag) + U32Len + CP936(newGuildName)。
    /// </summary>
    public static (ushort ItemSlot, byte InvenTabOrFlag, string NewGuildName) ReadChangeGuildName(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort itemSlot = reader.U16();
        byte flag = reader.U8();
        string newName = DecodeStrict(reader.Block(64), "new guild name");
        EnsureZeroTail(ref reader);
        return (itemSlot, flag, newName);
    }

    /// <summary>
    /// ACK 179 成功分支（实证 0x3f74cc0）：仅 1B U8(1)，无额外载荷。
    /// </summary>
    public static byte[] ChangeGuildNameAck() => [1];

    /// <summary>
    /// N218 (CHANGE_GUILD_NAME_TO_GUILD_MEMBERS, 实证 0x3fff590, 4 + len B)：
    /// U32(nameByteLen) + CP936(newGuildName)，严格要求 0 &lt; byteLen &lt; 64。
    /// </summary>
    public static byte[] GuildNameChangedNotice(string newName)
    {
        ArgumentNullException.ThrowIfNull(newName);
        byte[] encoded = EncodeStrictLengthPrefixed(newName, maxExclusiveBytes: 64, allowEmpty: false, label: "N218 guild name");
        return new PacketWriter(4 + encoded.Length).Block(encoded).Bytes();
    }

    // =========================================================================
    // §2.6 C824 / ACK824 — 设置推荐频道
    // =========================================================================

    /// <summary>解码 C824 (SET_GUILD_RECOMMAND_CHANNEL, 0B 空包体)。</summary>
    public static void ReadRecommendChannel(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        EnsureZeroTail(ref reader);
    }

    /// <summary>ACK 824 成功分支（实证 0x3f9bcb0）：仅 1B U8(1)。</summary>
    public static byte[] RecommendChannelAck() => [1];

    // =========================================================================
    // §2.7 C826 — 公会旗帜/光环设置（无 ACK！expects_ack = 0）
    // =========================================================================

    /// <summary>
    /// 解码 C826 (SET_GUILD_FLAG_AURA, 8B)：I32(flagItemId / slotAIndex) + I32(auraId / slotBIndex)。
    /// -1 表示卸下/重置。全二进制无 ACK826 注册，服务端严禁回复 ACK826。
    /// </summary>
    public static (int FlagItemId, int AuraId) ReadFlagAura(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        int flagItemId = reader.I32();
        int auraId = reader.I32();
        EnsureZeroTail(ref reader);
        return (flagItemId, auraId);
    }

    // =========================================================================
    // §3.1 C738 / ACK738 / N307 — 今日出勤详情与通知
    // =========================================================================

    /// <summary>解码 C738 (TODAY_GUILD_ATTENDANCE_DETAIL_INFO, 0B 空包体)。</summary>
    public static void ReadAttendanceDetail(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        EnsureZeroTail(ref reader);
    }

    /// <summary>
    /// ACK 738 成功分支（实证 0x3f62d20）：U8(1) + U16(count) + count × (U32Len + CP936 charName, 0 &lt; len &lt; 128)。
    /// </summary>
    public static byte[] AttendanceDetailAck(IReadOnlyList<string> attendedCharNames)
    {
        ArgumentNullException.ThrowIfNull(attendedCharNames);
        var encodedNames = new List<byte[]>(Math.Min(attendedCharNames.Count, ushort.MaxValue));
        foreach (string rawName in attendedCharNames)
        {
            if (encodedNames.Count >= ushort.MaxValue)
                break;
            byte[] encoded = EncodeSafeTruncated(rawName, maxBytes: 127);
            if (encoded.Length > 0)
                encodedNames.Add(encoded);
        }

        int totalBytes = 3;
        foreach (byte[] nameBytes in encodedNames)
            totalBytes += 4 + nameBytes.Length;

        var writer = new PacketWriter(totalBytes)
            .U8(1)
            .U16(checked((ushort)encodedNames.Count));
        foreach (byte[] nameBytes in encodedNames)
            writer.Block(nameBytes);
        return writer.Bytes();
    }

    /// <summary>N307 (TODAY_GUILD_MEMBER, 实证 0x2e1cb70, 1B)：U8(val)。</summary>
    public static byte[] TodayMemberNotice(byte val) => [val];

    // =========================================================================
    // §3.2 C754 / ACK754 — 推荐公会列表
    // =========================================================================

    /// <summary>解码 C754 (REQ_RECOMMEND_GUILD, 0B 空包体)。</summary>
    public static void ReadRecommendGuildList(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        EnsureZeroTail(ref reader);
    }

    /// <summary>
    /// ACK 754 成功分支（实证 0x3f98840）：
    /// U8(1) + U8(count &lt;= 255) + count × [U32(guildKey) + DSTR(guildName, &lt;128) + DSTR(promoteMsg, &lt;128)]。
    /// </summary>
    public static byte[] RecommendGuildListAck(IReadOnlyList<Client110GuildRecommendEntry> guilds)
    {
        ArgumentNullException.ThrowIfNull(guilds);
        int count = Math.Min(guilds.Count, byte.MaxValue);
        var encodedRows = new List<(uint GuildKey, byte[] Name, byte[] Promote)>(count);
        int totalBytes = 2;

        for (int i = 0; i < count; i++)
        {
            var entry = guilds[i];
            if (entry.GuildKey == 0)
                continue;
            byte[] nameBytes = EncodeSafeTruncated(entry.GuildName, maxBytes: 127);
            if (nameBytes.Length == 0)
                continue;
            byte[] promoteBytes = EncodeSafeTruncated(entry.PromoteMessage, maxBytes: 127);
            encodedRows.Add((entry.GuildKey, nameBytes, promoteBytes));
            totalBytes += 4 + 4 + nameBytes.Length + 4 + promoteBytes.Length;
        }

        var writer = new PacketWriter(totalBytes)
            .U8(1)
            .U8(checked((byte)encodedRows.Count));
        foreach (var row in encodedRows)
        {
            writer.U32(row.GuildKey)
                .Block(row.Name)
                .Block(row.Promote);
        }
        return writer.Bytes();
    }

    // =========================================================================
    // §3.3 C262 / ACK262 — 公会仓库存取历史（每条严格 57B / 0x39）
    // =========================================================================

    /// <summary>解码 C262 (GUILD_CARGO_HISTORY, 0B 空包体)。</summary>
    public static void ReadCargoHistory(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        EnsureZeroTail(ref reader);
    }

    /// <summary>
    /// ACK 262 成功分支（实证 0x3f85860）：U8(1) + U32(count) + count × 57B。
    /// 单条布局：
    /// +0x00 U32 unixTimestamp
    /// +0x04 U8  actionType (1=存入, 2=取出)
    /// +0x05 char[30] charName (CP936 NUL 结尾)
    /// +0x23 U32 itemId
    /// +0x27 U32 itemCount
    /// +0x2b Bytes[14] randomOption/sealData
    /// </summary>
    public static byte[] CargoHistoryAck(IReadOnlyList<Client110GuildCargoHistoryEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = rows.Count;
        var writer = new PacketWriter(checked(5 + CargoHistoryEntryBytes * count))
            .U8(1)
            .U32(checked((uint)count));

        Span<byte> entry = stackalloc byte[CargoHistoryEntryBytes];
        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            entry.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x00, 4), row.UnixTimestamp);
            entry[0x04] = row.ActionType;
            WriteFixedNullTerminatedCp936(entry.Slice(0x05, 30), row.CharName);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x23, 4), row.ItemId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x27, 4), row.ItemCount);
            if (row.RandomOption is { Length: > 0 } seal)
            {
                int copyLen = Math.Min(seal.Length, 14);
                seal.AsSpan(0, copyLen).CopyTo(entry.Slice(0x2b, copyLen));
            }
            writer.Raw(entry);
        }

        return writer.Bytes();
    }

    // =========================================================================
    // §3.4 C739 / ACK739 — 公会贡献/里程碑历史（每条严格 48B / 0x30）
    // =========================================================================

    /// <summary>解码 C739 (REQ_GUILD_MILEAGE_HISTORY, 0B 空包体)。</summary>
    public static void ReadMileageHistory(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        EnsureZeroTail(ref reader);
    }

    /// <summary>
    /// ACK 739 成功分支（实证 0x3f97f00）：U8(1) + U32(count) + count × 48B。
    /// 单条布局：
    /// +0x00 U32 unixTimestamp
    /// +0x04 char[30] charName (CP936 NUL 结尾)
    /// +0x22 I8  historyType
    /// +0x23 U8  pad (0)
    /// +0x24 U32 contentIndex
    /// +0x28 U32 mileageAmount
    /// +0x2c U8  flag
    /// +0x2d Bytes[3] tailPad (0)
    /// </summary>
    public static byte[] MileageHistoryAck(IReadOnlyList<Client110GuildMileageHistoryEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = rows.Count;
        var writer = new PacketWriter(checked(5 + MileageHistoryEntryBytes * count))
            .U8(1)
            .U32(checked((uint)count));

        Span<byte> entry = stackalloc byte[MileageHistoryEntryBytes];
        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            entry.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x00, 4), row.UnixTimestamp);
            WriteFixedNullTerminatedCp936(entry.Slice(0x04, 30), row.CharName);
            entry[0x22] = unchecked((byte)row.HistoryType);
            entry[0x23] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x24, 4), row.ContentIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x28, 4), row.MileageAmount);
            entry[0x2c] = row.Flag;
            // +0x2d..+0x2f 已清零
            writer.Raw(entry);
        }

        return writer.Bytes();
    }

    // =========================================================================
    // §3.5 N64 — 公会成员上线/下线通知
    // =========================================================================

    /// <summary>
    /// N64 (GUILD_MEMBER_LOGIN_OUT, 实证 0x40072f0, 8 + nameByteLen B)：
    /// +0 U8 isLogin (0=下线, 1=上线)
    /// +1 U8 channelNo
    /// +2 U8 memberSubState
    /// +3 U8 serverId
    /// +4 U32 nameByteLen (0 &lt; byteLen &lt; 32)
    /// +8 CP936 charName (无 NUL)
    /// </summary>
    public static byte[] MemberLoginOutNotice(
        bool isLogin,
        string charName,
        byte channelNo = 0,
        byte serverId = 1,
        byte memberSubState = 0)
    {
        ArgumentNullException.ThrowIfNull(charName);
        byte[] nameBytes = EncodeSafeTruncated(charName, maxBytes: 31);
        if (nameBytes.Length == 0)
            throw new ProtocolException("N64 guild member name cannot be empty");

        return new PacketWriter(8 + nameBytes.Length)
            .U8(isLogin ? (byte)1 : (byte)0)
            .U8(channelNo)
            .U8(memberSubState)
            .U8(serverId)
            .Block(nameBytes)
            .Bytes();
    }

    // =========================================================================
    // §3.6 N2081 — 进城历史公会聊天回放（硬上限 <= 20 条，每条严格 1040B）
    // =========================================================================

    /// <summary>
    /// N2081 (PREV_GUILD_CHAT, 实证 0x3fe2b40)：I8(count, 0..20) + count × 1040B (0x410)。
    /// 客户端栈槽位硬上限 20 条，超出时自动截断保留最新 20 条，严防栈溢出。
    /// 单条布局：
    /// +0x00  char[17]   prefixOrServerStr (CP936 NUL 结尾)
    /// +0x11  char[30]   senderName (CP936 NUL 结尾)
    /// +0x2f  U8         gradeOrColorType
    /// +0x30  U32        reserved (0)
    /// +0x34  U32        extraParam
    /// +0x38  U8         flag
    /// +0x39  U8         pad (0)
    /// +0x3a  char[256]  message (CP936 NUL 结尾)
    /// +0x13a U8         linkedItemCount
    /// +0x13b Bytes[720] linkedItems[3] (3 × 240B)
    /// +0x40b U8         pad (0)
    /// +0x40c U32        unixTimestamp
    /// </summary>
    public static byte[] PrevGuildChatNotice(IReadOnlyList<Client110GuildChatHistoryEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int start = rows.Count > PrevGuildChatMaxEntries ? rows.Count - PrevGuildChatMaxEntries : 0;
        int count = rows.Count - start;

        var writer = new PacketWriter(checked(1 + PrevGuildChatEntryBytes * count))
            .U8(checked((byte)count));

        byte[] entryBuffer = new byte[PrevGuildChatEntryBytes];
        Span<byte> entry = entryBuffer;
        for (int i = start; i < rows.Count; i++)
        {
            var row = rows[i];
            entry.Clear();
            WriteFixedNullTerminatedCp936(entry.Slice(0x00, 17), row.PrefixOrServer);
            WriteFixedNullTerminatedCp936(entry.Slice(0x11, 30), row.SenderName);
            entry[0x2f] = row.GradeOrColorType;
            // +0x30..+0x33 reserved = 0
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x34, 4), row.ExtraParam);
            entry[0x38] = row.Flag;
            entry[0x39] = 0;
            WriteFixedNullTerminatedCp936(entry.Slice(0x3a, 256), row.Message);
            entry[0x13a] = row.LinkedItemCount;
            if (row.LinkedItems is { Length: > 0 } links)
            {
                int copyLen = Math.Min(links.Length, PrevGuildChatLinkedItemsBytes);
                links.AsSpan(0, copyLen).CopyTo(entry.Slice(0x13b, copyLen));
            }
            entry[0x40b] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x40c, 4), row.UnixTimestamp);
            writer.Raw(entry);
        }

        return writer.Bytes();
    }

    // =========================================================================
    // 内部编解码辅助
    // =========================================================================

    private static string DecodeStrict(ReadOnlySpan<byte> bytes, string label)
    {
        string text;
        try
        {
            text = StrictEncoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new ProtocolException($"Invalid CP936 encoding for {label}");
        }

        if (text.Any(c => char.IsControl(c) || c == '\uFFFD'))
            throw new ProtocolException($"Invalid control characters in {label}");
        return text;
    }

    private static byte[] EncodeStrictLengthPrefixed(string value, int maxExclusiveBytes, bool allowEmpty, string label)
    {
        if (value.Any(c => char.IsControl(c) || c == '\uFFFD'))
            throw new ProtocolException($"Invalid control characters in {label}");

        byte[] encoded;
        try
        {
            encoded = StrictEncoding.GetBytes(value);
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException($"Cannot encode {label} as CP936");
        }

        if ((!allowEmpty && encoded.Length == 0) || encoded.Length >= maxExclusiveBytes)
            throw new ProtocolException($"{label} length {encoded.Length} exceeds valid range (1..{maxExclusiveBytes - 1})");
        return encoded;
    }

    /// <summary>
    /// 按字符边界安全编码并截断为不超过 maxBytes 的 CP936 字节数组，避免劈裂多字节汉字。
    /// </summary>
    private static byte[] EncodeSafeTruncated(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || maxBytes <= 0)
            return [];

        byte[] full = SafeEncoding.GetBytes(value);
        if (full.Length <= maxBytes)
            return full;

        var result = new List<byte>(maxBytes);
        Span<byte> charBuf = stackalloc byte[8];
        int i = 0;
        while (i < value.Length)
        {
            int charLen = char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
            int written = SafeEncoding.GetBytes(value.AsSpan(i, charLen), charBuf);
            if (result.Count + written > maxBytes)
                break;
            for (int j = 0; j < written; j++)
                result.Add(charBuf[j]);
            i += charLen;
        }
        return result.ToArray();
    }

    private static void WriteFixedNullTerminatedCp936(Span<byte> destination, string? value)
    {
        if (destination.Length <= 1 || string.IsNullOrEmpty(value))
            return;
        byte[] encoded = EncodeSafeTruncated(value, destination.Length - 1);
        encoded.CopyTo(destination);
        destination[encoded.Length] = 0;
    }

    private static void EnsureZeroTail(ref PacketReader reader)
    {
        if (reader.Remaining == 0)
            return;
        ReadOnlySpan<byte> tail = reader.Raw(reader.Remaining);
        for (int i = 0; i < tail.Length; i++)
        {
            if (tail[i] != 0)
                throw new ProtocolException("Unexpected non-zero trailing payload");
        }
    }
}

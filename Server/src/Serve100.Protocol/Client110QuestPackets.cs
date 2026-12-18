using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110QuestTriggerRequest(
    ushort QuestId,
    uint Trigger,
    byte Increment,
    bool HasIncrement)
{
    // Native 0x3ebc530 passes 0 or 0xFFFFFFFF when no explicit trigger discriminator is active.
    public bool HasExplicitTrigger => Trigger is not (0 or uint.MaxValue);
}

public readonly record struct Client110QuestSkipByButtonRequest(uint GroupId, uint StartQuestId, uint EndQuestId);

/// <summary>
/// Native 110CN quest protocol layouts verified against unpacked 110CN DNF.exe producers and consumers.
/// Covers C33 (9B/10B), NOTI 561 (3 active lists), and NOTI 342 (sparse U32 cleared IDs up to 40000).
/// </summary>
public static class Client110QuestPackets
{
    public const ushort AvailableQuestsOpcode = 21; // Native 0x3fcb330 (registered at 0x3ff91d4)
    public const ushort TriggerOpcode = 33;
    public const ushort OpenHiddenQuestOpcode = 876;
    public const ushort OpenHiddenQuestNoticeOpcode = 810;
    public const int OpenHiddenQuestBytes = 28;
    public const ushort QuestSkipByButtonOpcode = 1726; // Native C1726 0x3c38e50 / ACK1726 0x3c2b7b0
    public const int QuestSkipByButtonBytes = 12;

    public static Client110QuestSkipByButtonRequest ReadQuestSkipByButton(ReadOnlySpan<byte> body)
    {
        if (body.Length != QuestSkipByButtonBytes
            && (body.Length != 16 || body[QuestSkipByButtonBytes..].IndexOfAnyExcept((byte)0) >= 0))
            throw new ProtocolException("110CN quest skip button request boundary mismatch");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]));
    }

    // Native ACK 1726 consumer (0x3c2b7b0): dl != 0 returns immediately (1B [1]);
    // dl == 0 reads U16 error (3B [0, err]); err == 0x155 displays native toast.
    public static byte[] QuestSkipByButtonAck(bool accepted, ushort error = 0x0155)
        => accepted ? [1] : new PacketWriter(3).U8(0).U16(error == 0 ? (ushort)0x0155 : error).Bytes();

    public static uint ReadOpenHiddenQuest(ReadOnlySpan<byte> body)
    {
        if (body.Length != OpenHiddenQuestBytes
            && (body.Length != 32 || body[OpenHiddenQuestBytes..].IndexOfAnyExcept((byte)0) >= 0))
            throw new ProtocolException("110CN hidden quest request boundary mismatch");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    public static byte[] OpenHiddenQuestAck(uint questId, bool accepted, ushort error = 0)
    {
        byte[] payload = new PacketWriter(4).U32(questId).Bytes();
        return accepted ? Client110LegionPreBakalPackets.WrapClass1AckSuccess(payload)
            : Client110LegionPreBakalPackets.WrapClass1AckFailure(error == 0 ? (ushort)18 : error, payload);
    }

    public static byte[] HiddenQuestOpened(uint questId) => new PacketWriter(8).U32(1).U32(questId).Bytes();
    public const ushort ClearedQuestsOpcode = 342; // Native 0x3fd1a50 (registered at 0x3ff9e5a)
    public const ushort ActiveQuestsOpcode = 561;  // Native 0x3fcb9a0 (registered at 0x3ff9fb3)
    public const ushort GrowthGuideAcceptNoticeOpcode = 2437; // Native 0x3fcbd80 (ENUM_NOTIPACKET_ACCEPT_GROWTH_GUIDE_QUEST)
    public const int MaxClearedQuestId = 40000;    // Native 0x9C40 flag array upper bound

    /// <summary>
    /// 110 级 7 大版本主线终章任务 ID（贵族机要/寂静城、机械七战神、伊斯大陆、机械崛起/巴卡尔、次元回廊、神界晴烟、幽暗岛）。
    /// 不再向 N342 伪造注入这些主线终章，避免客户端误判主线已清造成任务栏与外传前后端分裂；
    /// 改为通过真实主线推进、「完成过去任务」或 GM 主线章节定位写入真实 Cleared。
    /// </summary>
    public static readonly uint[] Client110MainlineEndpointQuestIds =
    [
        13488u, // Lv.109 贵族机要/寂静城主线终章
        13734u, // Lv.110 机械七战神实验室主线终章
        13763u, // Lv.110 失落之地：伊斯大陆主线终章
        21019u, // Lv.110 机械崛起：开战 & 巴卡尔攻坚战主线终章
        21092u, // Lv.110 大魔法师的次元回廊主线终章
        21237u, // Lv.110 神界：晴烟 / 白云溪谷 / 索利达里斯主线终章
        21284u  // Lv.110 幽暗岛主线终章
    ];

    /// <summary>
    /// Existing 110CN special-channel / raid / town-phase prerequisite quests that must NEVER be
    /// synthesized into N342 (even through TownUnlockQuestIdsResolver with a partial catalog).
    /// </summary>
    public static readonly uint[] ProtectedSpecialChannelQuestIds =
    [
        2903u,  // ch32 卢克攻坚战
        6352u,  // ch54 魔界大战（含城镇相位开关）
        8672u,  // ch45 超时空漩涡
        8718u,  // 云上未央 2/5（司南入场前置）
        8721u,  // ch69 云上未央 5/5
        8751u,  // ch75 永恒大陆
        8935u,  // ch50 普雷
        12167u, // ch63 洞察之眼
        12312u, // ch67/68 希洛克（含城镇相位开关）
        12361u, // ch72 流放者山脉（含剧情 NPC 开关）
        12392u, // ch73 黑鸦之境
        12422u, // ch76/78 奥兹玛（含剧情 NPC 开关）
        12829u, // ch23/25 安徒恩攻坚战
        21245u  // ch88 代号：盖波加
    ];

    /// <summary>
    /// Native 110CN PVF etc/enterablespecialchannel.cos required quest IDs that have been removed
    /// from the 110CN quest catalog (no .qst definition exists, so players can never accept or clear them).
    /// All existing quests (including Weiyang 8718/8721, raids, semi-raids, Eternal Continent 8751,
    /// GaeBolg 21245, and Lv.110 mainlines) are intentionally excluded so N342 strictly reflects real
    /// character progression and never contradicts N21 / blocks native C31 acceptance.
    /// </summary>
    public static readonly uint[] SpecialChannelUnlockQuestIds =
    [
        21268u  // ch87 未知之森（110CN PVF 已下架该任务定义，无真实任务可接）
    ];

    public const int TriggerBaseBytes = 9;
    public const int TriggerIncrementBytes = 10;
    public const int QuestionAnswerBytes = 9;

    // Native 0x3ebc5a4..0x3ebc5bf: ((trigger - 0x10) & 0xFFFFFFCF) == 0 && trigger != 0x30.
    public static bool IsIncrementTrigger(uint trigger) => trigger is 0x10 or 0x20 or 0x40;

    // Helper for Client110PacketCodec.TrimKnownC2SPadding (C33 uses Skipjack slot 5, BlockSize = 8).
    public static int? TryTriggerRequestLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < TriggerBaseBytes || BinaryPrimitives.ReadUInt16LittleEndian(body) != TriggerOpcode)
            return null;

        uint trigger = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
        if (IsIncrementTrigger(trigger))
            return body.Length >= TriggerIncrementBytes && body[9] == 0 ? TriggerIncrementBytes : null;

        // trigger == 0 may carry either a 9B ordinary trigger (body[8] == 0) or a 9B question answer (body[8] == answer).
        // Any other non-increment trigger writes a zero tail byte at offset 8 (0x3ebc5ce).
        if (trigger != 0 && body[8] != 0)
            return null;

        return TriggerBaseBytes;
    }

    // Native C33 trigger producer (0x3ebc530):
    // U16(33) + U16(questId) + U32(trigger) + [trigger in {0x10,0x20,0x40} ? U8(increment)] + U8(0).
    public static Client110QuestTriggerRequest ReadTriggerRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (TriggerBaseBytes or TriggerIncrementBytes)
            || BinaryPrimitives.ReadUInt16LittleEndian(body) != TriggerOpcode)
            throw new ProtocolException("110CN quest trigger boundary mismatch");

        ushort questId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2));
        uint trigger = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
        if (IsIncrementTrigger(trigger))
        {
            if (body.Length != TriggerIncrementBytes)
                throw new ProtocolException("110CN increment quest trigger requires 10 bytes");
            if (body[9] != 0)
                throw new ProtocolException("110CN quest trigger tail must be zero");
            return new Client110QuestTriggerRequest(questId, trigger, body[8], HasIncrement: true);
        }

        if (body.Length != TriggerBaseBytes)
            throw new ProtocolException("110CN ordinary quest trigger requires 9 bytes");
        if (body[8] != 0)
            throw new ProtocolException("110CN quest trigger tail must be zero");
        return new Client110QuestTriggerRequest(questId, trigger, 0, HasIncrement: false);
    }

    // Native C33 question answer producer (0x3c5ef20): U16(33) + U16(questId) + U32(0) + U8(answer) = 9B.
    public static LocalQuestAnswerDto ReadQuestionAnswer(ReadOnlySpan<byte> body)
    {
        if (body.Length != QuestionAnswerBytes
            || BinaryPrimitives.ReadUInt16LittleEndian(body) != TriggerOpcode
            || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)) != 0)
            throw new ProtocolException("110CN quest question answer boundary mismatch");

        ushort questId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2));
        return new LocalQuestAnswerDto(questId, body[8]);
    }

    // Native NOTI 561 consumer (0x3fcb9a0): three consecutive active quest lists.
    // Group 1 & Group 2 populate QuestMgr (0x3c2c820); Group 3 populates BOTH GrowthGuideManager (0x3e0f80) and QuestMgr (0x3c2c820).
    // Ordinary single-list callers populate group 1 and append U32(0) + U32(0) for groups 2 and 3.
    public static byte[] ActiveQuests(IReadOnlyList<(ushort QuestId, uint Remaining)> active)
        => ActiveQuests(active, Array.Empty<(ushort QuestId, uint Remaining)>(), Array.Empty<(ushort QuestId, uint Remaining)>());

    public static byte[] ActiveQuests(
        IReadOnlyList<(ushort QuestId, uint Remaining)> primary,
        IReadOnlyList<(ushort QuestId, uint Remaining)> secondary,
        IReadOnlyList<(ushort QuestId, uint Remaining)> growthGuide)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(secondary);
        ArgumentNullException.ThrowIfNull(growthGuide);

        var orderedPrimary = ValidateAndOrderActiveGroup(primary);
        var orderedSecondary = ValidateAndOrderActiveGroup(secondary);
        var orderedGrowthGuide = ValidateAndOrderActiveGroup(growthGuide);

        int totalBytes = 12 + (orderedPrimary.Length + orderedSecondary.Length + orderedGrowthGuide.Length) * 6;
        var writer = new PacketWriter(totalBytes);
        WriteActiveGroup(writer, orderedPrimary);
        WriteActiveGroup(writer, orderedSecondary);
        WriteActiveGroup(writer, orderedGrowthGuide);
        return writer.Bytes();
    }

    // Native NOTI 2437 consumer (0x3fcbd80, ENUM_NOTIPACKET_ACCEPT_GROWTH_GUIDE_QUEST):
    // U32(count) + count * (U16(questId) + U32(remaining)).
    // Registers each entry into GrowthGuideManager (0x3e0f80) + QuestMgr (0x3c2c820), then triggers
    // QuestMgr::0x3c56160(0xe) and 0x3c56160(0x20) so the client scans worn/system state and reports C33.
    public static byte[] GrowthGuideAccepted(IReadOnlyList<(ushort QuestId, uint Remaining)> quests)
    {
        ArgumentNullException.ThrowIfNull(quests);
        var ordered = ValidateAndOrderActiveGroup(quests);
        var writer = new PacketWriter(4 + ordered.Length * 6);
        WriteActiveGroup(writer, ordered);
        return writer.Bytes();
    }

    // Native NOTI 21 consumer (0x3fcb330, registered at 0x3ff91d4): U32(protoLen) + protobuf(field1=21, field2=level, field4=repeated questId).
    public static byte[] AvailableQuests(byte level, IReadOnlyList<ushort> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (level == 0 || ids.Count > MaxClearedQuestId)
            throw new ProtocolException("Invalid 110CN available quest projection");

        var seen = new HashSet<ushort>(ids.Count);
        var ordered = new ushort[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            ushort id = ids[i];
            if (id == 0 || id >= MaxClearedQuestId || !seen.Add(id))
                throw new ProtocolException("Invalid or duplicate 110CN available quest ID");
            ordered[i] = id;
        }
        Array.Sort(ordered);

        var proto = new LocalGameplayProto().UInt(1, AvailableQuestsOpcode).UInt(2, level);
        for (int i = 0; i < ordered.Length; i++)
            proto.UInt(4, ordered[i]);
        byte[] body = proto.Bytes();
        return new PacketWriter(body.Length + 4).U32((uint)body.Length).Raw(body).Bytes();
    }

    // Native NOTI 342 consumer (0x3fd1a50): sparse U32(count) + count * U32(questId), IDs strictly below 40000 (0x9C40).
    public static byte[] ClearedQuests(IReadOnlyList<uint> clearedIds)
    {
        ArgumentNullException.ThrowIfNull(clearedIds);
        if (clearedIds.Count > MaxClearedQuestId)
            throw new ProtocolException("110CN cleared quest count exceeds native bounds");

        var seen = new HashSet<uint>(clearedIds.Count);
        var ordered = new uint[clearedIds.Count];
        for (int i = 0; i < clearedIds.Count; i++)
        {
            uint id = clearedIds[i];
            if (id == 0 || id >= MaxClearedQuestId || !seen.Add(id))
                throw new ProtocolException("Invalid or duplicate 110CN cleared quest ID");
            ordered[i] = id;
        }
        Array.Sort(ordered);

        var writer = new PacketWriter(4 + ordered.Length * 4).U32((uint)ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
            writer.U32(ordered[i]);
        return writer.Bytes();
    }

    private static (ushort QuestId, uint Remaining)[] ValidateAndOrderActiveGroup(
        IReadOnlyList<(ushort QuestId, uint Remaining)> group)
    {
        if (group.Count == 0)
            return [];
        if (group.Count > MaxClearedQuestId)
            throw new ProtocolException("110CN active quest list exceeds native bounds");

        var seen = new HashSet<ushort>(group.Count);
        var ordered = new (ushort QuestId, uint Remaining)[group.Count];
        for (int i = 0; i < group.Count; i++)
        {
            var entry = group[i];
            if (entry.QuestId == 0 || entry.QuestId >= MaxClearedQuestId || !seen.Add(entry.QuestId))
                throw new ProtocolException("Invalid or duplicate 110CN active quest ID");
            ordered[i] = entry;
        }
        Array.Sort(ordered, static (a, b) => a.QuestId.CompareTo(b.QuestId));
        return ordered;
    }

    private static void WriteActiveGroup(PacketWriter writer, (ushort QuestId, uint Remaining)[] group)
    {
        writer.U32((uint)group.Length);
        for (int i = 0; i < group.Length; i++)
            writer.U16(group[i].QuestId).U32(group[i].Remaining);
    }
}

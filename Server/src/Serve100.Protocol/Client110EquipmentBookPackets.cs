using System.Collections.Immutable;

namespace Serve100.Protocol;

// ======================== 110CN 装备之力魔法书：请求模型 ========================

public sealed record Client110SeonUpgradeRequest(byte TargetList, ushort TargetSlot);

public sealed record Client110CarvingRequest(
    byte CarvingType,
    ushort SourceSlot,
    uint SourceItemId,
    ushort TargetSlot,
    uint TargetItemId,
    byte KeepFlag0,
    byte KeepFlag1,
    byte KeepFlag2,
    int CostType,
    byte SourceList,
    byte TargetList,
    int PortableTemplateId);

public sealed record Client110FusionRequest(
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte MaterialList,
    int ExtraParam,
    byte IsMistGearFlag);

public sealed record Client110SeparationRequest(
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    byte IsMistGearFlag);

public sealed record Client110FusionRerollRequest(
    ushort TargetSlot,
    byte TargetList,
    byte Mode,
    ushort MaterialSlot);

public sealed record Client110BakalWeaponCraftRequest(
    ushort WeaponSlot0,
    ushort WeaponSlot1,
    ushort WeaponSlot2,
    ushort MaterialSlot0,
    ushort MaterialSlot1,
    ushort MaterialSlot2,
    ushort SelectedTargetIndex);

public sealed record Client110BakalWeaponOptionChangeRequest(
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    byte OptionIndex,
    byte NewOptionId);

public sealed record Client110BakalWeaponFlameRollRequest(
    byte TargetList,
    ushort WeaponSlot,
    ushort CubeSlot);

public sealed record Client110BakalWeaponFlameApplyRequest(
    ushort TargetSlot,
    uint TargetItemId,
    byte ApplyNewOption);

public sealed record Client110BakalWeaponAutoRollRequest(
    byte SubType,
    byte Kind,
    ushort WeaponSlot,
    byte WeaponList,
    ushort CubeSlot,
    ImmutableArray<uint> TargetOptionIds);

/// <summary>
/// 110CN「装备之力魔法书」新增与升级协议编解码（全部经脱壳 110CN DNF.exe 实证）：
/// - C1721 (0x6B9, 26B, BS=8)  铭刻 &amp; 融合升级(贴膜升神) -> ACK 9B / 3B
/// - C1738 (0x6CA, 19B, BS=16) 110CN 融合 &amp; 星辰赋予 -> ACK 9B / 4B(!)
/// - C1739 (0x6CB, 8B,  BS=16) 110CN 分离 &amp; 星辰提炼 -> ACK 15B / 4B(!)
/// - C1740 (0x6CC, 6B,  BS=16) 110CN 融合属性变更 -> ACK 1B / 3B
/// - C1903 (0x76F, 335B, BS=8) 巴卡尔武器龙焰自动连洗 -> ACK 7B / 9B(!)
/// - C2074 (0x81A, 27B 含13B头, BS=16) 巴卡尔武器制作 -> ACK 9B / 3B
/// - C2075 (0x81B, 22B 含13B头, BS=16) 巴卡尔武器第1/2词条变更 -> ACK 1B / 3B
/// - C2091 (0x82B, 19B 含13B头, BS=8)  巴卡尔武器龙焰洗练 -> ACK 8B / 3B
/// - C2092 (0x82C, 20B 含13B头, BS=8)  巴卡尔武器龙焰保留/应用 -> ACK 1B / 3B
/// - C2134 (0x856, 16B 含13B头, BS=8)  105史诗升神→110仙界 -> ACK 7B / 3B
/// </summary>
public static class Client110EquipmentBookPackets
{
    public const ushort CarvingOpcode = 1721;
    public const ushort FusionOpcode = 1738;
    public const ushort SeparationOpcode = 1739;
    public const ushort FusionRerollOpcode = 1740;
    public const ushort BakalAutoRollOpcode = 1903;
    public const ushort BakalWeaponCraftOpcode = 2074;
    public const ushort BakalWeaponOptionChangeOpcode = 2075;
    public const ushort BakalWeaponFlameRollOpcode = 2091;
    public const ushort BakalWeaponFlameApplyOpcode = 2092;
    public const ushort SeonUpgradeOpcode = 2134;

    public const int CarvingRequestBytes = 26;
    public const int FusionRequestBytes = 19;
    public const int SeparationRequestBytes = 8;
    public const int FusionRerollRequestBytes = 6;
    public const int BakalAutoRollRequestBytes = 335;
    public const int BakalWeaponCraftRequestBytes = 27;
    public const int BakalWeaponOptionChangeRequestBytes = 22;
    public const int BakalWeaponFlameRollRequestBytes = 19;
    public const int BakalWeaponFlameApplyRequestBytes = 20;
    public const int SeonUpgradeRequestBytes = 16;

    // ---------------- C1721: 铭刻 & 融合升级 (0x1406B3500 / 0x14093A7E6 / ACK 0x143F7F3D0) ----------------

    public static Client110CarvingRequest ReadCarving110(ReadOnlySpan<byte> body)
    {
        if (body.Length < CarvingRequestBytes)
            throw new ProtocolException($"110CN C1721 carving request requires {CarvingRequestBytes} bytes");
        var r = new PacketReader(body);
        byte carvingType = r.U8();
        ushort srcSlot = r.U16();
        uint srcId = r.U32();
        ushort dstSlot = r.U16();
        uint dstId = r.U32();
        byte keep0 = r.U8();
        byte keep1 = r.U8();
        byte keep2 = r.U8();
        int costType = r.I32();
        byte srcList = r.U8();
        byte dstList = r.U8();
        int portableTid = r.I32();
        ConsumeZeroPadding(ref r, maxPadding: 7, "110CN C1721 carving");
        return new Client110CarvingRequest(carvingType, srcSlot, srcId, dstSlot, dstId, keep0, keep1, keep2, costType, srcList, dstList, portableTid);
    }

    public static byte[] CarvingAccepted9(byte carvingType, ushort slot, uint newItemId, byte list)
        => new PacketWriter(9).U8(1).U8(carvingType).U16(slot).U32(newItemId).U8(list).Bytes();

    // ---------------- C1738: 融合 & 星辰赋予 (0x141AEC640 / ACK 0x141AE6770) ----------------

    public static Client110FusionRequest ReadFusion110(ReadOnlySpan<byte> body)
    {
        if (body.Length < FusionRequestBytes)
            throw new ProtocolException($"110CN C1738 fusion request requires {FusionRequestBytes} bytes");
        var r = new PacketReader(body);
        ushort tgtSlot = r.U16();
        uint tgtId = r.U32();
        byte tgtList = r.U8();
        ushort matSlot = r.U16();
        uint matId = r.U32();
        byte matList = r.U8();
        int extraParam = r.I32();
        byte isMistGear = r.U8();
        ConsumeZeroPadding(ref r, maxPadding: 15, "110CN C1738 fusion");
        return new Client110FusionRequest(tgtSlot, tgtId, tgtList, matSlot, matId, matList, extraParam, isMistGear);
    }

    public static byte[] FusionAccepted9(ushort targetSlot, uint targetItemId, byte targetList, byte isMistGearFlag)
        => new PacketWriter(9).U8(1).U16(targetSlot).U32(targetItemId).U8(targetList).U8(isMistGearFlag).Bytes();

    // 110CN 0x141AE69D9 失败分支固定额外读取 1B isMistGearFlag -> 严格 4B！
    public static byte[] FusionRejected4(ushort errorCode, byte isMistGearFlag)
        => new PacketWriter(4).U8(0).U16(errorCode).U8(isMistGearFlag).Bytes();

    // ---------------- C1739: 分离 & 星辰提炼 (0x141AEC720 / ACK 0x141AE6B60) ----------------

    public static Client110SeparationRequest ReadSeparation110(ReadOnlySpan<byte> body)
    {
        if (body.Length < SeparationRequestBytes)
            throw new ProtocolException($"110CN C1739 separation request requires {SeparationRequestBytes} bytes");
        var r = new PacketReader(body);
        ushort tgtSlot = r.U16();
        uint tgtId = r.U32();
        byte tgtList = r.U8();
        byte isMistGear = r.U8();
        ConsumeZeroPadding(ref r, maxPadding: 15, "110CN C1739 separation");
        return new Client110SeparationRequest(tgtSlot, tgtId, tgtList, isMistGear);
    }

    public static byte[] SeparationAccepted15(
        ushort targetSlot, uint targetItemId, byte targetList,
        ushort returnSlot, uint returnItemId, byte isMistGearFlag)
        => new PacketWriter(15)
            .U8(1).U16(targetSlot).U32(targetItemId).U8(targetList)
            .U16(returnSlot).U32(returnItemId).U8(isMistGearFlag)
            .Bytes();

    // 110CN 0x141AE6DBA 失败分支固定额外读取 1B isMistGearFlag -> 严格 4B！
    public static byte[] SeparationRejected4(ushort errorCode, byte isMistGearFlag)
        => new PacketWriter(4).U8(0).U16(errorCode).U8(isMistGearFlag).Bytes();

    // ---------------- C1740: 老融合属性变更 (0x141AEC5B0 / ACK 0x141AE6510) ----------------

    public static Client110FusionRerollRequest ReadFusionReroll110(ReadOnlySpan<byte> body)
    {
        if (body.Length < FusionRerollRequestBytes)
            throw new ProtocolException($"110CN C1740 fusion reroll request requires {FusionRerollRequestBytes} bytes");
        var r = new PacketReader(body);
        ushort tgtSlot = r.U16();
        byte tgtList = r.U8();
        byte mode = r.U8();
        ushort matSlot = r.U16();
        ConsumeZeroPadding(ref r, maxPadding: 15, "110CN C1740 fusion reroll");
        return new Client110FusionRerollRequest(tgtSlot, tgtList, mode, matSlot);
    }

    public static byte[] FusionRerollAccepted1() => [1];

    // ---------------- C2134: 105→110 仙界装备升神 (0x1413F2A30 / ACK 0x1413E9C00) ----------------

    public static Client110SeonUpgradeRequest ReadSeonUpgrade110(ReadOnlySpan<byte> body)
    {
        if (body.Length < SeonUpgradeRequestBytes)
            throw new ProtocolException($"110CN C2134 seon upgrade request requires {SeonUpgradeRequestBytes} bytes");
        var r = new PacketReader(body);
        r.Raw(13); // 13B 透明头
        byte list = r.U8();
        ushort slot = r.U16();
        ConsumeZeroPadding(ref r, maxPadding: 7, "110CN C2134 seon upgrade");
        return new Client110SeonUpgradeRequest(list, slot);
    }

    public static byte[] SeonUpgradeAccepted7(ushort slot, uint newItemId)
        => new PacketWriter(7).U8(1).U16(slot).U32(newItemId).Bytes();

    // ---------------- C2074: 巴卡尔武器制作 (0x140AE73FD / ACK 0x143F6FE30) ----------------

    public static Client110BakalWeaponCraftRequest ReadBakalWeaponCraft110(ReadOnlySpan<byte> body)
    {
        if (body.Length < BakalWeaponCraftRequestBytes)
            throw new ProtocolException($"110CN C2074 bakal weapon craft request requires {BakalWeaponCraftRequestBytes} bytes");
        var r = new PacketReader(body);
        r.Raw(13); // 13B 透明头
        ushort w0 = r.U16();
        ushort w1 = r.U16();
        ushort w2 = r.U16();
        ushort m0 = r.U16();
        ushort m1 = r.U16();
        ushort m2 = r.U16();
        ushort targetIdx = r.U16();
        ConsumeZeroPadding(ref r, maxPadding: 15, "110CN C2074 bakal weapon craft");
        return new Client110BakalWeaponCraftRequest(w0, w1, w2, m0, m1, m2, targetIdx);
    }

    public static byte[] BakalWeaponCraftAccepted9(ushort slot, uint itemId, ushort extra = 0)
        => new PacketWriter(9).U8(1).U16(slot).U32(itemId).U16(extra).Bytes();

    // ---------------- C2075: 巴卡尔武器第 1/2 条属性变更 (0x140AE6366 / ACK 0x143F6FA40) ----------------

    public static Client110BakalWeaponOptionChangeRequest ReadBakalWeaponOptionChange110(ReadOnlySpan<byte> body)
    {
        if (body.Length < BakalWeaponOptionChangeRequestBytes)
            throw new ProtocolException($"110CN C2075 bakal option change request requires {BakalWeaponOptionChangeRequestBytes} bytes");
        var r = new PacketReader(body);
        r.Raw(13); // 13B 透明头
        ushort slot = r.U16();
        uint itemId = r.U32();
        byte list = r.U8();
        byte optIdx = r.U8();
        byte newOptId = r.U8();
        ConsumeZeroPadding(ref r, maxPadding: 15, "110CN C2075 bakal option change");
        return new Client110BakalWeaponOptionChangeRequest(slot, itemId, list, optIdx, newOptId);
    }

    public static byte[] BakalWeaponOptionChangeAccepted1() => [1];

    // ---------------- C2091: 巴卡尔武器龙焰洗练 (0x145257E65 / ACK 0x143F702A0) ----------------

    public static Client110BakalWeaponFlameRollRequest ReadBakalWeaponFlameRoll110(ReadOnlySpan<byte> body)
    {
        if (body.Length < BakalWeaponFlameRollRequestBytes)
            throw new ProtocolException($"110CN C2091 bakal flame roll request requires {BakalWeaponFlameRollRequestBytes} bytes");
        var r = new PacketReader(body);
        r.Raw(13); // 13B 透明头
        byte list = r.U8();
        ushort weaponSlot = r.U16();
        _ = r.U8();
        ushort cubeSlot = r.U16();
        ConsumeZeroPadding(ref r, maxPadding: 7, "110CN C2091 bakal flame roll");
        return new Client110BakalWeaponFlameRollRequest(list, weaponSlot, cubeSlot);
    }

    // 0x143F70350: U8(1) + 4B unused(0) + 3×U8(opt0, opt1, candOpt2) = 8B
    public static byte[] BakalWeaponFlameRollAccepted8(byte opt0, byte opt1, byte candOpt2)
        => new PacketWriter(8).U8(1).U32(0).U8(opt0).U8(opt1).U8(candOpt2).Bytes();

    // ---------------- C2092: 巴卡尔武器龙焰结果保留/应用 (0x140875D0B / ACK 0x143F70550) ----------------

    public static Client110BakalWeaponFlameApplyRequest ReadBakalWeaponFlameApply110(ReadOnlySpan<byte> body)
    {
        if (body.Length < BakalWeaponFlameApplyRequestBytes)
            throw new ProtocolException($"110CN C2092 bakal flame apply request requires {BakalWeaponFlameApplyRequestBytes} bytes");
        var r = new PacketReader(body);
        r.Raw(13); // 13B 透明头
        ushort slot = r.U16();
        uint itemId = r.U32();
        byte applyFlag = r.U8();
        ConsumeZeroPadding(ref r, maxPadding: 7, "110CN C2092 bakal flame apply");
        return new Client110BakalWeaponFlameApplyRequest(slot, itemId, applyFlag);
    }

    public static byte[] BakalWeaponFlameApplyAccepted1() => [1];

    // ---------------- C1903: 巴卡尔武器龙焰自动连洗 (0x1408760F1 / ACK 0x143F58B20) ----------------

    public static Client110BakalWeaponAutoRollRequest ReadBakalWeaponAutoRoll110(ReadOnlySpan<byte> body)
    {
        if (body.Length < BakalAutoRollRequestBytes)
            throw new ProtocolException($"110CN C1903 bakal auto-roll request requires {BakalAutoRollRequestBytes} bytes");
        var r = new PacketReader(body);
        byte subType = r.U8();
        byte kind = r.U8();
        ushort weaponSlot = r.U16();
        r.Raw(8); // offset 4..11 reserved
        var targets = ImmutableArray.CreateBuilder<uint>();
        for (int i = 0; i < 80; i++)
        {
            uint optId = r.U32();
            if (optId != 0) targets.Add(optId);
        }
        ushort cubeSlot = r.U16();
        byte weaponList = r.U8();
        ConsumeZeroPadding(ref r, maxPadding: 7, "110CN C1903 bakal auto-roll");
        return new Client110BakalWeaponAutoRollRequest(subType, kind, weaponSlot, weaponList, cubeSlot, targets.ToImmutable());
    }

    public static byte[] BakalWeaponAutoRollAccepted7(byte subType, byte kind, uint value)
        => new PacketWriter(7).U8(1).U8(subType).U8(kind).U32(value).Bytes();

    // 0x143F58B3B..54 失败分支先读 6B (subType+kind+val) 再判 result -> 严格 9B！
    public static byte[] BakalWeaponAutoRollRejected9(ushort errorCode, byte subType = 1, byte kind = 2, uint value = 0)
        => new PacketWriter(9).U8(0).U16(errorCode).U8(subType).U8(kind).U32(value).Bytes();

    public static byte[] Rejected3B(ushort errorCode)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    private static void ConsumeZeroPadding(ref PacketReader reader, int maxPadding, string context)
    {
        int remaining = reader.Remaining;
        if (remaining == 0) return;
        if (remaining > maxPadding)
            throw new ProtocolException($"{context} has excess trailing bytes ({remaining})");
        if (reader.Raw(remaining).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"{context} has non-zero trailing padding");
    }
}

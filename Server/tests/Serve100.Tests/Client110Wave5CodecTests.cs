using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110Wave5CodecTests
{
    private const string GoldenKeyMaterialHex =
        "1d66aef94388d01f61aaf2458fd41c63" +
        "a5fe3681db1068a7f9328add176ca4fb" +
        "2d96de0973b8e02f91da0275bfe42c93d50e46b1eb2098d70942baed279cd40b7d86ce19a3e8307f81ca12a5ef347c83c51e56e13b7088c71952ea3d" +
        "778cc41b4df63e6993d8004ff13a6295df044cf3356ea6d10b40f83769a2da0d" +
        "47fc346bdda66e39834810dfa16a3285" +
        "4f14dca3653ef6411bd0" +
        "a86739f24a1dd7ac643bed561ec9b378" +
        "20ef511ac2b57f24ec5315ce86712be05817c9827a2de75c14cbbd460ed96328f0bf410ad2652ff4bc4305de9621fbb04807d9922afdb74c" +
        "04db8d36fea95318c08f31faa2551fc4" +
        "8c33f5ae6611cb8038f7a9621acd873c" +
        "f4ab9de62e79c308" +
        "509fe12a72c50f549ce3257eb6015b90" +
        "e82779b20a5d97ec247bad165e89f338" +
        "60af115a82f53f64ac13558ec6316ba0185789c23a6da71c548bfd064e992368b0ff014a92256fb4";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Wave5 C160 random batch 8B and variable selection 14B/18B/19B/22B/30B exact BS=8 trimming",
            GiftBoxUseC160VariableAndRandomTrimming);
        yield return ("110CN Wave5 C64 non-gift cart trimming and gift-flag (body[1]==1) protection",
            CashShopC64NonGiftTrimAndGiftGuard);
        yield return ("110CN Wave5 mall, lottery, random-box, battle-pass, lucky-box and midsummer C2S trimming",
            MallRandomBoxBattlePassMidsummerFixedOpcodes);
        yield return ("110CN Wave5 festival and progression C2S fixed/variable trimming and bounds",
            FestivalAndProgressionOpcodesTrimAndBounds);
        yield return ("110CN Wave5 dungeon, special-dungeon and player-mail C2S trimming",
            DungeonSpecialAndMailOpcodesTrimming);
        yield return ("110CN Wave5 C71 TryCardSelectionLength and ReadCardSelection member 1 auto vs paid disambiguation",
            CardSelectionC71Member1AutoVsPaidDisambiguation);
    }

    private static Client110PacketCrypto CreateCrypto()
        => new(Convert.FromHexString(GoldenKeyMaterialHex));

    private static void VerifyRoundTripTrim(
        Client110PacketCrypto crypto,
        ushort opcode,
        byte[] logicalBody,
        Action<byte[]>? validate = null)
    {
        byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, 11, logicalBody, crypto);
        var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
        Check.Bytes(logicalBody, decoded.Body);
        validate?.Invoke(decoded.Body);

        int bs = Client110PacketCrypto.BlockSize(opcode);
        int padded = Client110PacketCrypto.PaddedLength(opcode, logicalBody.Length);
        if (padded > logicalBody.Length)
        {
            byte[] dirtyTail = new byte[padded];
            logicalBody.CopyTo(dirtyTail, 0);
            dirtyTail[^1] = 0x5A;
            Check.Bytes(dirtyTail, Client110PacketCodec.TrimKnownC2SPadding(1, opcode, dirtyTail));
            Check.Bytes(dirtyTail, Client110PacketCodec.TrimKnownC2SPadding(0, opcode, dirtyTail));
        }

        if (logicalBody.Length > 0)
        {
            byte[] overpadded = new byte[padded + bs];
            logicalBody.CopyTo(overpadded, 0);
            Check.Bytes(overpadded, Client110PacketCodec.TrimKnownC2SPadding(1, opcode, overpadded));
        }
    }

    private static Task GiftBoxUseC160VariableAndRandomTrimming()
    {
        using var crypto = CreateCrypto();
        Check.Equal(8, Client110PacketCrypto.BlockSize(160));

        // 1) 8B random batch open (slot=65, opens=5, 0, 0) stays 8B and parses as Random=true
        byte[] randomBatch8 = new PacketWriter(8).U16(65).U32(5).U8(0).U8(0).Bytes();
        var decBatch = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 160, 1, randomBatch8, crypto), crypto);
        Check.Bytes(randomBatch8, decBatch.Body);
        var parsedBatch = LocalCommercePackets.ReadGiftBoxUse(decBatch.Body);
        Check.True(parsedBatch.Random, "8B C160 random batch must decode Random=true");
        Check.Equal(5u, parsedBatch.OpenCount);

        // 2) 6B single random open pads to 8B [slot, 1, 0, 0] and parses identically as Random=true
        byte[] singleRandom6 = new PacketWriter(6).U16(65).U32(1).Bytes();
        var decSingle6 = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 160, 2, singleRandom6, crypto), crypto);
        Check.Equal(8, decSingle6.Body.Length);
        var parsedSingle = LocalCommercePackets.ReadGiftBoxUse(decSingle6.Body);
        Check.True(parsedSingle.Random, "6B->8B C160 single random must decode Random=true");
        Check.Equal(1u, parsedSingle.OpenCount);

        // 3) 14B 1-item selection (N=1, A=0, R=0) -> pads to 16B -> trims back to 14B
        byte[] sel14 = new PacketWriter(14)
            .U16(65).U32(1).U8(1).U8(2).U32(2600001u).U8(0).U8(0).Bytes();
        VerifyRoundTripTrim(crypto, 160, sel14, b =>
        {
            var req = LocalCommercePackets.ReadGiftBoxUse(b);
            Check.True(!req.Random, "14B C160 must decode as selection");
            Check.Equal(1, req.Candidates.Length);
            Check.Equal(2600001u, req.Candidates[0].Items[0]);
            var sel = LocalCommercePackets.ReadSelectionBoxOpen(b);
            Check.Equal(1, sel.Items.Length);
        });

        // 4) 18B 2-item selection (N=2, A=0, R=0) -> pads to 24B -> trims back to 18B
        byte[] sel18 = new PacketWriter(18)
            .U16(66).U32(1).U8(1).U8(0).U32(2600001u).U32(2600002u).U8(0).U8(0).Bytes();
        VerifyRoundTripTrim(crypto, 160, sel18, b =>
        {
            var req = LocalCommercePackets.ReadGiftBoxUse(b);
            Check.Equal(2, req.Candidates[0].Items.Length);
            Check.Equal(2600002u, req.Candidates[0].Items[1]);
        });

        // 5) 19B 1-item + 1-attribute selection with ability==0 (high byte of 2600001 is 0x00) ->
        //    pads to 24B -> must trim strictly to 19B and NEVER mis-trim into 18B
        byte[] sel19AttrZero = new PacketWriter(19)
            .U16(67).U32(1).U8(2).U8(1).U32(2600001u).U8(1).U32(2600001u).U8(0).U8(0).Bytes();
        VerifyRoundTripTrim(crypto, 160, sel19AttrZero, b =>
        {
            var req = LocalCommercePackets.ReadGiftBoxUse(b);
            Check.True(req.Candidates.Any(c => c.Items.Length == 1 && c.Attributes.Length == 1 && c.Attributes[0].Ability == 0),
                "19B C160 attribute-0 selection must stay intact");
        });

        // 6) 22B 3-item selection (N=3, A=0, R=0) -> pads to 24B -> trims back to 22B
        byte[] sel22 = new PacketWriter(22)
            .U16(68).U32(1).U8(0).U8(0).U32(490708001u).U32(490708002u).U32(490708003u).U8(0).U8(0).Bytes();
        VerifyRoundTripTrim(crypto, 160, sel22, b =>
        {
            var sel = LocalCommercePackets.ReadSelectionBoxOpen(b);
            Check.Equal(3, sel.Items.Length);
        });

        // 7) 30B 1-item + 1-rune selection with trailing r3==0 -> pads to 32B -> trims back to 30B
        byte[] sel30Rune = new PacketWriter(30)
            .U16(69).U32(1).U8(0).U8(0).U32(2600010u)
            .U8(0)
            .U8(1).U32(2600010u).U32(1).U32(2).U32(0)
            .Bytes();
        VerifyRoundTripTrim(crypto, 160, sel30Rune, b =>
        {
            var req = LocalCommercePackets.ReadGiftBoxUse(b);
            Check.True(req.Candidates.Any(c => c.Items.Length == 1 && c.Runes.Length == 1 && c.Runes[0].Third == 0),
                "30B C160 rune selection must preserve trailing zero byte");
        });

        // 8) Rejections: non-zero padding byte, invalid slot, zero itemId, and overpadded random batch
        byte[] badTail16 = [.. sel14, 0x00, 0x5A];
        Check.Bytes(badTail16, Client110PacketCodec.TrimKnownC2SPadding(1, 160, badTail16));
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadGiftBoxUse(badTail16));

        byte[] badSlot16 = [.. new PacketWriter(14).U16(2).U32(1).U8(0).U8(0).U32(2600001u).U8(0).U8(0).Bytes(), 0, 0];
        Check.Equal((int?)null, Client110PacketCodec.TryGiftBoxUseLength(badSlot16, 8));
        Check.Bytes(badSlot16, Client110PacketCodec.TrimKnownC2SPadding(1, 160, badSlot16));

        byte[] zeroItem16 = [.. new PacketWriter(14).U16(65).U32(1).U8(0).U8(0).U32(0u).U8(0).U8(0).Bytes(), 0, 0];
        Check.Equal((int?)null, Client110PacketCodec.TryGiftBoxUseLength(zeroItem16, 8));

        byte[] overpaddedRandom = [.. randomBatch8, 0, 0, 0, 0, 0, 0, 0, 0];
        Check.Bytes(overpaddedRandom, Client110PacketCodec.TrimKnownC2SPadding(1, 160, overpaddedRandom));
        return Task.CompletedTask;
    }

    private static Task CashShopC64NonGiftTrimAndGiftGuard()
    {
        using var crypto = CreateCrypto();
        Check.Equal(8, Client110PacketCrypto.BlockSize(64));

        // Non-gift 1-item cart: 4 + 15*1 = 19B -> pads to 24B -> trims back to 19B
        byte[] cart1 = new PacketWriter(19)
            .U8(0).U8(0).U8(1).U8(0)
            .U8(0).U8(255).U8(0).U32(490708020u).U8(0).U8(0).U32(0).U16(0)
            .Bytes();
        VerifyRoundTripTrim(crypto, 64, cart1, b =>
        {
            var items = LocalCommercePackets.ReadCashSelections(b);
            Check.Equal(1, items.Length);
            Check.Equal(490708020u, items[0].Commodity);
        });

        // Non-gift 2-item cart on mileage page: 4 + 15*2 = 34B -> pads to 40B -> trims back to 34B
        byte[] cart2 = new PacketWriter(34)
            .U8(1).U8(0).U8(2).U8(0)
            .U8(0).U8(255).U8(0).U32(490708020u).U8(0).U8(0).U32(0).U16(0)
            .U8(0).U8(255).U8(0).U32(490708021u).U8(0).U8(0).U32(0).U16(0)
            .Bytes();
        VerifyRoundTripTrim(crypto, 64, cart2, b =>
        {
            var items = LocalCommercePackets.ReadCashSelections(b);
            Check.Equal(2, items.Length);
            Check.True(items[0].MileagePage, "mileage flag preserved");
        });

        // Gift purchase (body[1]==1): offset 2 holds DSTR length low byte (1), which would falsely match
        // 4 + 15*1 = 19B without the body[1]==0 guard. Must remain completely untrimmed (24B / 32B)!
        byte[] giftShort = new PacketWriter(24)
            .U8(0).U8(1)
            .Block(Encoding.ASCII.GetBytes("A")) // DSTR len=1 => body[2]==1!
            .U8(0)                               // giftFlag
            .U8(1).U8(0)                         // cartCount=1, hasCoupon=0
            .Raw(new byte[14])                   // tail padded to 24B with trailing zeros after byte 19
            .Bytes();
        giftShort[10] = 0x2A;
        Check.Equal(24, giftShort.Length);
        Check.Equal((byte)1, giftShort[1]);
        Check.Equal((byte)1, giftShort[2]);
        Check.Bytes(giftShort, Client110PacketCodec.TrimKnownC2SPadding(1, 64, giftShort));

        byte[] giftReal = new PacketWriter(32)
            .U8(0).U8(1)
            .Block(Encoding.ASCII.GetBytes("A"))
            .U8(0).U8(1).U8(0)
            .U8(0).U8(255).U8(0).U32(490708020u).U8(0).U8(0).U32(0).U16(0)
            .Bytes(); // 2 + 5 + 1 + 2 + 15 = 25B -> pads to 32B
        var giftDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 64, 5, giftReal, crypto), crypto);
        Check.Equal(32, giftDec.Body.Length);
        Check.Bytes(giftReal, giftDec.Body.AsSpan(0, giftReal.Length).ToArray());
        return Task.CompletedTask;
    }

    private static Task MallRandomBoxBattlePassMidsummerFixedOpcodes()
    {
        using var crypto = CreateCrypto();

        // C27 (slot 13, bs=8): dual 4B U16(mode)+U16(slot) and 2B U16(slot) forms
        byte[] c27Mode0 = new PacketWriter(4).U16(0).U16(65).Bytes();
        byte[] c27Mode1 = new PacketWriter(4).U16(1).U16(66).Bytes();
        byte[] c27Two = new PacketWriter(2).U16(65).Bytes();
        VerifyRoundTripTrim(crypto, 27, c27Mode0, b =>
        {
            var req = LocalLotteryPackets.Read(b);
            Check.Equal((ushort)65, req.SourceSlot);
            Check.True(!req.DoubleReward, "C27 mode 0");
        });
        VerifyRoundTripTrim(crypto, 27, c27Mode1, b =>
        {
            var req = LocalLotteryPackets.Read(b);
            Check.Equal((ushort)66, req.SourceSlot);
            Check.True(req.DoubleReward, "C27 mode 1");
        });
        VerifyRoundTripTrim(crypto, 27, c27Two, b =>
            Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(b)));

        byte[] bpMission = new PacketWriter(29)
            .Raw(Enumerable.Range(1, 13).Select(i => (byte)i).ToArray())
            .U8(1).U16(101).I32(1).I32(2).U8(0).I32(0).Bytes();
        byte[] bpClaim = new PacketWriter(19)
            .Raw(Enumerable.Range(1, 13).Select(i => (byte)i).ToArray())
            .U8(1).U8(0).I32(10).Bytes();
        byte[] bpSocial = new PacketWriter(15)
            .Raw(Enumerable.Range(1, 13).Select(i => (byte)i).ToArray())
            .U8(1).U8(2).Bytes();
        byte[] luckyOpen = new PacketWriter(24)
            .Raw(Enumerable.Range(1, 13).Select(i => (byte)i).ToArray())
            .U8(1).U16(65).U32(490100u).I32(3).Bytes();
        byte[] luckyPrefix = Enumerable.Range(1, 13).Select(i => (byte)i).ToArray();

        (ushort Opcode, byte[] Body, Action<byte[]>? Validate)[] cases =
        [
            (208, new PacketWriter(5).U8(0).U16(65).U16(66).Bytes(), null),
            (400, new PacketWriter(2).U16(65).Bytes(), b => Check.Equal((ushort)65, LocalContainerCouponPackets.Read(b))),
            (422, new PacketWriter(2).U16(66).Bytes(), b => Check.Equal((ushort)66, LocalContainerCouponPackets.Read(b))),
            (527, [0, 2], b => Check.Equal((byte)2, LocalCrystalContractPackets.ReadSelection(b).Selection)),
            (972, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 2], b => Check.Equal((byte)2, LocalGoldExpansionPackets.Read(b).Stage)),
            (1122, new PacketWriter(15).U8(0).U16(65).U32(490001u).U16(66).U32(490002u).U16(10).Bytes(),
                b => Check.Equal((ushort)10, LocalRandomBoxPackets.Read(b).Count)),
            (1767, bpMission, b => Check.Equal((ushort)101, LocalBattlePassPackets.ReadMission(b).MissionId)),
            (1768, bpClaim, b => Check.Equal(10, LocalBattlePassPackets.ReadClaim(b).Level)),
            (1772, bpSocial, b => Check.Equal((byte)2, LocalBattlePassPackets.ReadSocial(b).Auxiliary)),
            (1829, luckyOpen, b => Check.Equal(3, LocalAncientHeroLuckyBoxPackets.ReadOpen(b).SelectedBoxIndex)),
            (1830, luckyPrefix, b => LocalAncientHeroLuckyBoxPackets.ValidateWindowPrefix(b)),
            (1831, luckyPrefix, b => LocalAncientHeroLuckyBoxPackets.ValidateWindowPrefix(b)),
            (1934, Enumerable.Range(1, 21).Select(i => (byte)i).ToArray(), null),
            (1935, Enumerable.Range(1, 21).Select(i => (byte)(i + 10)).ToArray(), null),
            (2039, Enumerable.Range(1, 20).Select(i => (byte)(i + 20)).ToArray(), null)
        ];

        foreach (var (opcode, body, validate) in cases)
            VerifyRoundTripTrim(crypto, opcode, body, validate);

        return Task.CompletedTask;
    }

    private static Task FestivalAndProgressionOpcodesTrimAndBounds()
    {
        using var crypto = CreateCrypto();

        // Variable-length festival & progression opcodes: 26, 80, 100, 201, 237, 430, 510, 595, 907
        byte[] c26 = new PacketWriter(12).U8(0).U16(ushort.MaxValue).U32(30u).U8(2).U16(9).U16(10).Bytes();
        VerifyRoundTripTrim(crypto, 26, c26, b => Check.Equal(2, LocalCommercePackets.ReadDisassembly(b).Slots.Length));

        // C26 count=0 and count=57 must NOT be trimmed
        byte[] c26BadZero = new byte[16];
        Check.Bytes(c26BadZero, Client110PacketCodec.TrimKnownC2SPadding(1, 26, c26BadZero));
        byte[] c26BadHigh = new byte[128];
        c26BadHigh[7] = 57;
        Check.Bytes(c26BadHigh, Client110PacketCodec.TrimKnownC2SPadding(1, 26, c26BadHigh));

        // C80 (110CN: 12B prefix + DSTR(name) + 4B npc/mat + 1B tail)
        byte[] c80EmptyName = new PacketWriter(21)
            .U8(0).U8(0).U16(9).U32(100100u).U16(65).U16(ushort.MaxValue)
            .U32(0)
            .U16(ushort.MaxValue).U16(ushort.MaxValue).U8(0).Bytes();
        byte[] c80Named = new PacketWriter(27)
            .U8(1).U8(0).U16(9).U32(100100u).U16(65).U16(66)
            .Block(Encoding.ASCII.GetBytes("Sword1"))
            .U16(12).U16(13).U8(1).Bytes();
        VerifyRoundTripTrim(crypto, 80, c80EmptyName);
        VerifyRoundTripTrim(crypto, 80, c80Named);

        // C80 oversized DSTR length (> 512) must NOT be trimmed
        byte[] c80BadDstr = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(c80BadDstr.AsSpan(12, 4), 513);
        Check.Bytes(c80BadDstr, Client110PacketCodec.TrimKnownC2SPadding(1, 80, c80BadDstr));

        // C430 forge (9B prefix + DSTR(name) + 1B mode)
        byte[] c430 = new PacketWriter(19)
            .U8(0).U16(9).U32(100100u).U16(65)
            .Block(Encoding.ASCII.GetBytes("Blade"))
            .U8(0).Bytes();
        VerifyRoundTripTrim(crypto, 430, c430, b =>
            Check.Equal("Blade", LocalEquipmentCraftPackets.ReadForge(b).DisplayName));
        byte[] c430BadDstr = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(c430BadDstr.AsSpan(9, 4), 513);
        Check.Bytes(c430BadDstr, Client110PacketCodec.TrimKnownC2SPadding(1, 430, c430BadDstr));

        // C510 cash package open (3 + 5*count)
        byte[] c510Fixed = new PacketWriter(3).U16(65).U8(0).Bytes();
        byte[] c510Multi = new PacketWriter(13).U16(65).U8(2).U32(10001u).U8(1).U32(10002u).U8(2).Bytes();
        VerifyRoundTripTrim(crypto, 510, c510Fixed, b => Check.Equal((ushort)65, LocalCommercePackets.ReadCashPackageOpen(b)));
        VerifyRoundTripTrim(crypto, 510, c510Multi, b => Check.Equal(2, LocalCommercePackets.ReadGiftBoxOpen(b).Selections.Length));
        byte[] c510Overflow = [65, 0, 10, 0, 0, 0, 0, 0];
        Check.Bytes(c510Overflow, Client110PacketCodec.TrimKnownC2SPadding(1, 510, c510Overflow));

        // C201 (9 + 7*count) & C907 (8 + 7*count) & C595 (4 + 3*count) + count bounds
        byte[] c201 = new PacketWriter(23)
            .U8(1).U16(3).U32(9001u).U8(2)
            .U16(121).U32(8001u).U8(0)
            .U16(122).U32(8002u).U8(1)
            .U8(1).Bytes();
        VerifyRoundTripTrim(crypto, 201, c201);
        byte[] c201Zero = new byte[16];
        Check.Bytes(c201Zero, Client110PacketCodec.TrimKnownC2SPadding(1, 201, c201Zero));

        byte[] c907 = new PacketWriter(15)
            .U16(12).U32(9001u).U8(1)
            .U16(121).U32(8001u).U8(0)
            .U8(1).Bytes();
        VerifyRoundTripTrim(crypto, 907, c907);
        byte[] c907BadCount = new byte[16];
        c907BadCount[6] = 33;
        Check.Bytes(c907BadCount, Client110PacketCodec.TrimKnownC2SPadding(1, 907, c907BadCount));

        byte[] c595 = new PacketWriter(10)
            .U8(0).U16(65).U8(2).U8(0).U16(66).U8(0).U16(67).Bytes();
        VerifyRoundTripTrim(crypto, 595, c595, b => Check.Equal(2, LocalCardUpgradePackets.Read(b).MaterialSlots.Length));

        // C237 teleport: 16B aligned and 17B padded to 24B
        byte[] c237Sixteen = new PacketWriter(16).U16(65).U32(2600001u).U8(0).U32(38u).U8(0).U16(500).U16(250).Bytes();
        byte[] c237Seventeen = [.. c237Sixteen, 1];
        VerifyRoundTripTrim(crypto, 237, c237Sixteen, b => Check.Equal((byte?)null, LocalTeleportPackets.Read(b).NativeMode));
        VerifyRoundTripTrim(crypto, 237, c237Seventeen, b => Check.Equal((byte?)1, LocalTeleportPackets.Read(b).NativeMode));

        // C100 pet rename: U16 + U8 + DSTR(name)
        byte[] c100 = new PacketWriter(11).U16(0).U8(7).Block(Encoding.ASCII.GetBytes("Puff")).Bytes();
        VerifyRoundTripTrim(crypto, 100, c100, b => Check.Equal("Puff", LocalPetRenamePackets.Read(b).Name));

        // Fixed-length festival & progression opcodes
        (ushort Opcode, byte[] Body, Action<byte[]>? Validate)[] fixedCases =
        [
            (44, Enumerable.Range(1, 15).Select(i => (byte)i).ToArray(), null),
            (81, new PacketWriter(11).U16(9).U32(100100u).U8(0).U16(65).U16(0).Bytes(), null),
            (99, new PacketWriter(22).U16(65).U16(1).U32(30001u).U16(2).U32(30002u).U32(30003u).U16(5).U8(0).U8(1).Bytes(),
                b => Check.Equal(30003u, LocalAvatarCompoundPackets.Read(b).Product)),
            (205, new PacketWriter(18).U32(0u).U8(1).U16(9).U32(100100u).U16(65).U32(2600005u).U8(2).Bytes(), null),
            (272, new PacketWriter(10).U8(0).U16(65).U8(3).U16(12).I32(0).Bytes(),
                b => Check.Equal((ushort)12, LocalEquipmentCraftPackets.ReadBead(b).TargetSlot)),
            (451, new PacketWriter(13).U16(65).U32(2600010u).U16(1).U32(30001u).U8(2).Bytes(),
                b => Check.Equal((byte)2, LocalAvatarAbilityChangePackets.Read(b).Ability)),
            (490, new PacketWriter(4).U16(65).U16(1).Bytes(), b => Check.Equal((ushort)1, LocalAvatarDyePackets.Read(b).Avatar)),
            (507, new PacketWriter(19).U16(65).U8(0).U32(0).U32(58).U32(0).U32(0).Bytes(), null),
            (874, new PacketWriter(10).U8(0).U16(9).U32(100100u).U16(65).U8(0xFF).Bytes(), null),
            (908, new PacketWriter(8).U16(12).U32(9001u).U16(65).Bytes(),
                b => Check.Equal((ushort)65, LocalEmblemPackets.ReadSocket(b).Material)),
            (1015, [10], b => Check.Equal((byte)10, LocalCollectBoxPackets.Read(1015, b).Box)),
            (1016, new PacketWriter(8).U8(10).U8(0).U16(65).U32(490708100u).Bytes(),
                b => Check.Equal(490708100u, LocalCollectBoxPackets.Read(1016, b).Item)),
            (1017, new PacketWriter(5).U8(10).U32(490708100u).Bytes(),
                b => Check.Equal(490708100u, LocalCollectBoxPackets.Read(1017, b).Item)),
            (1018, new PacketWriter(8).U8(10).U8(0).U16(65).U32(490708100u).Bytes(),
                b => Check.Equal((ushort)65, LocalCollectBoxPackets.Read(1018, b).Slot)),
            (1538, new PacketWriter(20).U16(9).U8(2).U8(0).U32(1).U32(2).U32(3).U32(4).Bytes(), null),
            (1565, new PacketWriter(44).I32(2).U32(101u).Raw(new byte[36]).Bytes(),
                b => Check.Equal(101u, LocalDamageFontPackets.ReadApply(b).Skin)),
            (1722, Enumerable.Range(1, 23).Select(i => (byte)i).ToArray(), null),
            (1724, new PacketWriter(3).U8(1).U16(5).Bytes(), b => Check.Equal((ushort)5, LocalBackgroundPackets.ReadSelection(b).Id)),
            (1733, new PacketWriter(5).U16(9).U8(0).U16(65).Bytes(), null),
            (1734, new PacketWriter(9).U8(0).U16(9).U32(100200u).U16(65).Bytes(),
                b => Check.Equal(100200u, LocalEquipmentCraftPackets.ReadRemodel(b).ItemId)),
            (1826, new PacketWriter(6).U16(9).U8(0).U16(65).U8(1).Bytes(), null)
        ];

        foreach (var (opcode, body, validate) in fixedCases)
            VerifyRoundTripTrim(crypto, opcode, body, validate);

        return Task.CompletedTask;
    }

    private static Task DungeonSpecialAndMailOpcodesTrimming()
    {
        using var crypto = CreateCrypto();

        // C15 selector: 4B standard, unpadded 6B U32+U16(0), padded 6B U32+U16(0) -> 4B (never 8B),
        // and invalid non-zero suffix U32+U16(1) stays 8B and fails ReadSelector.
        byte[] sel4 = new PacketWriter(4).U32(1000u).Bytes();
        VerifyRoundTripTrim(crypto, 15, sel4, b => Check.Equal(1000u, LocalDungeonPackets.ReadSelector(b)));

        byte[] sel6Zero = new PacketWriter(6).U32(1000u).U16(0).Bytes();
        Check.Bytes(sel6Zero, Client110PacketCodec.TrimKnownC2SPadding(1, 15, sel6Zero));
        Check.Equal(1000u, LocalDungeonPackets.ReadSelector(sel6Zero));

        var sel6ZeroDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 15, 2, sel6Zero, crypto), crypto);
        Check.Equal(4, sel6ZeroDec.Body.Length);
        Check.Equal(1000u, LocalDungeonPackets.ReadSelector(sel6ZeroDec.Body));

        byte[] sel6NonZero = new PacketWriter(6).U32(1000u).U16(1).Bytes();
        var sel6BadDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 15, 3, sel6NonZero, crypto), crypto);
        Check.Equal(8, sel6BadDec.Body.Length);
        Check.Throws<ProtocolException>(() => LocalDungeonPackets.ReadSelector(sel6BadDec.Body));

        // C38 (11B), C48 (1B), C897 (76B), C1703 (18B)
        VerifyRoundTripTrim(crypto, 38, Enumerable.Range(1, 11).Select(i => (byte)i).ToArray());
        VerifyRoundTripTrim(crypto, 48, [12], b => Check.Equal((byte)12, LocalEquipmentDurabilityPackets.Read(b)));

        byte[] c897SevenBuff = new byte[76];
        c897SevenBuff[0] = 1; c897SevenBuff[2] = 3;
        VerifyRoundTripTrim(crypto, 897, c897SevenBuff, b => Check.True(LocalSevenBuffPackets.ReadKnownReport(b), "C897 seven buff"));
        byte[] c897HpMp = new byte[76];
        c897HpMp[0] = 1; c897HpMp[2] = 4;
        VerifyRoundTripTrim(crypto, 897, c897HpMp, b => Check.True(LocalHpMpRecoveryPackets.IsOrdinaryReport(b), "C897 HP/MP"));

        byte[] c1703Hp = new PacketWriter(18).U16(1).U32(402u).U32(60001u).I64(123456789L).Bytes();
        VerifyRoundTripTrim(crypto, 1703, c1703Hp, b => Check.Equal(123456789L, LocalAbaddonMechanicsPackets.ReadHp(b).Hp));

        // C1701 & C1702 empty requests stay 0B
        foreach (ushort emptyOp in new ushort[] { 1701, 1702 })
        {
            var decEmpty = Client110PacketCodec.DecodeGameC2S(
                Client110PacketCodec.EncodeGameC2S(1, emptyOp, 4, [], crypto), crypto);
            Check.Equal(0, decEmpty.Body.Length);
            LocalEntryPackets.ReadEmptyRequest(decEmpty.Body);
        }

        // C324 recipient lookup & C94 player mail send (unambiguous DSTR lengths)
        byte[] c324 = new PacketWriter(12).Block(Encoding.ASCII.GetBytes("Recv110")).U8(1).Bytes();
        VerifyRoundTripTrim(crypto, 324, c324, b =>
            Check.Equal("Recv110", LocalPlayerMailPackets.ReadRecipient(b, LocalMailBodyForm.NativeFields).Name));

        byte[] c94 = new PacketWriter(39)
            .Block(Encoding.ASCII.GetBytes("Recv110"))
            .U32(1000u)
            .U8(0).U16(121).U32(10001u).U32(4u)
            .Block(Encoding.ASCII.GetBytes("Hi!!"))
            .U32(0u).U8(1)
            .Bytes(); // 11 + 4 + 11 + 8 + 5 = 39B -> pads to 40B (slot 10, bs=4) -> trims back to 39B
        VerifyRoundTripTrim(crypto, 94, c94, b =>
        {
            var req = LocalPlayerMailPackets.ReadSend(94, b, LocalMailBodyForm.NativeFields);
            Check.Equal("Recv110", req.Recipient);
            Check.Equal("Hi!!", req.Body);
        });

        return Task.CompletedTask;
    }

    private static Task CardSelectionC71Member1AutoVsPaidDisambiguation()
    {
        using var crypto = CreateCrypto();
        Check.Equal(8, Client110PacketCrypto.BlockSize(71));

        // 1) Context-free TryCardSelectionLength preserves existing solo member 0 and member >= 2 behavior
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength([0]));
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength([1]));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength([0, 0, 0, 0, 0, 0, 0, 0]));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength([1, 0, 0, 0, 0, 0, 0, 0]));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength([1, 3, 0, 0, 0, 0, 0, 0]));
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength([3, 0, 0, 0, 0, 0, 0, 0]));
        Check.Equal((int?)null, Client110DungeonPackets.TryCardSelectionLength([]));

        // 2) Context-aware TryCardSelectionLength(body, expectedMember) resolves the [1, 0, 0, ...] ambiguity:
        //    member 1's 1B auto free card [1] padded with zeros must yield 1, NEVER 2 (paid card)!
        byte[] paddedOne4 = [1, 0, 0, 0];
        byte[] paddedOne8 = [1, 0, 0, 0, 0, 0, 0, 0];
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength(paddedOne4, expectedMember: 1));
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength(paddedOne8, expectedMember: 1));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength(paddedOne4, expectedMember: 0));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength(paddedOne8, expectedMember: 0));

        // Member 1 manual free [0, 1] and manual paid [1, 1] yield 2
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength([0, 1, 0, 0, 0, 0, 0, 0], expectedMember: 1));
        Check.Equal((int?)2, Client110DungeonPackets.TryCardSelectionLength([1, 1, 0, 0, 0, 0, 0, 0], expectedMember: 1));

        // 3) Full encrypted C2S round-trip -> context-free TrimKnownC2SPadding -> ReadCardSelection(body, member)
        //    Member 1 sends 1B automatic free card [1] -> must decode Automatic=true, Paid=false, Member=1!
        var m1AutoDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 1, [1], crypto), crypto);
        var m1AutoCard = Client110DungeonPackets.ReadCardSelection(m1AutoDec.Body, expectedMember: 1);
        Check.Equal((byte)1, m1AutoCard.Member);
        Check.True(m1AutoCard.Automatic, "member 1 auto card must decode Automatic=true");
        Check.True(!m1AutoCard.Paid, "member 1 auto card must NEVER be misclassified as Paid");

        // Member 1 manual free [0, 1] and manual paid [1, 1]
        var m1FreeDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 2, [0, 1], crypto), crypto);
        var m1FreeCard = Client110DungeonPackets.ReadCardSelection(m1FreeDec.Body, expectedMember: 1);
        Check.Equal((byte)1, m1FreeCard.Member);
        Check.True(!m1FreeCard.Automatic && !m1FreeCard.Paid, "member 1 manual free card");

        var m1PaidDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 3, [1, 1], crypto), crypto);
        var m1PaidCard = Client110DungeonPackets.ReadCardSelection(m1PaidDec.Body, expectedMember: 1);
        Check.Equal((byte)1, m1PaidCard.Member);
        Check.True(!m1PaidCard.Automatic && m1PaidCard.Paid, "member 1 manual paid card");

        // Member 0 paid [1, 0] and free [0, 0]
        var m0PaidDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 4, [1, 0], crypto), crypto);
        var m0PaidCard = Client110DungeonPackets.ReadCardSelection(m0PaidDec.Body, expectedMember: 0);
        Check.Equal((byte)0, m0PaidCard.Member);
        Check.True(m0PaidCard.Paid, "member 0 paid card");

        var m0FreeDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 5, [0, 0], crypto), crypto);
        var m0FreeCard = Client110DungeonPackets.ReadCardSelection(m0FreeDec.Body, expectedMember: 0);
        Check.Equal((byte)0, m0FreeCard.Member);
        Check.True(!m0FreeCard.Paid, "member 0 free card");

        // Member 3 auto [3] and paid [1, 3]
        var m3AutoDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 6, [3], crypto), crypto);
        var m3AutoCard = Client110DungeonPackets.ReadCardSelection(m3AutoDec.Body, expectedMember: 3);
        Check.Equal((byte)3, m3AutoCard.Member);
        Check.True(m3AutoCard.Automatic && !m3AutoCard.Paid, "member 3 auto free card");

        var m3PaidDec = Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1, 71, 7, [1, 3], crypto), crypto);
        var m3PaidCard = Client110DungeonPackets.ReadCardSelection(m3PaidDec.Body, expectedMember: 3);
        Check.Equal((byte)3, m3PaidCard.Member);
        Check.True(m3PaidCard.Paid, "member 3 manual paid card");

        // 4) Rejections: out-of-range member, mismatched member, dirty trailing byte, overpadded body
        Check.Equal((int?)null, Client110DungeonPackets.TryCardSelectionLength(paddedOne8, expectedMember: 8));
        Check.Equal((int?)null, Client110DungeonPackets.TryCardSelectionLength([0, 0], expectedMember: 1));
        Check.Equal((int?)null, Client110DungeonPackets.TryCardSelectionLength([1, 0], expectedMember: 3));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadCardSelection(paddedOne8, expectedMember: 8));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadCardSelection([0, 0], expectedMember: 1));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadCardSelection([1, 0, 0, 0, 0, 0, 0, 0x5A], expectedMember: 1));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadCardSelection(new byte[9], expectedMember: 0));
        return Task.CompletedTask;
    }
}

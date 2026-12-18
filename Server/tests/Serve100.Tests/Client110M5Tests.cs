using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110M5Tests
{
    private static readonly Encoding Gb18030 = CreateGb18030();

    private static Encoding CreateGb18030()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N12 area/party chat appends trailing U32 (+4B) and enforces consumer bounds", N12ChatNoticePlus4Bytes);
        yield return ("110CN C416 linked chat reverses links-before-text with 240B records and derives C17/C416 trim lengths", C416LinkedChatAndTrimLength);
        yield return ("110CN N358 linked megaphone writes name -> 240B links -> message -> guild and rejects 206B links", N358LinkedMegaphoneReversedOrder);
        yield return ("110CN N103 pet satiety encodes 10B (U32 serial + U32 satiety + U16 actorId)", N103PetSatiety10Bytes);
        yield return ("110CN C368 quick chat 306B, N24 multi-actor town snapshot, and N2 Mode 3 67B shell prefix", QuickChatTownAndMode3Shell);
    }

    private static byte[] MakeLink(int length, byte seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((i * 13 + seed) & 0xFF);
        return data;
    }

    private static Task N12ChatNoticePlus4Bytes()
    {
        // Verified 100-cap N12 vector from LocalChatTests: 14 bytes
        byte[] legacy = LocalChatPackets.Area(3, 1, "你");
        Check.Bytes(Convert.FromHexString("0301000102000000C4E300000000"), legacy);

        // 110CN N12 appends U32(0) -> 18 bytes
        byte[] upgraded = Client110SocialPackets.ChatNoticeFrom100(legacy);
        Check.Equal(legacy.Length + 4, upgraded.Length);
        Check.Bytes(Convert.FromHexString("0301000102000000C4E30000000000000000"), upgraded);

        // Direct builder matches upgraded legacy N12 byte-for-byte
        byte[] direct = Client110SocialPackets.ChatNotice(3, 1, "你");
        Check.Bytes(upgraded, direct);

        // Non-zero extraTail and guildLabel exact byte layout
        byte[] withTail = Client110SocialPackets.ChatNoticeFrom100(legacy, extraTail: 0x01020304u);
        Check.Bytes(Convert.FromHexString("0301000102000000C4E30000000004030201"), withTail);

        byte[] withGuild = Client110SocialPackets.ChatNotice(2, 0x0205, "你", guildLabel: "测试", flag: 1, extraTail: 7u);
        Check.Bytes(Convert.FromHexString("0205020102000000C4E304000000B2E2CAD407000000"), withGuild);

        // Consumer limit checks (0x4008be6 kind < 0x53, 0x4008c1b flag < 0xFA, message < 256, guild < 17)
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNotice(0x53, 1, "hi"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNotice(3, 1, "hi", flag: 0xFA));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNotice(3, 1, new string('a', 256)));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNotice(3, 1, "hi", guildLabel: new string('g', 17)));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNotice(3, 1, "bad\nline"));

        // Malformed legacy N12 (truncated, extra trailing bytes, out-of-range kind/flag) must be rejected
        byte[] truncated = legacy[..^1];
        byte[] withExtra = [.. legacy, 0x00];
        byte[] badKind = [0x53, .. legacy[1..]];
        byte[] badFlag = [legacy[0], legacy[1], legacy[2], 0xFA, .. legacy[4..]];
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNoticeFrom100(truncated));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNoticeFrom100(withExtra));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNoticeFrom100(badKind));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ChatNoticeFrom100(badFlag));
        return Task.CompletedTask;
    }

    private static Task C416LinkedChatAndTrimLength()
    {
        Check.Equal(240, Client110SocialPackets.ItemLinkBytes);
        Check.Equal(206, Client110SocialPackets.LegacyItemLinkBytes);
        Check.Equal(4, Client110PacketCrypto.BlockSize(Client110SocialPackets.LinkedChatOpcode));
        Check.Equal(16, Client110PacketCrypto.BlockSize(Client110SocialPackets.ChatOpcode));

        byte[] link1 = MakeLink(Client110SocialPackets.ItemLinkBytes, 11);
        byte[] link2 = MakeLink(Client110SocialPackets.ItemLinkBytes, 29);
        const string megaphoneText = "\u007f\u007f[+15 测试]\u007f 和 \u007f\u007f[+12 史诗]\u007f";

        // 1) Megaphone C416 (kind=61, no targetName): header(7) + U8(2) + 2*240B + DSTR(text)
        byte[] c416Megaphone = new PacketWriter()
            .U8(61).U16(0).U32(68)
            .U8(2).Raw(link1).Raw(link2)
            .Block(Gb18030.GetBytes(megaphoneText))
            .Bytes();

        var parsed = Client110SocialPackets.ReadLinkedChatRequest(c416Megaphone);
        Check.Equal((byte)61, parsed.Kind);
        Check.Equal((ushort)0, parsed.Target);
        Check.Equal(68u, parsed.Slot);
        Check.Equal(2, parsed.Links.Count);
        Check.Bytes(link1, parsed.Links[0]);
        Check.Bytes(link2, parsed.Links[1]);
        Check.Equal(megaphoneText, parsed.Text);
        Check.True(parsed.TargetName is null, "megaphone C416 has no targetName");
        Check.True(parsed.Server is null, "megaphone C416 has no server");

        byte[] packed = parsed.PackLinksBlob();
        Check.Equal(1 + 2 * 240, packed.Length);
        Check.Equal((byte)2, packed[0]);
        Check.Bytes(link1, packed.AsSpan(1, 240).ToArray());
        Check.Bytes(link2, packed.AsSpan(241, 240).ToArray());

        var local = parsed.ToLocalChatRequest();
        Check.Equal((byte)61, local.Kind);
        Check.Equal(megaphoneText, local.Text);
        Check.True(local.Links is not null, "projected links blob present");
        Check.Bytes(packed, local.Links!);

        // Zero-padding trim length derivation for C416 (block size 4)
        Check.Equal((int?)c416Megaphone.Length, Client110SocialPackets.TryLinkedChatLength(c416Megaphone));
        for (int pad = 1; pad < 4; pad++)
        {
            byte[] padded = [.. c416Megaphone, .. new byte[pad]];
            Check.Equal((int?)c416Megaphone.Length, Client110SocialPackets.TryLinkedChatLength(padded));
        }
        int c416AlignedLen = Client110PacketCrypto.PaddedLength(Client110SocialPackets.LinkedChatOpcode, c416Megaphone.Length);
        byte[] c416Padded = new byte[c416AlignedLen];
        c416Megaphone.CopyTo(c416Padded, 0);
        Check.Equal((int?)c416Megaphone.Length, Client110SocialPackets.TryLinkedChatLength(c416Padded));

        // 2) Whisper C416 (kind=1, NamesTarget==true): header(7) + DSTR(targetName) + U8(server) + U8(1) + 240B + DSTR(text)
        byte[] c416Whisper = new PacketWriter()
            .U8(1).U16(ushort.MaxValue).U32(0)
            .Block(Gb18030.GetBytes("测试"))
            .U8(1)
            .U8(1).Raw(link1)
            .Block(Gb18030.GetBytes("\u007f\u007f[史诗]\u007f"))
            .Bytes();

        var parsedWhisper = Client110SocialPackets.ReadLinkedChatRequest(c416Whisper);
        Check.Equal((byte)1, parsedWhisper.Kind);
        Check.Equal(ushort.MaxValue, parsedWhisper.Target);
        Check.Equal<string?>("测试", parsedWhisper.TargetName);
        Check.Equal((byte?)1, parsedWhisper.Server);
        Check.Equal(1, parsedWhisper.Links.Count);
        Check.Bytes(link1, parsedWhisper.Links[0]);
        Check.Equal("\u007f\u007f[史诗]\u007f", parsedWhisper.Text);

        byte[] whisperPadded = new byte[Client110PacketCrypto.PaddedLength(Client110SocialPackets.LinkedChatOpcode, c416Whisper.Length)];
        c416Whisper.CopyTo(whisperPadded, 0);
        Check.Equal((int?)c416Whisper.Length, Client110SocialPackets.TryLinkedChatLength(whisperPadded));

        // 3) Legacy 100-cap order (text before links, 206B link) MUST fail 110CN parser
        byte[] legacyC416 = new PacketWriter()
            .U8(61).U16(0).U32(68)
            .Block(Gb18030.GetBytes("你好"))
            .U8(1).Raw(MakeLink(Client110SocialPackets.LegacyItemLinkBytes, 5))
            .Bytes();
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadLinkedChatRequest(legacyC416));

        // 4) Malformed C416 cases: linkCount=0, 206B link, truncated, trailing garbage
        byte[] zeroLinks = new PacketWriter().U8(61).U16(0).U32(68).U8(0).Block(Gb18030.GetBytes("hi")).Bytes();
        byte[] short206Link = new PacketWriter()
            .U8(61).U16(0).U32(68)
            .U8(1).Raw(MakeLink(Client110SocialPackets.LegacyItemLinkBytes, 7))
            .Block(Gb18030.GetBytes("hi"))
            .Bytes();
        byte[] truncatedC416 = c416Megaphone[..^2];
        byte[] trailingC416 = [.. c416Megaphone, 0x00];

        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadLinkedChatRequest(zeroLinks));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadLinkedChatRequest(short206Link));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadLinkedChatRequest(truncatedC416));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadLinkedChatRequest(trailingC416));

        Check.Equal((int?)null, Client110SocialPackets.TryLinkedChatLength(zeroLinks));
        Check.Equal((int?)null, Client110SocialPackets.TryLinkedChatLength(short206Link));
        Check.Equal((int?)null, Client110SocialPackets.TryLinkedChatLength(truncatedC416));
        Check.Equal((int?)null, Client110SocialPackets.TryLinkedChatLength(new byte[6]));

        // 5) C17 plain & whisper trim length derivation under 16B block padding (including server=0)
        byte[] c17Area = Convert.FromHexString("03FFFF0000000002000000C4E3");
        byte[] c17AreaPadded = new byte[Client110PacketCrypto.PaddedLength(Client110SocialPackets.ChatOpcode, c17Area.Length)];
        c17Area.CopyTo(c17AreaPadded, 0);
        Check.Equal((int?)c17Area.Length, Client110SocialPackets.TryChatLength(c17AreaPadded));

        byte[] c17WhisperServer0 = Convert.FromHexString("01FFFF0000000002000000C4E304000000B2E2CAD400");
        byte[] c17WhisperPadded = new byte[Client110PacketCrypto.PaddedLength(Client110SocialPackets.ChatOpcode, c17WhisperServer0.Length)];
        c17WhisperServer0.CopyTo(c17WhisperPadded, 0);
        Check.Equal((int?)c17WhisperServer0.Length, Client110SocialPackets.TryChatLength(c17WhisperPadded));
        Check.Equal((int?)null, Client110SocialPackets.TryChatLength(c17WhisperServer0[..^1]));
        return Task.CompletedTask;
    }

    private static Task N358LinkedMegaphoneReversedOrder()
    {
        byte[] link1 = MakeLink(Client110SocialPackets.ItemLinkBytes, 3);
        byte[] link2 = MakeLink(Client110SocialPackets.ItemLinkBytes, 9);
        const string senderName = "测试";
        const string message = "\u007f\u007f[+15 测试]\u007f 出品";
        const string guildName = "你";

        byte[] notice = Client110SocialPackets.LinkedMegaphoneNotice(
            kind: 61,
            channel: 19,
            senderId: 0x0107,
            senderName: senderName,
            links240: [link1, link2],
            message: message,
            guildName: guildName);

        // Verify byte-for-byte equivalence with pre-packed linksBlob overload
        byte[] packed = Client110SocialPackets.PackItemLinks([link1, link2]);
        byte[] noticeFromBlob = Client110SocialPackets.LinkedMegaphoneNotice(
            kind: 61,
            channel: 19,
            senderId: 0x0107,
            senderName: senderName,
            linksBlob: packed,
            message: message,
            guildName: guildName);
        Check.Bytes(notice, noticeFromBlob);

        // Read back strictly in 110CN consumer 0x4b09530 order:
        // kind, flag1, flag2, channel, senderId, name, links(count + count*240B), message, guild
        var reader = new PacketReader(notice);
        Check.Equal((byte)61, reader.U8());
        Check.Equal((byte)1, reader.U8());
        Check.Equal((byte)0, reader.U8());
        Check.Equal((byte)19, reader.U8());
        Check.Equal((ushort)0x0107, reader.U16());
        Check.Equal(senderName, Gb18030.GetString(reader.Block(120)));
        Check.Equal((byte)2, reader.U8());
        Check.Bytes(link1, reader.Raw(240).ToArray());
        Check.Bytes(link2, reader.Raw(240).ToArray());
        Check.Equal(message, Gb18030.GetString(reader.Block(2048)));
        Check.Equal(guildName, Gb18030.GetString(reader.Block(68)));
        reader.End();

        // Confirm default empty guildName writes a 4-byte zero-length DSTR at the tail
        byte[] defaultGuildNotice = Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, [link1], "你好");
        Check.Bytes([0, 0, 0, 0], defaultGuildNotice[^4..]);

        // Strict 240B enforcement: reject legacy 206B links, empty list, wrong sizes, null entry, and out-of-bounds strings
        byte[] legacy206 = MakeLink(Client110SocialPackets.LegacyItemLinkBytes, 1);
        byte[] short239 = MakeLink(239, 2);
        byte[] long241 = MakeLink(241, 4);
        byte[] legacyBlob206 = [1, .. legacy206];
        byte[] emptyBlob = [];
        byte[] zeroCountBlob = [0];

        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLink(legacy206));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLink(short239));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLink(long241));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLinksBlob(legacyBlob206));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLinksBlob(emptyBlob));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateItemLinksBlob(zeroCountBlob));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, Array.Empty<byte[]>(), "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, new[] { legacy206 }, "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, new byte[][] { null! }, "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, linksBlob: legacyBlob206, "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(0x53, 19, 1, senderName, [link1], "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, new string('n', 30), [link1], "你好"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, [link1], new string('m', 512)));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, [link1], "bad\nmsg"));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.LinkedMegaphoneNotice(61, 19, 1, senderName, [link1], "你好", new string('g', 17)));
        return Task.CompletedTask;
    }

    private static Task N103PetSatiety10Bytes()
    {
        Check.Equal(10, Client110SocialPackets.PetSatietyNoticeBytes);

        // Verified 110CN N103 (0x3fb2400): U32(nativeSerial) + U32(satietyValue) + U16(actorId)
        byte[] direct = Client110SocialPackets.PetSatiety(0x11223344u, 85, 0x0507);
        Check.Equal(10, direct.Length);
        Check.Bytes(Convert.FromHexString("44332211550000000705"), direct);

        // Matches 100-cap LocalSpecialAssetsPackets.Satiety (8B) + U16(actorId)
        byte[] legacy8 = LocalSpecialAssetsPackets.Satiety(0x11223344u, 85);
        Check.Equal(8, legacy8.Length);
        byte[] fromLegacy = Client110SocialPackets.PetSatietyFrom100(legacy8, 0x0507);
        Check.Bytes(direct, fromLegacy);

        // Boundary values: satiety 0 and 100
        Check.Bytes(Convert.FromHexString("01000000000000000100"), Client110SocialPackets.PetSatiety(1u, 0, 1));
        Check.Bytes(Convert.FromHexString("0100000064000000FFFF"), Client110SocialPackets.PetSatiety(1u, 100, ushort.MaxValue));

        // Reject invalid serial, satiety, actorId, or legacy body lengths/contents
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatiety(0u, 50, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatiety(1u, 101, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatiety(1u, 50, 0));

        byte[] shortLegacy = legacy8[..7];
        byte[] longLegacy = [.. legacy8, 0];
        byte[] badSerialLegacy = new PacketWriter(8).U32(0).U32(50).Bytes();
        byte[] badSatietyLegacy = new PacketWriter(8).U32(1).U32(101).Bytes();
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatietyFrom100(shortLegacy, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatietyFrom100(longLegacy, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatietyFrom100(badSerialLegacy, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatietyFrom100(badSatietyLegacy, 1));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.PetSatietyFrom100(legacy8, 0));
        return Task.CompletedTask;
    }

    private static Task QuickChatTownAndMode3Shell()
    {
        // 1) C368 quick-chat save (306B with accountWideFlag 0/1 and 320B AES block padding)
        Check.Equal(306, Client110SocialPackets.QuickChatSaveBytes);
        byte[] block300 = new byte[LocalQuickChatPackets.BlockLength];
        Encoding.ASCII.GetBytes("hi").CopyTo(block300, 0);

        byte[] c368Account0 = new PacketWriter(306).U8(0).U32(300).Raw(block300).U8(0).Bytes();
        byte[] c368Account1 = new PacketWriter(306).U8(1).U32(300).Raw(block300).U8(1).Bytes();
        byte[] c368Legacy305 = new PacketWriter(305).U8(0).U32(300).Raw(block300).Bytes();

        var q0 = Client110SocialPackets.ReadQuickChatSave(c368Account0);
        Check.Equal((byte)0, q0.Block);
        Check.Equal(false, q0.AccountWide);
        Check.Equal(300, q0.Data.Length);

        var q1 = Client110SocialPackets.ReadQuickChatSave(c368Account1);
        Check.Equal((byte)1, q1.Block);
        Check.Equal(true, q1.AccountWide);
        Check.Equal((byte)1, q1.ToLocalDto().Block);

        var qLegacy = Client110SocialPackets.ReadQuickChatSave(c368Legacy305);
        Check.Equal(false, qLegacy.AccountWide);

        byte[] paddedAccount1 = new byte[Client110PacketCrypto.PaddedLength(Client110SocialPackets.QuickChatSaveOpcode, c368Account1.Length)];
        c368Account1.CopyTo(paddedAccount1, 0);
        Check.Equal(320, paddedAccount1.Length);
        Check.Equal((int?)306, Client110SocialPackets.TryQuickChatSaveLength(paddedAccount1));

        byte[] paddedAccount0 = new byte[Client110PacketCrypto.PaddedLength(Client110SocialPackets.QuickChatSaveOpcode, c368Account0.Length)];
        c368Account0.CopyTo(paddedAccount0, 0);
        Check.Equal((int?)305, Client110SocialPackets.TryQuickChatSaveLength(paddedAccount0));

        byte[] badAccountFlag = new PacketWriter(306).U8(0).U32(300).Raw(block300).U8(2).Bytes();
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ReadQuickChatSave(badAccountFlag));

        // 2) N24 multi-actor town snapshot (10 + 9 * count bytes)
        byte[] stats = new byte[LocalEntryPackets.StatsBytes];
        stats[84] = 100;
        var hero1 = new LocalCharacterView(7, "HeroA", 0, 110, 0, 1700000000, stats, TutorialDone: true,
            Town: 38, Area: 1, X: 450, Y: 234, Direction: 5, AreaState: 3, Experience: 123456UL)
        { ServerGroup = 1, Channel = 19, EquipmentSlotMask = 0x0F };
        var hero2 = new LocalCharacterView(8, "HeroB", 16, 110, 0, 1700000001, stats, TutorialDone: true,
            Town: 38, Area: 1, X: 600, Y: 250, Direction: 1, AreaState: 1)
        { ServerGroup = 1, Channel = 19 };

        // Single-actor TownSnapshot matches Client110EntryPackets.Town byte-for-byte (19B)
        Check.Bytes(Client110EntryPackets.Town(hero1), Client110SocialPackets.TownSnapshot(38, 1, [hero1]));

        byte[] town2 = Client110SocialPackets.TownSnapshot(38, 1, [hero1, hero2]);
        Check.Equal(10 + 2 * 9, town2.Length);
        Check.Equal(38u, BinaryPrimitives.ReadUInt32LittleEndian(town2.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(town2.AsSpan(4, 4)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(town2.AsSpan(8, 2)));
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(town2.AsSpan(10, 2)));
        Check.Equal((byte)1, town2[18]);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(town2.AsSpan(19, 2)));
        Check.Equal((byte)1, town2[27]);

        Check.Throws<ProtocolException>(() => Client110SocialPackets.TownSnapshot(38, 1, [hero1, hero1]));

        // 3) N2 Mode 3 67B header validation and safe shell prefix (179B, supports Archer job=16)
        Check.Equal(67, Client110SocialPackets.Mode3HeaderBytes);
        Check.Equal(179, Client110SocialPackets.Mode3MinimumPrefixBytes);

        byte[] defaultHdr = Client110SocialPackets.CreateMode3Header();
        Check.Equal(67, defaultHdr.Length);
        Check.True(defaultHdr.All(b => b == 0), "default Mode 3 header is 67 zero bytes");

        byte[] customHdr = MakeLink(67, 5);
        Check.Bytes(customHdr, Client110SocialPackets.CreateMode3Header(customHdr));
        Client110SocialPackets.ValidateMode3Header(customHdr);

        byte[] legacyHdr8 = new byte[8];
        byte[] shortHdr66 = new byte[66];
        byte[] longHdr68 = new byte[68];
        Check.Throws<ProtocolException>(() => Client110SocialPackets.ValidateMode3Header(legacyHdr8));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.CreateMode3Header(shortHdr66));
        Check.Throws<ProtocolException>(() => Client110SocialPackets.CreateMode3Header(longHdr68));

        byte[] mode3Prefix = Client110SocialPackets.Mode3ShellPrefix(hero1, customHdr);
        Check.Equal(179, mode3Prefix.Length);
        Check.Equal((byte)3, mode3Prefix[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(mode3Prefix.AsSpan(1, 2)));
        Check.Equal((byte)1, mode3Prefix[3]);
        Check.Equal((byte)19, mode3Prefix[4]);
        Check.Bytes(customHdr, mode3Prefix.AsSpan(5, 67).ToArray());
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(mode3Prefix.AsSpan(72, 2)));
        Check.Equal(123456UL, BinaryPrimitives.ReadUInt64LittleEndian(mode3Prefix.AsSpan(74, 8)));
        Check.Equal(92u, BinaryPrimitives.ReadUInt32LittleEndian(mode3Prefix.AsSpan(82, 4)));
        Check.Bytes(stats, mode3Prefix.AsSpan(86, 92).ToArray());
        Check.Equal((byte)0x0F, mode3Prefix[178]);
        Check.True(Client110SocialPackets.TryValidateMode3Prefix(mode3Prefix), "valid Mode 3 shell prefix");

        // Archer job=16 accepted; job=17 rejected
        Check.True(Client110SocialPackets.TryValidateMode3Prefix(Client110SocialPackets.Mode3ShellPrefix(hero2)), "Archer job=16 accepted");
        var badJobHero = hero2 with { Job = 17 };
        Check.Throws<ProtocolException>(() => Client110SocialPackets.Mode3ShellPrefix(badJobHero));

        byte[] badSubMode = [2, .. mode3Prefix[1..]];
        byte[] shortPrefix = mode3Prefix[..^1];
        Check.True(!Client110SocialPackets.TryValidateMode3Prefix(badSubMode), "non-3 submode rejected");
        Check.True(!Client110SocialPackets.TryValidateMode3Prefix(shortPrefix), "truncated Mode 3 prefix rejected");
        return Task.CompletedTask;
    }
}

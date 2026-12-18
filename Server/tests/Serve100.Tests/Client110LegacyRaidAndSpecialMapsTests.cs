using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110LegacyRaidAndSpecialMapsTests
{
    private const string SampleChannelScript = """
        [server]
        19	`跨区1`	1	`主线`	0	0	0	0	0	1	100	0
        251	`自由决斗场`	13	`自由`	0	0	0	0	0	1	100	0
        252	`排位决斗场`	8	`排位`	0	0	0	0	0	1	100	0
        [/server]
        """;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN full channel catalog opens 32 channels (Oculus 63 + Black 73 + 6 legacy raids + 110CN) within 31 additional ports", FullChannelCatalog32AndPorts);
        yield return ("110CN legacy raid recruit N7/C10/C11/ServerGroup=1 and 188B N2068 wire contracts", RaidRecruitAndProjection110Contracts);
        yield return ("110CN Watcher opcode shift (+15 -> 2101/2102/2103), C251/C450 trim and revival death allowance formatting", WatcherOpcodesTrimAndRevival);
        yield return ("110CN PVF compatibility: Watcher free-pass dedupe/missing-event skip", Client110PvfCompatibilityParsers);
    }

    private static Task FullChannelCatalog32AndPorts()
    {
        var catalog = LocalChannelCatalog.Parse(
            SampleChannelScript,
            includeOculus: true,
            includeSpecialLobbies: true,
            includeRaids: true,
            includeClient110: true);

        var ids110 = catalog.Entries.Select(e => e.Id).ToHashSet();
        Check.Equal(32, catalog.Entries.Count);
        Check.Equal(32, ids110.Count);
        foreach (ushort expected in new ushort[] { 19, 23, 32, 45, 50, 63, 67, 68, 69, 72, 73, 76, 78, 82, 251, 252 })
            Check.True(ids110.Contains(expected), $"Missing 110CN channel {expected}");

        // Verify 110CN special channels carry the exact DNF.exe 0x3aa4b10 whitelist CategoryTag
        // so they land in the Special section (+0x930) instead of overflowing the Region section (+0x508).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb18030 = Encoding.GetEncoding(54936);
        string script110 = gb18030.GetString(catalog.ChannelScriptFor(client110Bridge: true));
        string script100 = gb18030.GetString(catalog.ChannelScriptFor(client110Bridge: false));
        foreach (string expectedRow in new[]
        {
            "52 `五陵`\t52\t`[xian_village]`",
            "63 `洞察之眼` 63 `[oculus]`",
            "69 `云上长安`\t69\t`[miang]`",
            "72 `流放者山脉`\t72\t`[MTRangeOfExile]`",
            "73 `黑鸦之境`\t73\t`[black_purgatory]`",
            "80 `贵族机要`\t80\t`[noblesse_code]`",
            "87 `未知之森`\t87\t`[none]`",
            "88 `代号：盖波加`\t88\t`[none]`"
        })
        {
            Check.True(script110.Contains(expectedRow, StringComparison.Ordinal), $"110CN channel script missing special CategoryTag row: {expectedRow}");
        }
        Check.True(!script110.Contains("`[elven_guard]`", StringComparison.Ordinal), "110CN channel script must not leak [elven_guard]");
        Check.True(!script110.Contains("`主线`", StringComparison.Ordinal), "110CN channel script must replace template CategoryTag on all non-region rows");
        Check.True(script100.Contains("63 `洞察之眼` 63 `[the_oculus]`", StringComparison.Ordinal), "100-cap Oculus row must preserve [the_oculus]");

        var options = new ServerOptions
        {
            Client110BridgeEnabled = true,
            GamePort = 10019,
            ChannelPort = 7001
        };
        options.ConfigureLocalGameChannels(includeSpecialLobbies: true, includeRaids: true);
        Check.Equal(31, options.AdditionalGameChannels.Count);
        Check.True(options.AdditionalGameChannels.ContainsKey(LocalChannelCatalog.OculusId));
        Check.True(options.AdditionalGameChannels.ContainsKey(73));
        foreach (int raidCh in new[] { 23, 32, 45, 50, 67, 68, 76, 78, 82 })
            Check.True(options.AdditionalGameChannels.ContainsKey(raidCh), $"Missing port for raid channel {raidCh}");

        var entryOpts = new LocalEntryOptions
        {
            LocalAccountEnabled = true,
            RaidLobbiesEnabled = true,
            NativeTownProfile140 = false,
            ChannelScript = "channels.txt"
        };
        entryOpts.Validate(testModulesEnabled: false, options);
        Check.True(entryOpts.RaidLobbiesEnabled);
        return Task.CompletedTask;
    }

    private static Task RaidRecruitAndProjection110Contracts()
    {
        // 100-cap N7 boundary preserved; 110CN opens legacy raid channels 23/32/45 + 82.
        foreach (byte ch in new byte[] { 23, 32, 45, 82 })
        {
            Check.True(!LocalRaidRecruitPackets.SupportsRequestedChannel(ch, client110: false));
            Check.True(LocalRaidRecruitPackets.SupportsRequestedChannel(ch, client110: true));
        }
        var view = new LocalRaidRecruitNotificationView(0x1234, 10, 0x01020304, 11, 22, 33, null, AuxiliaryRawC32: 0x00010022);
        byte[] n7Anton110 = LocalRaidRecruitPackets.Requested110(23, view);
        Check.Equal(LocalRaidRecruitPackets.RequestedBytes110, n7Anton110.Length);
        byte[] n7Ozma110 = LocalRaidRecruitPackets.Requested110(76, view with { OzmaTail = new(1, 2, 3) });
        Check.Equal(LocalRaidRecruitPackets.RequestedOzmaBytes110, n7Ozma110.Length);

        // 110CN C10 (15B & 13B) and C11 (7B accept / 9B decline 0x85)
        byte[] c10Body15 = new PacketWriter(15).U16(42).U8(10).U32(99).U32(777).U32(0).Bytes();
        var apply110 = LocalRaidRecruitPackets.ReadApply110(c10Body15);
        Check.Equal((ushort)42, apply110.TargetLeaderUid);
        Check.Equal(777u, apply110.AuxiliaryRaw32);

        byte[] c11Accept = new PacketWriter(7).U16(42).U8(10).U32(0).Bytes();
        var repAccept = LocalRaidRecruitPackets.ReadReply110(c11Accept);
        Check.True(repAccept.Accepted);
        Check.Equal((ushort)42, repAccept.TargetUid);

        byte[] c11Decline = new PacketWriter(9).U16(42).U8(10).U32(0).U16(0x85).Bytes();
        var repDecline = LocalRaidRecruitPackets.ReadReply110(c11Decline);
        Check.True(!repDecline.Accepted);
        Check.Equal((ushort)0x85, repDecline.DeclineCodeRaw);

        // ServerGroup=1 for 110CN vs ServerGroup=0 for 100-cap
        uint id100 = LocalRaidPackets.ComposeId(5, 67, 0);
        uint id110 = LocalRaidPackets.ComposeId(5, 67, (byte)Client110ChannelDirectoryPackets.DefaultServerGroup);
        Check.True(id100 != id110);
        Check.Equal((byte)0, (byte)(id100 >> 24));
        Check.Equal((byte)1, (byte)(id110 >> 24));

        // 110CN N2068 bidding payload: 4B count + (12B header + 188B item core) per lot
        var bidPayload = Client110BakalRaidPackets.BiddingItems110([
            new Client110BiddingItemView(10325819u, 1u, Raw8BaseFlag: 0, HasItemCore188: 1, ItemCore188: new byte[188])
        ]);
        Check.Equal(4 + 12 + 188, bidPayload.Length);
        return Task.CompletedTask;
    }

    private static Task WatcherOpcodesTrimAndRevival()
    {
        // Watcher opcodes shifted +15 in 110CN (2101/2102/2103), avoiding N2086 collision.
        Check.Equal((ushort)2101, LocalWatcherPackets.GaugeOpcode110);
        Check.Equal((ushort)2102, LocalWatcherPackets.SyncGaugeOpcode110);
        Check.Equal((ushort)2103, LocalWatcherPackets.InvadersOpcode110);
        Check.Equal((ushort)2086, LocalWatcherPackets.GaugeOpcode100);
        Check.Equal((ushort)2101, LocalWatcherPackets.GaugeOpcode(client110: true));
        Check.Equal((ushort)2086, LocalWatcherPackets.GaugeOpcode(client110: false));

        // C251 (Siroco effect coin, 6B) and C450 (Tournament card pick, 2B) trim trailing block zero padding.
        int bs251 = Client110PacketCrypto.BlockSize(251);
        byte[] padded251 = new byte[((6 + bs251 - 1) / bs251) * bs251];
        padded251[0] = 1; padded251[5] = 2;
        Check.Equal(6, Client110PacketCodec.TrimKnownC2SPadding(1, 251, padded251).Length);

        int bs450 = Client110PacketCrypto.BlockSize(450);
        byte[] padded450 = new byte[((2 + bs450 - 1) / bs450) * bs450];
        padded450[0] = 0; padded450[1] = 3;
        Check.Equal(2, Client110PacketCodec.TrimKnownC2SPadding(1, 450, padded450).Length);

        // Revival death allowance formatting helper
        var dummyRun = LocalDungeonState.Empty;
        var dummyAcc = LocalAccountSnapshot.Empty(Guid.NewGuid(), LocalAccountSnapshot.LocalAccount);
        var prohibited = new LocalRevivalOutcome(LocalRevivalStatus.Dead, dummyAcc, null, dummyRun) { CoinRevivalProhibited = true };
        Check.True(LocalRevivalModule.FormatDeathAllowance(prohibited)?.Contains("禁止使用复活币", StringComparison.Ordinal) == true);
        var personal = new LocalRevivalOutcome(LocalRevivalStatus.Dead, dummyAcc, null, dummyRun) { PersonalCoinAllowance = new LocalRevivalAllowance(4, 2) };
        Check.True(LocalRevivalModule.FormatDeathAllowance(personal)?.Contains("2/4", StringComparison.Ordinal) == true);
        var shared = new LocalRevivalOutcome(LocalRevivalStatus.Dead, dummyAcc, null, dummyRun) { SharedCoinAllowance = new LocalRevivalAllowance(8, 5) };
        Check.True(LocalRevivalModule.FormatDeathAllowance(shared)?.Contains("3/8", StringComparison.Ordinal) == true);
        return Task.CompletedTask;
    }

    private static Task Client110PvfCompatibilityParsers()
    {
        // Build a 110CN Watcher free-pass table with 13 pairs (12 valid + 1 duplicate + 1 expired/missing item)
        var sb = new StringBuilder();
        sb.AppendLine("[watcher of crack freepass item]");
        for (int i = 0; i < 12; i++)
        {
            uint item = 10320001u + (uint)i;
            sb.Append($"100002511 {item} 0 100002512 {item} 0 ");
        }
        // Duplicate pair (identical flag) and an expired event ticket 490999999 absent from 110CN stackable.lst
        sb.Append("100002511 10320001 0 100002512 10320001 0 100002511 490999999 0 100002512 490999999 0");
        sb.AppendLine();
        sb.AppendLine("[/watcher of crack freepass item]");

        string table = sb.ToString();
        string fakeHash = new('A', 64);

        // 100-cap strict mode still rejects >12 pairs
        Check.Throws<InvalidDataException>(() =>
            LocalWatcherTicketCatalog.Parse(100002511, table, fakeHash, _ => fakeHash, isClient110: false));

        // 110CN mode deduplicates identical pairs and skips expired tickets absent from stackable.lst
        var tickets110 = LocalWatcherTicketCatalog.Parse(
            100002511,
            table,
            fakeHash,
            id => id == 490999999u ? null : fakeHash,
            isClient110: true);
        Check.Equal(27u, tickets110.Count);
        Check.Equal(10312874u, tickets110.Stone.Item);
        Check.Equal(12, tickets110.Passes.Length);
        Check.True(tickets110.Passes.All(p => p.Item != 490999999u));
        return Task.CompletedTask;
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ExchangePaymentItemTests
{
    private static readonly string Hash = new('E', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C2100/ACK2100 exchange payment item packet round-trip, padding trim, and rejection validation",
            PacketRoundTripAndValidationAsync);
        yield return ("110CN ExchangePaymentItem parses PVF table, enables Event 2687, debits bag slots and grants common-inventory reward atomically",
            PlanAndValidateAtomicExchangeAsync);
        yield return ("110CN real PVF loads Event 2687 ExchangePaymentItemEvent.cos with reward 490714283 (common inventory) and 4 spring packages",
            RealPvfVerificationAsync);
    }

    private static LocalItemTemplate StackTemplate(uint id, bool commonInventory = false)
        => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999_999u, 0, 1, ushort.MaxValue, Hash)
        {
            AccountCommonInventory = commonInventory
        };

    private static byte[] BuildC2100Body(params (int Slot, int Count)[] entries)
    {
        byte[] raw = new byte[64]; // 53B logical + 11B zero block padding (slot 0 bs=16)
        // 前 13B 模拟未初始化栈头
        for (int i = 0; i < 13; i++) raw[i] = (byte)(0xA0 + i);
        for (int i = 0; i < 5; i++)
        {
            int slot = i < entries.Length ? entries[i].Slot : -1;
            int count = i < entries.Length ? entries[i].Count : 0;
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(13 + i * 8, 4), slot);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(17 + i * 8, 4), count);
        }
        return raw;
    }

    private static Task PacketRoundTripAndValidationAsync()
    {
        Check.True(LocalServerActivities.IsActive(Client110FestivalItemsPackets.ExchangePaymentItemEventId, isClient110: true));
        Check.True(!LocalServerActivities.IsActive(Client110FestivalItemsPackets.ExchangePaymentItemEventId, isClient110: false));

        byte[] padded = BuildC2100Body((9, 2), (12, 1));
        var req = Client110FestivalItemsPackets.ReadExchangePaymentItem110(padded);
        Check.Equal(2, req.Slots.Length);
        Check.Equal((ushort)9, req.Slots[0].Slot);
        Check.Equal(2u, req.Slots[0].Count);
        Check.Equal((ushort)12, req.Slots[1].Slot);
        Check.Equal(1u, req.Slots[1].Count);

        byte[] exact53 = padded[..53];
        var req2 = Client110FestivalItemsPackets.ReadExchangePaymentItem110(exact53);
        Check.Equal(2, req2.Slots.Length);

        // 空槽全部 (-1, 0) 必须拒绝
        bool emptyRejected = false;
        try { _ = Client110FestivalItemsPackets.ReadExchangePaymentItem110(BuildC2100Body()); }
        catch (ProtocolException) { emptyRejected = true; }
        Check.True(emptyRejected, "Empty C2100 must throw ProtocolException");

        // 重复槽位必须拒绝
        bool dupRejected = false;
        try { _ = Client110FestivalItemsPackets.ReadExchangePaymentItem110(BuildC2100Body((9, 1), (9, 1))); }
        catch (ProtocolException) { dupRejected = true; }
        Check.True(dupRejected, "Duplicate slot in C2100 must throw ProtocolException");

        // ACK2100 5B 成功 / 3B 失败
        byte[] ok = Client110FestivalItemsPackets.ExchangePaymentItemAccepted5(13u);
        Check.Equal(5, ok.Length);
        Check.Equal((byte)1, ok[0]);
        Check.Equal(13u, BinaryPrimitives.ReadUInt32LittleEndian(ok.AsSpan(1, 4)));

        byte[] fail = Client110FestivalItemsPackets.ExchangePaymentItemRejected3(Client110ExchangePaymentItemRules.BagFullErrorCode);
        Check.Equal(3, fail.Length);
        Check.Equal((byte)0, fail[0]);
        Check.Equal((ushort)105, BinaryPrimitives.ReadUInt16LittleEndian(fail.AsSpan(1, 2)));

        return Task.CompletedTask;
    }

    private static Task PlanAndValidateAtomicExchangeAsync()
    {
        const string cos = """
            [reward item index] 490714283
            [item shop index] 400001499
            [exchange table]
             490714219 5
             490714222 3
             490714218 2
             490714224 2
            [/exchange table]
            """;

        var rewardTemplate = StackTemplate(490714283u, commonInventory: true);
        var boxPet = StackTemplate(490714219u);
        var boxBead = StackTemplate(490714222u);
        var unrelated = StackTemplate(490719999u);

        var catalog = Client110ExchangePaymentItemResourceCatalog.Parse(cos, id =>
        {
            Check.Equal(490714283u, id);
            return rewardTemplate;
        });
        Check.Equal(400001499u, catalog.ShopId);
        Check.Equal(4, catalog.Rates.Count);
        Check.Equal(5u, catalog.Rates[490714219u]);
        Check.Equal(3u, catalog.Rates[490714222u]);

        var owner = Guid.NewGuid();
        var character = new LocalCharacter(1001, 0, "ExchTester", 0, 110, 1700000000, 5,
            new(ImmutableDictionary<string, long>.Empty), 140, 2, 565, 234, 0, 0, Hash)
        {
            Gameplay = new([], new(0, 50, 0, 1, 156, 156, 20261206, 10000, 55000), LocalQuestState.Empty, Initialized: true)
        };
        var account = new LocalAccountSnapshot("cloud:exch", owner, 1, LocalEntryPhase.TownReady, [character], character);

        var item1 = new LocalItemAsset(Guid.NewGuid(), boxPet, 3u, 0, 10, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var item2 = new LocalItemAsset(Guid.NewGuid(), boxBead, 2u, 0, 11, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var itemBad = new LocalItemAsset(Guid.NewGuid(), unrelated, 1u, 0, 12, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var before = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, [])
        {
            Items = [item1, item2, itemBad],
            AccountRevision = 10
        };

        var now = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
        // 兑换 2 个宠物盒(2*5=10) + 2 个宝珠盒(2*3=6) = 16 个梦境结晶
        var cmd = new Client110ExchangePaymentItemCommand(7, [new(10, 2u), new(11, 2u)]);
        var plan = Client110ExchangePaymentItemRules.Plan(account, before, cmd, catalog, now);

        Check.Equal(16u, plan.TotalRewardCount);
        Client110ExchangePaymentItemRules.ValidatePlan(account, before, plan, catalog);

        // 槽 10 剩 1 个，槽 11 已耗尽，共用库存 (Location=45) 新增 16 个 490714283
        var slot10After = plan.Assets.Items.Single(i => i.Location == 0 && i.Slot == 10);
        Check.Equal(1u, slot10After.Count);
        Check.True(!plan.Assets.Items.Any(i => i.Location == 0 && i.Slot == 11));
        var commonReward = plan.Assets.Items.Single(i => i.Location == LocalItemRules.CommonInventoryLocation && i.Template.TemplateId == 490714283u);
        Check.Equal(16u, commonReward.Count);

        // 不在兑换表里的道具必须拒绝
        bool rejected = false;
        try { _ = Client110ExchangePaymentItemRules.Plan(account, before, new Client110ExchangePaymentItemCommand(8, [new(12, 1u)]), catalog, now); }
        catch (InvalidDataException) { rejected = true; }
        Check.True(rejected, "Unlisted item must be rejected");

        return Task.CompletedTask;
    }

    private static Task RealPvfVerificationAsync()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (string.IsNullOrWhiteSpace(pvf) || string.IsNullOrWhiteSpace(profile) || !File.Exists(pvf) || !File.Exists(profile))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var templates = new LocalPvfItemTemplates(provider);
        var catalog = Client110ExchangePaymentItemResourceCatalog.Load(provider, templates);

        Check.Equal(490714283u, catalog.RewardItem.TemplateId);
        Check.True(catalog.RewardItem.AccountCommonInventory, "Reward 490714283 must target account common inventory");
        Check.Equal(400001499u, catalog.ShopId);
        Check.Equal(4, catalog.Rates.Count);
        Check.Equal(5u, catalog.Rates[490714219u]);
        Check.Equal(3u, catalog.Rates[490714222u]);
        Check.Equal(2u, catalog.Rates[490714218u]);
        Check.Equal(2u, catalog.Rates[490714224u]);

        return Task.CompletedTask;
    }
}

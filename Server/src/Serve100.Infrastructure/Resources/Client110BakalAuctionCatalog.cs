using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class Client110BakalAuctionCatalog
{
    private const string RulePath = "contents/2022/bakalraid/etc/bakal.etc";
    private const int MaximumLots = 10;
    private readonly ImmutableDictionary<int, ImmutableArray<LocalRaidBiddingCountWeight>> _counts;
    private readonly ImmutableDictionary<int, ImmutableArray<Prize>> _pools;

    private sealed record Prize(uint TemplateId, uint Count, ulong Weight, uint? StartPrice, bool IsEnchantItem);

    private Client110BakalAuctionCatalog(
        ImmutableDictionary<int, ImmutableArray<LocalRaidBiddingCountWeight>> counts,
        ImmutableDictionary<int, ImmutableArray<Prize>> pools)
    {
        _counts = counts;
        _pools = pools;
    }

    public static Client110BakalAuctionCatalog Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        var resources = new CommerceResourceTexts(pvf);
        string rules = resources.Text(RulePath);
        var counts = LocalRaidBiddingSourceCatalog.ParseCountTable(rules, MaximumLots);
        var roots = Regex.Matches(rules, @"(?m)^\s*`bidding_item`[ \t]+([01])[ \t]+10000[ \t]+(\d+)[ \t]+0[ \t]+0[ \t]*\r?$")
            .ToDictionary(row => int.Parse(row.Groups[1].Value, CultureInfo.InvariantCulture),
                row => uint.Parse(row.Groups[2].Value, CultureInfo.InvariantCulture));
        if (roots.Count != 2 || !counts.Keys.ToHashSet().SetEquals(roots.Keys))
            throw new InvalidDataException("Bakal auction requires a separate native reward root and count table for each difficulty");

        var gifts = new LocalPvfGiftBoxCatalog(pvf);
        gifts.Prepare(roots.Values);
        var pools = roots.ToImmutableDictionary(pair => pair.Key, pair =>
        {
            var gift = gifts.Get(pair.Value);
            if (gift is not { RandomUse: true, RandomPools: [{ DrawCount: 1, UsableJobs: ushort.MaxValue, MinimumLevel: 1, MaximumLevel: 255, GrowType: null, ArcherOnly: false } pool] })
                throw new InvalidDataException($"Invalid Bakal auction root {pair.Value}: {gifts.UnavailableReasons.GetValueOrDefault(pair.Value)}");
            return pool.Entries.Where(row => row.Weight > 0).Select(row =>
            {
                var prize = row.Reward;
                if (prize.Template is not { Kind: LocalItemKind.Stackable } || prize.Count == 0
                    || prize.UnavailableReason is not null || prize.SpecialProduct is not null || prize.Wallet is not null)
                    throw new InvalidDataException($"Bakal auction prize {prize.TemplateId} has no complete delivery template");
                if (gifts.UnavailableReasons.TryGetValue(prize.TemplateId, out var reason))
                    throw new InvalidDataException($"Bakal auction prize {prize.TemplateId} cannot be used: {reason}");
                var item = new GiftResourceScript(resources.Text(resources.Resolve("stackable", prize.TemplateId)));
                string priceField = item.Section("bidding start price");
                uint? startPrice = null;
                if (priceField.Length > 0)
                {
                    if (!uint.TryParse(priceField, NumberStyles.None, CultureInfo.InvariantCulture, out uint price) || price == 0)
                        throw new InvalidDataException($"Bakal auction prize {prize.TemplateId} has an invalid starting price");
                    startPrice = price;
                }
                bool enchantItem = item.Fields.Any(field => field.Name == "enchant table");
                return new Prize(prize.TemplateId, prize.Count, row.Weight, startPrice, enchantItem);
            }).ToImmutableArray();
        });
        var ids = pools.Values.SelectMany(pool => pool).Select(row => row.TemplateId).Distinct().ToArray();
        templates.Prepare(ids);
        foreach (uint id in ids)
            if (templates.Get(id) is not { } template || !LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException($"Bakal auction prize {id} is missing from the delivery catalog");
        return new(counts, pools);
    }

    public IReadOnlyList<(uint TemplateId, uint Count, uint StartPrice, bool IsEnchantItem)> Draw(
        bool hard, uint defaultStartPrice, Func<long, long>? random = null)
    {
        random ??= Random.Shared.NextInt64;
        int group = hard ? 1 : 0;
        int count = Pick(_counts[group], row => row.Weight, random).Count;
        var lots = new (uint TemplateId, uint Count, uint StartPrice, bool IsEnchantItem)[count];
        for (int i = 0; i < count; i++)
        {
            var prize = Pick(_pools[group], row => row.Weight, random);
            uint start = prize.StartPrice ?? (prize.IsEnchantItem ? checked(defaultStartPrice * 2) : defaultStartPrice);
            lots[i] = (prize.TemplateId, prize.Count, start, prize.IsEnchantItem);
        }
        return lots;
    }

    private static T Pick<T>(ImmutableArray<T> rows, Func<T, ulong> weight, Func<long, long> random)
    {
        long total = rows.Sum(row => checked((long)weight(row)));
        long roll = random(total);
        if (roll < 0 || roll >= total)
            throw new InvalidDataException("Bakal auction draw exceeded the source weight total");
        foreach (var row in rows)
        {
            roll -= checked((long)weight(row));
            if (roll < 0) return row;
        }
        throw new InvalidDataException("Bakal auction source is empty");
    }
}

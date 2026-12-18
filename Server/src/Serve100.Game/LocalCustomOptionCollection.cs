using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    /// <summary>
    /// 110CN 定制属性图鉴（按角色保存）：键格式为 "{wornSlot}:{optionId}"（例如 "14:40001"），值为持有数量（1..10000）。
    /// </summary>
    public ImmutableDictionary<string, uint> CustomOptionCollection { get; init; }
        = ImmutableDictionary<string, uint>.Empty;
}

public static class LocalCustomOptionCollectionRules
{
    public const uint MaxOptionCount = 10_000;
    public const uint ExchangeCostPerReward = 5;
    public const uint ExchangeRewardItemId = 10348215; // 扭曲的次元气息礼袋

    // 110CN PVF 11 定制部位对应的「共鸣灵力装备」（[new random option only growth] 成长专用装备）
    private static readonly ImmutableDictionary<ushort, uint> ResonanceEquipmentByWornSlot =
        ImmutableDictionary.CreateRange(new KeyValuePair<ushort, uint>[]
        {
            new(14, 100051162u), // 上衣: 共鸣灵力上衣
            new(15, 100150988u), // 护肩: 共鸣灵力肩甲
            new(16, 100101047u), // 下装: 共鸣灵力护腿
            new(17, 100250999u), // 鞋: 共鸣灵力短鞋
            new(18, 100200960u), // 腰带: 共鸣灵力腰带
            new(19, 100301596u), // 项链: 共鸣灵力项链
            new(20, 100313306u), // 手镯: 共鸣灵力手镯
            new(21, 100323191u), // 戒指: 共鸣灵力戒指
            new(22, 100345721u), // 辅助装备: 共鸣灵力辅助装备
            new(23, 100353861u), // 魔法石: 共鸣灵力魔法石
            new(25, 100390773u)  // 耳环: 共鸣灵力耳环
        });

    public static bool IsSupportedGroup(ushort wornSlot) => ResonanceEquipmentByWornSlot.ContainsKey(wornSlot);

    public static uint ResonanceTemplateForSlot(ushort wornSlot)
        => ResonanceEquipmentByWornSlot.TryGetValue(wornSlot, out uint id) ? id : 0u;

    public static string Key(ushort groupId, ushort optionId)
        => string.Create(CultureInfo.InvariantCulture, $"{groupId}:{optionId}");

    public static bool TryParseKey(string key, out ushort groupId, out ushort optionId)
    {
        groupId = 0;
        optionId = 0;
        if (string.IsNullOrWhiteSpace(key))
            return false;
        int colon = key.IndexOf(':');
        if (colon <= 0 || colon >= key.Length - 1)
            return false;
        return ushort.TryParse(key.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out groupId)
            && ushort.TryParse(key.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out optionId)
            && IsSupportedGroup(groupId)
            && optionId > 0;
    }

    public static ImmutableDictionary<string, uint> SafeMap(LocalGameplayProfile? profile)
        => profile?.CustomOptionCollection ?? ImmutableDictionary<string, uint>.Empty;

    public static uint GetCount(LocalGameplayProfile? profile, ushort groupId, ushort optionId)
    {
        if (!IsSupportedGroup(groupId) || optionId == 0)
            return 0;
        return SafeMap(profile).GetValueOrDefault(Key(groupId, optionId));
    }

    public static LocalGameplayProfile AddOptions(
        LocalGameplayProfile profile,
        ushort groupId,
        IEnumerable<ushort> optionIds)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!IsSupportedGroup(groupId))
            return profile;

        var map = SafeMap(profile);
        var builder = map.ToBuilder();
        bool changed = false;
        foreach (ushort optionId in optionIds)
        {
            if (optionId == 0) continue;
            string k = Key(groupId, optionId);
            uint cur = builder.GetValueOrDefault(k);
            uint next = cur >= MaxOptionCount ? MaxOptionCount : cur + 1;
            if (next != cur)
            {
                builder[k] = next;
                changed = true;
            }
        }
        return changed ? profile with { CustomOptionCollection = builder.ToImmutable() } : profile;
    }

    public static LocalGameplayProfile ConsumeOption(
        LocalGameplayProfile profile,
        ushort groupId,
        ushort optionId,
        uint amount)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!IsSupportedGroup(groupId) || optionId == 0 || amount == 0)
            throw new InvalidDataException("Invalid custom option collection consumption arguments");

        var map = SafeMap(profile);
        string k = Key(groupId, optionId);
        uint cur = map.GetValueOrDefault(k);
        if (cur < amount)
            throw new InvalidDataException("Insufficient custom option count in collection");

        uint remaining = cur - amount;
        var nextMap = remaining == 0 ? map.Remove(k) : map.SetItem(k, remaining);
        return profile with { CustomOptionCollection = nextMap };
    }

    private static LocalEpic110OptionState? ResolveOptions(LocalItemAsset item, ILocalClient110GrowthCatalog? catalog)
        => catalog is not null
            ? LocalClient110GrowthRules.ResolveEffectiveOptions(item, catalog) ?? item.Attributes.Epic110Options
            : item.Attributes.Epic110Options;

    public static bool IsCustomCollectibleEquipment(LocalItemAsset item, ILocalClient110GrowthCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ushort wornSlot = item.Template.WornSlot;
        if (!IsSupportedGroup(wornSlot))
            return false;
        if (catalog?.InspectEquipment(item.Template.TemplateId) is { OnlyGrowthMaterial: true } or { HasFixedOptions: true })
            return false;
        if (ResolveOptions(item, catalog) is not { } opt)
            return false;
        if (catalog is { HasCollectionCatalog: true })
            return catalog.IsCustomEpic(item.Template.TemplateId) || LocalMistGearRules.IsPureMistGear(item);

        // 离线/无 PVF 目录兜底：要求至少 1 条词条存在且所有非零词条均为定制词条（过滤固定史诗的低位固定词条）
        var validPool = catalog is not null
            ? catalog.ValidCustomOptions(item.Template.TemplateId, wornSlot)
            : ImmutableArray<ushort>.Empty;
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            ushort optId = opt.GetOption(i);
            if (optId == 0) continue;
            if (!validPool.IsDefaultOrEmpty)
            {
                if (!validPool.Contains(optId)) return false;
            }
            else if (optId < 40_000)
            {
                return false;
            }
            count++;
        }
        return count > 0;
    }

    public static LocalGameplayProfile CollectFromCustomEquipment(
        LocalGameplayProfile profile,
        LocalItemAsset item,
        ILocalClient110GrowthCatalog? catalog = null,
        int excludeOptionSlot = -1)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(item);

        if (!IsCustomCollectibleEquipment(item, catalog))
            return profile;

        ushort wornSlot = item.Template.WornSlot;
        var opt = ResolveOptions(item, catalog);
        if (opt is null)
            return profile;
        var validPool = catalog is not null
            ? catalog.ValidCustomOptions(item.Template.TemplateId, wornSlot)
            : ImmutableArray<ushort>.Empty;

        var collected = new List<ushort>(4);
        for (int i = 0; i < 4; i++)
        {
            if (i == excludeOptionSlot) continue;
            ushort optId = opt.GetOption(i);
            if (optId == 0) continue;
            if (!validPool.IsDefaultOrEmpty)
            {
                if (!validPool.Contains(optId))
                    continue;
            }
            else if (catalog is { HasCollectionCatalog: true })
            {
                if (!catalog.IsValidCollectionOption(wornSlot, optId))
                    continue;
            }
            else if (optId < 40_000)
            {
                continue;
            }
            collected.Add(optId);
        }

        return collected.Count == 0 ? profile : AddOptions(profile, wornSlot, collected);
    }

    public static bool HasChanged(LocalGameplayProfile? before, LocalGameplayProfile? after)
    {
        var left = SafeMap(before);
        var right = SafeMap(after);
        if (ReferenceEquals(left, right)) return false;
        if (left.Count != right.Count) return true;
        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out uint value) || value != pair.Value)
                return true;
        }
        return false;
    }

    public static IReadOnlyList<(uint GroupId, IReadOnlyList<(uint OptionId, uint Count)> Options)> ToNoticeGroups(
        LocalGameplayProfile? profile)
    {
        var map = SafeMap(profile);
        if (map.IsEmpty)
            return [];

        var byGroup = new SortedDictionary<uint, SortedDictionary<uint, uint>>();
        foreach (var pair in map)
        {
            if (pair.Value == 0) continue;
            if (!TryParseKey(pair.Key, out ushort groupId, out ushort optionId))
                continue;
            if (!byGroup.TryGetValue(groupId, out var options))
            {
                options = new SortedDictionary<uint, uint>();
                byGroup[groupId] = options;
            }
            options[optionId] = Math.Min(pair.Value, MaxOptionCount);
        }

        var result = new List<(uint GroupId, IReadOnlyList<(uint OptionId, uint Count)> Options)>(byGroup.Count);
        foreach (var group in byGroup)
        {
            var items = new List<(uint OptionId, uint Count)>(group.Value.Count);
            foreach (var opt in group.Value)
                items.Add((opt.Key, opt.Value));
            result.Add((group.Key, items));
        }
        return result;
    }
}

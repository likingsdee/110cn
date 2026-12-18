using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public enum Client110HigherDungeonKind : byte
{
    DestroyedCastleOfDead = 0,
    MeisterLaboratory = 1,
    NoblesseCode = 2,
    NoblesseCodeSemiRaid = 3,
    WhiteCloudValley = 4,
    Solidaris = 5
}

public sealed record Client110HigherDungeonTicketPolicy(
    ImmutableArray<uint> OptionalTickets,
    ImmutableArray<uint> FreeFatigueTickets,
    ImmutableArray<uint> EnhancedTickets);

/// <summary>
/// 110CN 六大高级地下城（毁坏的寂静城 / 机械七战神 / 贵族机要 / 贵族机要：暮色 / 白云溪谷 / 索利达里斯）
/// 官方入场券目录：直接解析 PVF <c>contents/2022/higherdungeon/higher_dungeon_enter_item.etc</c> 与
/// 对应 stackable 的 <c>[higher dungeon ticket free fatigue]</c> / <c>[higher dungeon ticket free upgrade]</c> /
/// <c>[attach type]</c> / <c>[upgrade ticket group no]</c>，无 PVF 时优雅回退内置全量官方表。
/// </summary>
public sealed class Client110HigherDungeonTicketCatalog
{
    private const string EnterItemTablePath = "contents/2022/higherdungeon/higher_dungeon_enter_item.etc";

    private static readonly (string Key, Client110HigherDungeonKind Kind)[] DungeonKeys =
    [
        ("DESTROYED CASTLE OF DEAD", Client110HigherDungeonKind.DestroyedCastleOfDead),
        ("MEISTER LABORATORY", Client110HigherDungeonKind.MeisterLaboratory),
        ("NOBLESSE CODE", Client110HigherDungeonKind.NoblesseCode),
        ("NOBLESSE CODE SEMIRAID", Client110HigherDungeonKind.NoblesseCodeSemiRaid),
        ("WHITE CLOUD VALLEY", Client110HigherDungeonKind.WhiteCloudValley),
        ("SOLIDARIS", Client110HigherDungeonKind.Solidaris)
    ];

    // 独立强化入场券（[higher dungeon ticket free upgrade]），不在 higher_dungeon_enter_item.etc 中列出。
    // 按 (副本, 难度 0=普通/1=冒险/2=勇士, 是否免疲劳, 绑定优先级 0=不可交易/1=账绑) 归类。
    private static readonly (uint ItemId, Client110HigherDungeonKind Kind, int Difficulty, bool FreeFatigue, int AttachRank)[] StandaloneEnhancedTickets =
    [
        // 贵族机要 (group 1/2/3)
        (10345557u, Client110HigherDungeonKind.NoblesseCode, 0, false, 1),
        (10345560u, Client110HigherDungeonKind.NoblesseCode, 0, true, 1),
        (10345558u, Client110HigherDungeonKind.NoblesseCode, 1, false, 1),
        (10345561u, Client110HigherDungeonKind.NoblesseCode, 1, true, 1),
        (10345559u, Client110HigherDungeonKind.NoblesseCode, 2, false, 1),
        (10345562u, Client110HigherDungeonKind.NoblesseCode, 2, true, 1),

        // 贵族机要：暮色 (group 10/11/12)
        (10345563u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 0, false, 1),
        (10345566u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 0, true, 1),
        (10346102u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 1, false, 0),
        (10345564u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 1, false, 1),
        (10345567u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 1, true, 1),
        (10346103u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 0),
        (10345565u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 1),
        (10345568u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, true, 1),
        (10345839u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 1),
        (10346234u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 1),
        (10347629u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 1),
        (10348125u, Client110HigherDungeonKind.NoblesseCodeSemiRaid, 2, false, 1),

        // 毁坏的寂静城 (group 4/5/6)
        (10345569u, Client110HigherDungeonKind.DestroyedCastleOfDead, 0, false, 1),
        (10345572u, Client110HigherDungeonKind.DestroyedCastleOfDead, 0, true, 1),
        (10346104u, Client110HigherDungeonKind.DestroyedCastleOfDead, 1, false, 0),
        (10345570u, Client110HigherDungeonKind.DestroyedCastleOfDead, 1, false, 1),
        (10345573u, Client110HigherDungeonKind.DestroyedCastleOfDead, 1, true, 1),
        (10346105u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 0),
        (10345571u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 1),
        (10345574u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, true, 1),
        (10345840u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 1),
        (10346235u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 1),
        (10347630u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 1),
        (10348126u, Client110HigherDungeonKind.DestroyedCastleOfDead, 2, false, 1),

        // 机械七战神实验室 (group 7/8/9)
        (10346106u, Client110HigherDungeonKind.MeisterLaboratory, 0, false, 0),
        (10345575u, Client110HigherDungeonKind.MeisterLaboratory, 0, false, 1),
        (10345578u, Client110HigherDungeonKind.MeisterLaboratory, 0, true, 1),
        (10346107u, Client110HigherDungeonKind.MeisterLaboratory, 1, false, 0),
        (10345576u, Client110HigherDungeonKind.MeisterLaboratory, 1, false, 1),
        (10345579u, Client110HigherDungeonKind.MeisterLaboratory, 1, true, 1),
        (10346108u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 0),
        (10345577u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 1),
        (10345580u, Client110HigherDungeonKind.MeisterLaboratory, 2, true, 1),
        (10345841u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 1),
        (10346236u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 1),
        (10347631u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 1),
        (10348127u, Client110HigherDungeonKind.MeisterLaboratory, 2, false, 1)
    ];

    // 无 PVF 时的完整内置兜底表（与真实 110CN Script.pvf higher_dungeon_enter_item.etc 一致）
    public static Client110HigherDungeonTicketCatalog Default { get; } = BuildDefault();

    private readonly ImmutableDictionary<(Client110HigherDungeonKind Kind, int Difficulty), Client110HigherDungeonTicketPolicy> _byDifficulty;
    private readonly ImmutableDictionary<Client110HigherDungeonKind, Client110HigherDungeonTicketPolicy> _combined;
    private readonly ImmutableDictionary<Client110HigherDungeonKind, ImmutableHashSet<uint>> _enhancedSets;

    private Client110HigherDungeonTicketCatalog(
        ImmutableDictionary<(Client110HigherDungeonKind Kind, int Difficulty), Client110HigherDungeonTicketPolicy> byDifficulty,
        ImmutableDictionary<Client110HigherDungeonKind, Client110HigherDungeonTicketPolicy> combined,
        ImmutableDictionary<Client110HigherDungeonKind, ImmutableHashSet<uint>> enhancedSets)
    {
        _byDifficulty = byDifficulty;
        _combined = combined;
        _enhancedSets = enhancedSets;
    }

    public Client110HigherDungeonTicketPolicy Resolve(Client110HigherDungeonKind kind, int difficulty)
    {
        int clamped = Math.Clamp(difficulty, 0, 2);
        return _byDifficulty.TryGetValue((kind, clamped), out var policy)
            ? policy
            : ResolveAll(kind);
    }

    public Client110HigherDungeonTicketPolicy ResolveAll(Client110HigherDungeonKind kind)
        => _combined.TryGetValue(kind, out var policy)
            ? policy
            : new Client110HigherDungeonTicketPolicy([], [], []);

    public bool IsEnhancedTicket(Client110HigherDungeonKind kind, uint itemId)
        => itemId != 0 && _enhancedSets.TryGetValue(kind, out var set) && set.Contains(itemId);

    public static Client110HigherDungeonTicketCatalog Prepare(PvfResourceProvider resources)
    {
        try
        {
            int scriptBudget = resources.BudgetPolicy.MaxScriptBytes;
            string table = resources.ReadText(EnterItemTablePath, scriptBudget);
            var stackables = resources.ReadIndex("stackable", resources.BudgetPolicy.MaxListBytes);
            return Parse(table, id =>
            {
                if (!stackables.Entries.TryGetValue(id, out string? path))
                    return null;
                try { return resources.ReadText(path, scriptBudget); }
                catch { return null; }
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            return Default;
        }
    }

    internal static Client110HigherDungeonTicketCatalog Parse(string table, Func<uint, string?> readStackableText)
    {
        var metaCache = new Dictionary<uint, (bool FreeFatigue, bool FreeUpgrade, int AttachRank)>();
        (bool FreeFatigue, bool FreeUpgrade, int AttachRank) InspectItem(uint itemId)
        {
            if (metaCache.TryGetValue(itemId, out var cached))
                return cached;
            string? text = readStackableText(itemId);
            bool freeFatigue = false, freeUpgrade = false;
            int attachRank = 1;
            if (!string.IsNullOrEmpty(text))
            {
                freeFatigue = text.Contains("[higher dungeon ticket free fatigue]", StringComparison.OrdinalIgnoreCase);
                freeUpgrade = text.Contains("[higher dungeon ticket free upgrade]", StringComparison.OrdinalIgnoreCase);
                var attMatch = Regex.Match(text, @"(?is)\[attach type\]\s*`([^`]*)`");
                attachRank = attMatch.Success
                    ? attMatch.Groups[1].Value.Trim() switch
                    {
                        "[trade]" or "[trade delete]" => 0,
                        "[account]" => 1,
                        _ => 2
                    }
                    : 1;
            }
            var info = (freeFatigue, freeUpgrade, attachRank);
            metaCache[itemId] = info;
            return info;
        }

        var byDiff = ImmutableDictionary.CreateBuilder<(Client110HigherDungeonKind, int), Client110HigherDungeonTicketPolicy>();
        var combined = ImmutableDictionary.CreateBuilder<Client110HigherDungeonKind, Client110HigherDungeonTicketPolicy>();
        var enhancedSets = ImmutableDictionary.CreateBuilder<Client110HigherDungeonKind, ImmutableHashSet<uint>>();

        var dungeonBlocks = Regex.Matches(table, @"(?is)\[dungeon\]\s*`([^`]+)`(.*?)\[/dungeon\]");
        var parsedByKind = new Dictionary<Client110HigherDungeonKind, Dictionary<int, List<uint>>>();
        var dummyTargets = new HashSet<uint>();

        foreach (Match blk in dungeonBlocks)
        {
            string rawName = blk.Groups[1].Value.Trim();
            string body = blk.Groups[2].Value;
            Client110HigherDungeonKind? matchedKind = null;
            foreach (var (key, kind) in DungeonKeys)
            {
                if (rawName.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    matchedKind = kind;
                    break;
                }
            }
            if (matchedKind is null)
                continue;

            // 收集 [replace upgrade ticket] 中的目标 dummy 物品（偶数为原票、奇数为 UI 强化效果描述 dummy）
            var replaceMatch = Regex.Match(body, @"(?is)\[replace upgrade ticket\](.*?)\[/replace upgrade ticket\]");
            if (replaceMatch.Success)
            {
                var repNums = ParseUints(replaceMatch.Groups[1].Value);
                for (int i = 1; i < repNums.Count; i += 2)
                    dummyTargets.Add(repNums[i]);
            }

            var diffMap = new Dictionary<int, List<uint>>();
            foreach (Match dm in Regex.Matches(body, @"(?is)\[difficulty\](.*?)\[/difficulty\]"))
            {
                var nums = ParseUints(dm.Groups[1].Value);
                if (nums.Count < 5)
                    continue;
                int diff = (int)nums[0];
                if (diff is < 0 or > 2)
                    continue;
                if (!diffMap.TryGetValue(diff, out var list))
                {
                    list = [];
                    diffMap[diff] = list;
                }
                // 格式：<diff> (<priority> <itemId> <count> <flag>)+
                for (int i = 1; i + 3 < nums.Count; i += 4)
                {
                    uint itemId = nums[i + 1];
                    if (itemId != 0 && !dummyTargets.Contains(itemId) && !list.Contains(itemId))
                        list.Add(itemId);
                }
            }
            parsedByKind[matchedKind.Value] = diffMap;
        }

        foreach (var (_, kind) in DungeonKeys)
        {
            var allOptional = new List<uint>();
            var allFreeFatigue = new List<uint>();
            var allEnhanced = new HashSet<uint>();

            for (int diff = 0; diff <= 2; diff++)
            {
                var enhancedList = new List<(uint Id, int AttachRank, int Order)>();
                var normalList = new List<(uint Id, int AttachRank, int Order)>();
                var freeFatigueList = new List<uint>();
                var seen = new HashSet<uint>();
                int order = 0;

                // 1. 独立强化入场券（按副本+难度精准匹配；高难度仅收对应难度强化券）
                foreach (var st in StandaloneEnhancedTickets)
                {
                    if (st.Kind != kind || st.Difficulty != diff)
                        continue;
                    if (!seen.Add(st.ItemId))
                        continue;
                    var meta = InspectItem(st.ItemId);
                    bool isFree = st.FreeFatigue || meta.FreeFatigue;
                    int rank = readStackableText(st.ItemId) is not null ? meta.AttachRank : st.AttachRank;
                    enhancedList.Add((st.ItemId, rank, order++));
                    allEnhanced.Add(st.ItemId);
                    if (isFree && !freeFatigueList.Contains(st.ItemId))
                        freeFatigueList.Add(st.ItemId);
                }

                // 2. higher_dungeon_enter_item.etc 当前难度官方全量票（自动分拣强化券、免疲劳券与绑定序）
                if (parsedByKind.TryGetValue(kind, out var diffMap) && diffMap.TryGetValue(diff, out var rawItems))
                {
                    foreach (uint itemId in rawItems)
                    {
                        if (dummyTargets.Contains(itemId) || !seen.Add(itemId))
                            continue;
                        var meta = InspectItem(itemId);
                        if (meta.FreeFatigue && !freeFatigueList.Contains(itemId))
                            freeFatigueList.Add(itemId);
                        if (meta.FreeUpgrade)
                        {
                            enhancedList.Add((itemId, meta.AttachRank, order++));
                            allEnhanced.Add(itemId);
                        }
                        else
                        {
                            normalList.Add((itemId, meta.AttachRank, order++));
                        }
                    }
                }

                // 排序策略：
                // - 强化入场券大类优先于普通入场券大类；
                // - 同大类内按不可交易(0) > 账号绑定(1) > 可交易(2) 排序，保留 PVF 官方先后序（白海保持官方顺序且优先消耗不可交易/免疲劳）。
                var orderedEnhanced = enhancedList
                    .OrderBy(x => x.AttachRank)
                    .ThenBy(x => x.Order)
                    .Select(x => x.Id)
                    .ToImmutableArray();
                var orderedNormal = normalList
                    .OrderBy(x => x.AttachRank)
                    .ThenBy(x => x.Order)
                    .Select(x => x.Id)
                    .ToImmutableArray();
                var orderedOptional = orderedEnhanced.AddRange(orderedNormal);
                var orderedFreeFatigue = freeFatigueList.ToImmutableArray();

                byDiff[(kind, diff)] = new Client110HigherDungeonTicketPolicy(orderedOptional, orderedFreeFatigue, orderedEnhanced);

                foreach (uint id in orderedOptional)
                    if (!allOptional.Contains(id)) allOptional.Add(id);
                foreach (uint id in orderedFreeFatigue)
                    if (!allFreeFatigue.Contains(id)) allFreeFatigue.Add(id);
            }

            // 合并视图：保持所有强化券在前、普通券在后（兼容跨难度旧接口调用）
            var combinedEnhanced = allOptional.Where(allEnhanced.Contains).ToImmutableArray();
            var combinedNormal = allOptional.Where(id => !allEnhanced.Contains(id)).ToImmutableArray();
            combined[kind] = new Client110HigherDungeonTicketPolicy(
                combinedEnhanced.AddRange(combinedNormal),
                allFreeFatigue.ToImmutableArray(),
                combinedEnhanced);
            enhancedSets[kind] = allEnhanced.ToImmutableHashSet();
        }

        return new Client110HigherDungeonTicketCatalog(byDiff.ToImmutable(), combined.ToImmutable(), enhancedSets.ToImmutable());
    }

    private static List<uint> ParseUints(string text)
    {
        var result = new List<uint>();
        foreach (Match m in Regex.Matches(text, @"\d+"))
            if (uint.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint val))
                result.Add(val);
        return result;
    }

    private static Client110HigherDungeonTicketCatalog BuildDefault()
    {
        // 内置与真实 110CN Script.pvf higher_dungeon_enter_item.etc 一致的精简权威表，确保无 PVF 单测环境同样完整可用。
        var byDiff = ImmutableDictionary.CreateBuilder<(Client110HigherDungeonKind, int), Client110HigherDungeonTicketPolicy>();
        var combined = ImmutableDictionary.CreateBuilder<Client110HigherDungeonKind, Client110HigherDungeonTicketPolicy>();
        var enhancedSets = ImmutableDictionary.CreateBuilder<Client110HigherDungeonKind, ImmutableHashSet<uint>>();

        // 白海高级地下城（白云溪谷 & 索利达里斯）全部 9 张官方入场券
        // 不可交易免疲劳(10347350, 10343972) > 不可交易(490033760, 10343974) > 账绑(490033759, 10344969, 10343900, 10343973, 10350759)
        ImmutableArray<uint> whiteAll = [10347350u, 10343972u, 490033760u, 10343974u, 490033759u, 10344969u, 10343900u, 10343973u, 10350759u];
        ImmutableArray<uint> whiteFree = [10347350u, 10343972u];
        var whitePolicy = new Client110HigherDungeonTicketPolicy(whiteAll, whiteFree, []);
        foreach (var wk in new[] { Client110HigherDungeonKind.WhiteCloudValley, Client110HigherDungeonKind.Solidaris })
        {
            for (int d = 0; d <= 2; d++) byDiff[(wk, d)] = whitePolicy;
            combined[wk] = whitePolicy;
            enhancedSets[wk] = ImmutableHashSet<uint>.Empty;
        }

        // 四大老高级本按难度构建默认表（含全部基础票 + 通用票 10347743..10347751 / 10348763..10348766 + 免疲劳票 + 强化票）
        void AddLegacy(
            Client110HigherDungeonKind kind,
            uint[][] normalByDiff,
            uint[][] freeFatigueNormalByDiff,
            uint[][] extraEnhancedByDiff)
        {
            var allOpt = new List<uint>();
            var allFf = new List<uint>();
            var allEnh = new HashSet<uint>();
            for (int d = 0; d <= 2; d++)
            {
                var enh = StandaloneEnhancedTickets
                    .Where(x => x.Kind == kind && x.Difficulty == d)
                    .OrderBy(x => x.AttachRank)
                    .Select(x => x.ItemId)
                    .Concat(extraEnhancedByDiff[d])
                    .Distinct()
                    .ToImmutableArray();
                var ff = StandaloneEnhancedTickets
                    .Where(x => x.Kind == kind && x.Difficulty == d && x.FreeFatigue)
                    .Select(x => x.ItemId)
                    .Concat(freeFatigueNormalByDiff[d])
                    .Distinct()
                    .ToImmutableArray();
                var opt = enh.Concat(normalByDiff[d]).Distinct().ToImmutableArray();
                byDiff[(kind, d)] = new Client110HigherDungeonTicketPolicy(opt, ff, enh);
                foreach (uint id in enh) allEnh.Add(id);
                foreach (uint id in opt) if (!allOpt.Contains(id)) allOpt.Add(id);
                foreach (uint id in ff) if (!allFf.Contains(id)) allFf.Add(id);
            }
            var combEnh = allOpt.Where(allEnh.Contains).ToImmutableArray();
            var combNorm = allOpt.Where(id => !allEnh.Contains(id)).ToImmutableArray();
            combined[kind] = new Client110HigherDungeonTicketPolicy(combEnh.AddRange(combNorm), [.. allFf], combEnh);
            enhancedSets[kind] = allEnh.ToImmutableHashSet();
        }

        uint[] sharedLowFame = [10347751u, 10347745u, 10347743u, 10347744u];
        uint[] sharedLowFameFf = [10347751u];

        AddLegacy(
            Client110HigherDungeonKind.DestroyedCastleOfDead,
            [
                [10337713u, 490022762u, 10329155u, 10325893u, 10326956u, ..sharedLowFame],
                [10337715u, 490022764u, 10329157u, 10325895u, 10326958u, ..sharedLowFame],
                [10337717u, 490022766u, 10329159u, 10325897u, 10326960u, ..sharedLowFame]
            ],
            [
                [10337713u, ..sharedLowFameFf],
                [10337715u, ..sharedLowFameFf],
                [10337717u, ..sharedLowFameFf]
            ],
            [[], [], []]);

        AddLegacy(
            Client110HigherDungeonKind.MeisterLaboratory,
            [
                [10337718u, 10329151u, 10327477u, 10327480u, 10327483u, ..sharedLowFame],
                [10337719u, 10329152u, 10327478u, 10327481u, 10327484u, ..sharedLowFame],
                [10337720u, 10329153u, 10327479u, 10327482u, 10327485u, ..sharedLowFame]
            ],
            [
                [10337718u, ..sharedLowFameFf],
                [10337719u, ..sharedLowFameFf],
                [10337720u, 490032137u, ..sharedLowFameFf]
            ],
            [[], [], [490032137u]]);

        uint[] noblesseShared = [10348766u, 10348763u, 10348764u, 10348765u];
        AddLegacy(
            Client110HigherDungeonKind.NoblesseCode,
            [
                [10337712u, 490028453u, 490029123u, 490022761u, 10329154u, 490028292u, 10325892u, 10326955u, ..noblesseShared],
                [10337714u, 490028454u, 490029124u, 490022763u, 10329156u, 490028293u, 10325894u, 10326957u, ..noblesseShared],
                [10337716u, 490028455u, 490029125u, 490022765u, 10329158u, 490028294u, 10325896u, 10326959u, ..noblesseShared]
            ],
            [
                [10337712u, 490028292u, 490028453u, 490029123u, 10348766u],
                [10337714u, 490028293u, 490028454u, 490029124u, 10348766u],
                [10337716u, 490028294u, 490028455u, 490029125u, 10348766u]
            ],
            [[], [], []]);

        AddLegacy(
            Client110HigherDungeonKind.NoblesseCodeSemiRaid,
            [
                [10339664u, 10339646u, 10339655u, 10339649u, 10339652u, ..sharedLowFame],
                [10339665u, 10339647u, 10339656u, 10339650u, 10339653u, ..sharedLowFame],
                [10339666u, 10339648u, 10339657u, 10339651u, 10339654u, ..sharedLowFame]
            ],
            [
                [10339664u, ..sharedLowFameFf],
                [10339665u, ..sharedLowFameFf],
                [10339666u, ..sharedLowFameFf]
            ],
            [[], [], [490032127u]]);

        return new Client110HigherDungeonTicketCatalog(byDiff.ToImmutable(), combined.ToImmutable(), enhancedSets.ToImmutable());
    }
}

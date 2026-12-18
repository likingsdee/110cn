using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 110CN Script.pvf 解析噩梦回廊（nightmarecloister.cos）与收录噩梦之书（bookofnightmarecloister.cos）。
/// </summary>
public static class Client110NightmareCloisterCatalog
{
    public const string DungeonConfigPath = "live/event/chn/2023/0921_nightmarecloister/etc/nightmarecloister.cos";
    public const string BookConfigPath = "live/event/chn/2023/0921_bookofnightmarecloister/bookofnightmarecloister.cos";

    public static Client110NightmareCloisterCatalogData Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(pvf);
        ArgumentNullException.ThrowIfNull(templates);

        string? dungeonText = TryReadText(pvf, DungeonConfigPath);
        string? bookText = TryReadText(pvf, BookConfigPath);
        if (string.IsNullOrWhiteSpace(dungeonText) && string.IsNullOrWhiteSpace(bookText))
            return Client110NightmareCloisterCatalogData.Empty;

        var parsed = Parse(dungeonText ?? "", bookText ?? "");

        var rewardIds = new HashSet<uint>
        {
            Client110NightmareCloisterCatalogData.CurrencyItemId
        };
        foreach (var m in parsed.BookMissions)
        {
            if (m.Reward.TemplateId > 0) rewardIds.Add(m.Reward.TemplateId);
        }
        foreach (var r in parsed.BookExpRewards)
        {
            if (r.Reward.TemplateId > 0) rewardIds.Add(r.Reward.TemplateId);
        }

        var map = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        if (rewardIds.Count > 0)
        {
            templates.Prepare(rewardIds);
            foreach (uint id in rewardIds)
            {
                if (templates.Get(id) is { } tpl)
                    map[id] = tpl;
            }
        }

        return parsed with { RewardTemplates = map.ToImmutable() };
    }

    public static Client110NightmareCloisterCatalogData Parse(string dungeonText, string bookText)
    {
        // 1. 解析 weekly dungeon index (week 1..9 -> 400002169..400002177)
        var weeklyDungeons = new SortedDictionary<int, uint>();
        string weeklyBlock = ReadBlock(dungeonText, "weekly dungeon index");
        foreach (Match m in Regex.Matches(weeklyBlock, @"(\d+)\s+(\d+)", RegexOptions.CultureInvariant))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int wk)
                && uint.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint did)
                && wk > 0 && did > 0)
            {
                weeklyDungeons[wk] = did;
            }
        }

        int maxClearFloor = ReadSingleInt(dungeonText, "max clear dungeon count", 16);
        int weeklyGrowthLimit = ReadSingleInt(dungeonText, "counter growth point weekly limit", 120);
        int clearStageBonus = ReadSingleInt(dungeonText, "clear stage bonus point", 1000);
        int counterBonus = ReadSingleInt(dungeonText, "counter attack success rate bonus point", 10);
        int timeBonus = ReadSingleInt(dungeonText, "time bonus point", 10);
        int timeoutSec = ReadSingleInt(dungeonText, "dungeon time out", 600);

        // 2. 解析肉鸽 Buff 卡表
        var buffCards = ImmutableDictionary.CreateBuilder<sbyte, Client110NightmareBuffCardConfig>();
        foreach (Match bm in Regex.Matches(dungeonText, @"\[card buff data set\](.*?)\[/card buff data set\]", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string body = bm.Groups[1].Value;
            int idx = ReadSingleInt(body, "index", 0);
            if (idx <= 0 || idx > sbyte.MaxValue) continue;
            int cardType = ReadSingleInt(body, "card type", 0);
            int prob = ReadSingleInt(body, "probability", 0);
            var appIds = ImmutableArray.CreateBuilder<int>();
            var appLine = Regex.Match(body, @"\[appendage\]\s*([^\r\n\[]+)", RegexOptions.IgnoreCase);
            if (appLine.Success)
            {
                foreach (Match nm in Regex.Matches(appLine.Groups[1].Value, @"-?\d+"))
                {
                    if (int.TryParse(nm.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int aid) && aid > 0)
                        appIds.Add(aid);
                }
            }
            buffCards[(sbyte)idx] = new Client110NightmareBuffCardConfig((sbyte)idx, cardType, appIds.ToImmutable(), prob);
        }

        // 3. 解析成长等级需求点数
        var growthReq = new SortedDictionary<int, int>();
        string reqBlock = ReadBlock(dungeonText, "counter growth required point");
        foreach (Match m in Regex.Matches(reqBlock, @"(\d+)\s+(\d+)", RegexOptions.CultureInvariant))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int lv)
                && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pts))
            {
                growthReq[lv] = pts;
            }
        }

        // 4. 解析评级分数与获得成长点表
        var rankRewards = ImmutableArray.CreateBuilder<Client110NightmareRankRewardConfig>();
        string rankBlock = ReadBlock(dungeonText, "counter growth acquire reward point");
        foreach (Match m in Regex.Matches(rankBlock, @"(\d+)\s+(\d+)\s+(\d+)", RegexOptions.CultureInvariant))
        {
            if (short.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out short rank)
                && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minScore)
                && int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pts))
            {
                rankRewards.Add(new Client110NightmareRankRewardConfig(rank, minScore, pts));
            }
        }

        // 5. 解析 bookofnightmarecloister.cos
        int maxCards = ReadSingleInt(bookText, "max card size", 32);
        ushort maxStep = (ushort)Math.Clamp(ReadSingleInt(bookText, "max step level", 10), 1, 20);

        var stepExpMap = new SortedDictionary<int, int>();
        string stepBlock = ReadBlock(bookText, "exp reward step level up table");
        foreach (Match m in Regex.Matches(stepBlock, @"(\d+)\s+(\d+)", RegexOptions.CultureInvariant))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int st)
                && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int ex))
            {
                stepExpMap[st] = ex;
            }
        }

        var missions = ImmutableArray.CreateBuilder<Client110NightmareBookMissionConfig>();
        foreach (Match mm in Regex.Matches(bookText, @"\[mission info\](.*?)\[/mission info\]", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string body = mm.Groups[1].Value;
            int id = ReadSingleInt(body, "id", -1);
            if (id < 0 || id > ushort.MaxValue) continue;
            string mType = ReadBacktickString(body, "type");
            int goal = Math.Max(1, ReadSingleInt(body, "goal", 1));
            string resetType = ReadBacktickString(body, "mission reset type");
            string kindType = ReadBacktickString(body, "mission kind type");
            bool isRepeat = kindType.Equals("Repeat", StringComparison.OrdinalIgnoreCase);
            int expReward = Math.Max(0, ReadSingleInt(body, "exp reward", 0));

            uint rwId = 0, rwCnt = 0;
            var rwMatch = Regex.Match(body, @"\[reward\]\s+(\d+)\s+(\d+)", RegexOptions.IgnoreCase);
            if (rwMatch.Success)
            {
                uint.TryParse(rwMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rwId);
                uint.TryParse(rwMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rwCnt);
            }

            int cond0 = 0, cond1 = 0;
            string condBlock = ReadBlock(body, "condition");
            if (!string.IsNullOrWhiteSpace(condBlock))
            {
                var condNums = Regex.Matches(condBlock, @"`[^`]+`\s+(-?\d+)");
                if (condNums.Count >= 1) int.TryParse(condNums[0].Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cond0);
                if (condNums.Count >= 2) int.TryParse(condNums[1].Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out cond1);
            }

            missions.Add(new Client110NightmareBookMissionConfig(
                (ushort)id,
                mType,
                goal,
                resetType,
                isRepeat,
                new Client110NightmareRewardGrant(rwId, rwCnt),
                expReward,
                cond0,
                cond1));
        }

        var expRewards = ImmutableArray.CreateBuilder<Client110NightmareBookExpRewardConfig>();
        foreach (Match em in Regex.Matches(bookText, @"\[exp reward info\](.*?)\[/exp reward info\]", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string body = em.Groups[1].Value;
            int step = ReadSingleInt(body, "step", 0);
            int goal = ReadSingleInt(body, "goal", 0);
            var rwMatch = Regex.Match(body, @"\[reward\]\s+(\d+)\s+(\d+)", RegexOptions.IgnoreCase);
            if (step > 0 && goal > 0 && rwMatch.Success
                && uint.TryParse(rwMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint tid)
                && uint.TryParse(rwMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint cnt))
            {
                expRewards.Add(new Client110NightmareBookExpRewardConfig(
                    (ushort)step, goal, new Client110NightmareRewardGrant(tid, cnt)));
            }
        }

        return new Client110NightmareCloisterCatalogData(
            WeeklyDungeonIds: [.. weeklyDungeons.Values],
            MaxClearFloorCount: maxClearFloor,
            WeeklyGrowthPointLimit: weeklyGrowthLimit,
            ClearStageBonusPoint: clearStageBonus,
            CounterRateBonusPoint: counterBonus,
            TimeBonusPoint: timeBonus,
            DungeonTimeoutSeconds: timeoutSec,
            BuffCards: buffCards.ToImmutable(),
            GrowthRequiredPoints: [.. growthReq.Values],
            RankRewards: [.. rankRewards.OrderBy(r => r.MinScore)],
            MaxCardCount: maxCards,
            MaxStepLevel: maxStep,
            StepLevelUpExp: [.. stepExpMap.Values],
            BookMissions: [.. missions.OrderBy(m => m.Id)],
            BookExpRewards: [.. expRewards.OrderBy(r => r.Step).ThenBy(r => r.GoalExp)],
            RewardTemplates: ImmutableDictionary<uint, LocalItemTemplate>.Empty);
    }

    private static string? TryReadText(PvfResourceProvider pvf, string path)
    {
        try { return pvf.ReadText(path, pvf.BudgetPolicy.MaxScriptBytes); }
        catch (FileNotFoundException) { return null; }
    }

    private static string ReadBlock(string text, string tag)
    {
        var m = Regex.Match(
            text,
            $@"\[{Regex.Escape(tag)}\](.*?)\[/{Regex.Escape(tag)}\]",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static int ReadSingleInt(string text, string tag, int fallback)
    {
        var m = Regex.Match(text, $@"\[{Regex.Escape(tag)}\]\s+(-?\d+)", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : fallback;
    }

    private static string ReadBacktickString(string text, string tag)
    {
        var m = Regex.Match(text, $@"\[{Regex.Escape(tag)}\]\s+`([^`]*)`", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}

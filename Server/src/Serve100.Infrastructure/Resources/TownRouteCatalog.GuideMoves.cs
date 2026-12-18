using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private const string DungeonListGuideResource =
        "Contents/2022/110LevelExtensionSystem/ContentsGuide/Cos/DungeonListGuideInfo.cos";

    private static ImmutableArray<SeriaWarpCatalog.Warp> ReadSpecialDungeonGuideWarps(string? text, int maximumBytes)
    {
        if (text is null || text.Length > maximumBytes)
            return [];

        // 解析 DungeonListGuideInfo.cos 全部内容引导分组（含普通/高级/军团/特殊地下城），
        // 避免机械七战神(140/2)等非 category 10/12/13 的引导直飞 C36(kind=5) 被拒。
        var groups = Blocks(text, "contents guide info group").Cast<Match>()
            .Select(group => group.Groups[1].Value)
            .ToArray();
        if (groups.Length == 0)
            return [];

        var warps = new HashSet<SeriaWarpCatalog.Warp>();
        foreach (string groupText in groups)
        foreach (Match card in Blocks(groupText, "contents guide info"))
        {
            string body = card.Groups[1].Value;
            var destinations = GuideField(body, "move town area on click");
            var levels = GuideField(body, "open condition level");
            var quests = GuideField(body, "open condition quest");
            if (destinations.Count != 1 || levels.Count != 1 || quests.Count > 1)
                continue;
            string[] point = Tokens(destinations[0].Groups[1].Value);
            if (point.Length != 4
                || !byte.TryParse(point[0], out byte town) || !byte.TryParse(point[1], out byte area)
                || !ushort.TryParse(point[2], out ushort x) || x > short.MaxValue
                || !ushort.TryParse(point[3], out ushort y) || y > short.MaxValue
                || !byte.TryParse(levels[0].Groups[1].Value, out byte level) || level == 0)
                continue;

            ushort? requiredQuest = null;
            if (quests.Count == 1)
            {
                if (!ushort.TryParse(quests[0].Groups[1].Value, out ushort quest) || quest == 0)
                    continue;
                requiredQuest = quest;
            }
            // 110CN 地下城内容引导「移动」按钮支持从任意合法城镇（含赛丽亚房间、赫顿玛尔等）直飞目标城镇。
            warps.Add(new(town, area, 5, level, requiredQuest, x, y, 0, 0) { AnySourceTown = true });
        }

        // 110CN 地下城与生活（魔界农场 Town 136/0）通过独立 UI 按钮触发 C36(kind=5) 进入。
        warps.Add(new(136, 0, 5, 1, null, 0, 0, (ushort)short.MaxValue, (ushort)short.MaxValue) { AnySourceTown = true, AnyWarpKind = true });

        return [.. warps];
    }

    private static MatchCollection GuideField(string text, string tag) =>
        Matches(text, @"^[ \t]*\[" + Regex.Escape(tag) + @"\][ \t]*([^\r\n]+)");
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAradGabrielResources
{
    public const string Path = "aradadventure/aradadvinfo.evt";

    public static LocalAradGabrielCatalog Load(PvfResourceProvider pvf)
    {
        string text = pvf.ReadText(Path, pvf.BudgetPolicy.MaxScriptBytes);
        return Parse(text);
    }

    public static LocalAradGabrielCatalog Parse(string source)
    {
        int start = source.IndexOf("[gabriel]", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return LocalAradGabrielCatalog.Empty;
        int end = source.IndexOf("[/gabriel]", start, StringComparison.OrdinalIgnoreCase);
        string body = end > start ? source[start..end] : source[start..];

        int openRate = ParseSingleInt(body, "open rate", 5);
        int dailyCount = ParseSingleInt(body, "daily open count", 5);
        int rewardCount = ParseSingleInt(body, "reward count", 1);

        var offers = ImmutableArray.CreateBuilder<LocalAradGabrielOffer>();
        var listMatch = Regex.Match(body, @"\[reward list\](.*?)\[/reward list\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (listMatch.Success)
        {
            var nums = new List<uint>();
            foreach (Match m in Regex.Matches(listMatch.Groups[1].Value, @"\b\d+\b"))
            {
                if (uint.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v))
                    nums.Add(v);
            }
            for (int i = 0; i + 2 < nums.Count; i += 3)
            {
                uint itemId = nums[i];
                uint price = nums[i + 1];
                int weight = checked((int)nums[i + 2]);
                if (itemId > 0 && weight > 0)
                    offers.Add(new(itemId, price, weight));
            }
        }

        return new LocalAradGabrielCatalog(
            openRate,
            dailyCount,
            rewardCount,
            LocalAradGabrielCatalog.DefaultDurationSeconds,
            offers.ToImmutable());
    }

    private static int ParseSingleInt(string body, string tag, int fallback)
    {
        var m = Regex.Match(body, $@"\[{Regex.Escape(tag)}\]\s*(\d+)", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : fallback;
    }
}

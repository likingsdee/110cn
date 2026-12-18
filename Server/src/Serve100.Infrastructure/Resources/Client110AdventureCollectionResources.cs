using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110AdventureCollectionResources
{
    public const string Path = "contents/2023/adventurecollection/etc/adventurecollection.cos";

    public static Client110AdventureCollectionCatalog Load(PvfResourceProvider pvf)
    {
        string text = pvf.ReadText(Path, pvf.BudgetPolicy.MaxScriptBytes);
        return Parse(text);
    }

    public static Client110AdventureCollectionCatalog Parse(string source)
    {
        bool deleteMaterial = true;
        var delMatch = Regex.Match(source, @"\[delete material item\]\s*(\d+)", RegexOptions.IgnoreCase);
        if (delMatch.Success && int.TryParse(delMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delFlag))
            deleteMaterial = delFlag != 0;

        var cards = ParseSection(source, "monster card collection", 0);
        var equips = ParseSection(source, "equip item collection", 1);
        return new Client110AdventureCollectionCatalog(deleteMaterial, cards, equips);
    }

    private static Client110AdventureCollectionSection ParseSection(string source, string tag, int collectionType)
    {
        int start = source.IndexOf($"[{tag}]", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return Client110AdventureCollectionSection.Empty(collectionType);
        int end = source.IndexOf($"[/{tag}]", start, StringComparison.OrdinalIgnoreCase);
        string body = end > start ? source[start..end] : source[start..];

        var convert = ImmutableDictionary.CreateBuilder<uint, uint>();
        var convMatch = Regex.Match(body, @"\[forced convert table\](.*?)\[/forced convert table\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (convMatch.Success)
        {
            var nums = ParseUints(convMatch.Groups[1].Value);
            for (int i = 0; i + 1 < nums.Count; i += 2)
                convert[nums[i]] = nums[i + 1];
        }

        var groups = ImmutableDictionary.CreateBuilder<uint, Client110AdventureCollectionGroup>();
        var itemToGroups = new Dictionary<uint, List<uint>>();
        foreach (Match gm in Regex.Matches(body, @"\[group\](.*?)\[/group\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string gb = gm.Groups[1].Value;
            var idxMatch = Regex.Match(gb, @"\[index\]\s*(\d+)", RegexOptions.IgnoreCase);
            if (!idxMatch.Success) continue;
            uint groupIndex = uint.Parse(idxMatch.Groups[1].Value, CultureInfo.InvariantCulture);

            int needCount = 1;
            var cntMatch = Regex.Match(gb, @"\[need registered item index count\]\s*(\d+)", RegexOptions.IgnoreCase);
            if (cntMatch.Success)
                needCount = Math.Max(1, int.Parse(cntMatch.Groups[1].Value, CultureInfo.InvariantCulture));

            var needItems = ImmutableHashSet.CreateBuilder<uint>();
            var needMatch = Regex.Match(gb, @"\[need item index\](.*?)\[/need item index\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (needMatch.Success)
            {
                foreach (uint itemId in ParseUints(needMatch.Groups[1].Value))
                {
                    if (itemId == 0) continue;
                    needItems.Add(itemId);
                    if (!itemToGroups.TryGetValue(itemId, out var list))
                        itemToGroups[itemId] = list = [];
                    if (!list.Contains(groupIndex))
                        list.Add(groupIndex);
                }
            }

            var rewards = ImmutableArray.CreateBuilder<Client110AdventureCollectionReward>();
            var rewMatch = Regex.Match(gb, @"\[rewards\](.*?)\[/rewards\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (rewMatch.Success)
            {
                var lines = rewMatch.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var line in lines)
                {
                    var tokens = ParseUints(line);
                    // reward type 0 = item reward: "0 <itemId> <count>"
                    if (tokens.Count >= 3 && tokens[0] == 0 && tokens[1] > 0 && tokens[2] > 0)
                        rewards.Add(new(tokens[1], tokens[2]));
                }
            }

            if (needItems.Count > 0)
            {
                groups[groupIndex] = new Client110AdventureCollectionGroup(
                    groupIndex,
                    Math.Min(needCount, needItems.Count),
                    needItems.ToImmutable(),
                    rewards.ToImmutable());
            }
        }

        var itemMap = itemToGroups.ToImmutableDictionary(kv => kv.Key, kv => kv.Value.ToImmutableArray());
        return new Client110AdventureCollectionSection(collectionType, convert.ToImmutable(), groups.ToImmutable(), itemMap);
    }

    private static List<uint> ParseUints(string text)
    {
        var result = new List<uint>();
        foreach (Match m in Regex.Matches(text, @"\b\d+\b"))
        {
            if (uint.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
                result.Add(value);
        }
        return result;
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110AchievementResources
{
    private const string Directory = "etc/achievements/";

    public static Client110AchievementCatalog Load(PvfResourceProvider resources)
    {
        string Read(string file) => resources.ReadText(Directory + file + ".cos", resources.BudgetPolicy.MaxScriptBytes).TrimEnd('\0');
        return Parse(Read("achievements"), Read("cleartype"), Read("targetobjects"), Read("levelgroups"), Read("categories"));
    }

    public static Client110AchievementCatalog Parse(string rows, string conditions, string targets, string levels, string categories)
    {
        var targetSets = Blocks(targets, "object", "values").ToDictionary(pair => pair.Id,
            pair => Integers(pair.Body).Select(value => checked((uint)value)).ToImmutableHashSet());
        var stages = new Dictionary<int, ImmutableArray<Client110AchievementTier>>();
        foreach (var pair in Blocks(levels, "level", "value"))
        {
            var group = ParseTiers(pair.Body);
            if (stages.TryGetValue(pair.Id, out var duplicate) &&
                (duplicate.Length != group.Length || duplicate.Zip(group).Any(pair =>
                    pair.First.Stage != pair.Second.Stage || pair.First.Threshold != pair.Second.Threshold ||
                    pair.First.Points != pair.Second.Points ||
                    !pair.First.Rewards.SequenceEqual(pair.Second.Rewards))))
                throw new InvalidDataException($"Conflicting 110CN achievement level group {pair.Id}");
            stages[pair.Id] = group;
        }
        var rules = new Dictionary<int, (Client110AchievementCondition Condition, ImmutableHashSet<uint> Targets)>();
        foreach (Match row in Regex.Matches(conditions, @"(?m)^\s*(\d+)\s+`([^`]+)`([^\r\n]*)$"))
        {
            int id = Integer(row.Groups[1].Value);
            string name = row.Groups[2].Value;
            int[] args = Integers(row.Groups[3].Value);
            if (args.Length != 7 || args[0] != 1 || !targetSets.TryGetValue(args[1], out var set))
                continue;
            if (name == "level up" && args.AsSpan(2).SequenceEqual([0, 0, 0, 0, 0]) && set.All(value => value <= byte.MaxValue))
                rules.Add(id, (Client110AchievementCondition.JobLevel, set));
            else if (name == "play dungeon" && args.AsSpan(2).SequenceEqual([0, 20, 0, 0, 0]) && set.All(value => value > 0))
                rules.Add(id, (Client110AchievementCondition.DungeonClear, set));
            else if (name == "quest clear" && args.AsSpan(2).SequenceEqual([0, 0, 0, 0, 0])
                && set.All(value => value is > 0 and <= ushort.MaxValue))
                rules.Add(id, (Client110AchievementCondition.QuestClear, set));
        }
        var definitions = ImmutableArray.CreateBuilder<Client110AchievementDefinition>();
        foreach (Match row in Regex.Matches(rows, @"(?m)^\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+\d+\s+\d+\s+<[^>]+>\s+(\d+)\s+\d+\s+\d+\s+\d+[^\S\n]*$"))
        {
            int id = Integer(row.Groups[1].Value);
            int category = Integer(row.Groups[2].Value);
            int subcategory = Integer(row.Groups[3].Value);
            if (!rules.TryGetValue(Integer(row.Groups[5].Value), out var rule))
                continue;
            definitions.Add(new(id, category, subcategory, rule.Condition, rule.Targets, RequireStages(stages, Integer(row.Groups[4].Value))));
        }

        var groups = ImmutableArray.CreateBuilder<Client110AchievementCategory>();
        foreach (Match row in Regex.Matches(categories, @"(?s)\[category\](.*?)\[/category\]"))
        {
            int id = Integer(Regex.Match(row.Groups[1].Value, @"\[no\]\s*(\d+)").Groups[1].Value);
            int groupId = Integer(Regex.Match(row.Groups[1].Value, @"\[basic\]\s*(\d+)").Groups[1].Value);
            groups.Add(new(id, 0, RequireStages(stages, groupId)));
            var subcategories = Regex.Match(row.Groups[1].Value, @"(?s)\[sub categories\](.*?)\[/sub categories\]").Groups[1].Value;
            foreach (Match sub in Regex.Matches(subcategories, @"(?m)^\s*(\d+)\s+(\d+)\s+<[^>]+>"))
                groups.Add(new(Integer(sub.Groups[1].Value), id, RequireStages(stages, Integer(sub.Groups[2].Value))));
        }
        if (definitions.Count == 0 || definitions.Select(row => row.Id).Distinct().Count() != definitions.Count
            || !groups.Any(row => row.Id == 1))
            throw new InvalidDataException("110CN achievement tables are missing or inconsistent");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('',
            rows, conditions, targets, levels, categories))));
        return new(definitions.ToImmutable(), groups.ToImmutable()) { ResourceHash = hash };
    }

    private static ImmutableArray<Client110AchievementTier> ParseTiers(string body)
    {
        var tiers = ImmutableArray.CreateBuilder<Client110AchievementTier>();
        foreach (int[] row in Lines(body).Select(Integers))
        {
            if (row.Length < 3 || row.Length > 12)
                throw new InvalidDataException("Invalid achievement tier");
            if (row[1] < 0)
                continue;
            var rewards = ImmutableArray.CreateBuilder<Client110AchievementReward>();
            for (int i = 3; i + 2 < row.Length; i += 3)
                if (row[i] != 0 && row[i + 2] > 0)
                    rewards.Add(new(row[i], checked((uint)row[i + 1]), checked((uint)row[i + 2])));
            tiers.Add(new(row[0], row[1], row[2]) { Rewards = rewards.ToImmutable() });
        }
        return tiers.ToImmutable();
    }

    private static ImmutableArray<Client110AchievementTier> RequireStages(
        Dictionary<int, ImmutableArray<Client110AchievementTier>> stages, int groupId)
    {
        if (!stages.TryGetValue(groupId, out var rows) || rows.IsDefaultOrEmpty ||
            rows.Where((row, i) => row.Stage != i + 1 || row.Points < 0 ||
                i > 0 && row.Threshold < rows[i - 1].Threshold).Any())
            throw new InvalidDataException($"Invalid 110CN achievement level group {groupId}");
        return rows;
    }

    private static IEnumerable<(int Id, string Body)> Blocks(string text, string tag, string valueTag)
        => Regex.Matches(text, $@"(?s)\[{tag}\]\s*\[no\]\s*(\d+)\s*\[{valueTag}\](.*?)\[/{valueTag}\]\s*\[/{tag}\]")
            .Select(match => (Integer(match.Groups[1].Value), match.Groups[2].Value));

    private static IEnumerable<string> Lines(string value) => value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static int[] Integers(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Integer).ToArray();
    private static int Integer(string value) => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
}

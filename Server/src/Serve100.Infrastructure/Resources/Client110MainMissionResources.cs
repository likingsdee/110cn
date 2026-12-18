using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110MainMissionResources
{
    private const string Root = "contents/2022/110levelextensionsystem/mainmissionsystem/etc/";

    public static Client110MainMissionCatalog Load(PvfResourceProvider resources, LocalPvfItemTemplates templates)
    {
        string daily = resources.ReadText(Root + "dailymissionsystem.etc", resources.BudgetPolicy.MaxScriptBytes);
        string weekly = resources.ReadText(Root + "weeklymissionsystem.etc", resources.BudgetPolicy.MaxScriptBytes);
        var index = resources.ReadIndex("dungeon", resources.BudgetPolicy.MaxListBytes);
        var proper = LocalDungeonCatalog.Client110MainMissionNormalIds.Select(id => checked((int)id))
            .Where(id => index.Entries.ContainsKey(id)).Distinct().Order().ToImmutableArray();
        var higher = LocalDungeonCatalog.Client110MainMissionAdvancedIds.Select(id => checked((int)id))
            .Where(id => index.Entries.ContainsKey(id)).Distinct().Order().ToImmutableArray();
        if (proper.IsEmpty || higher.IsEmpty) throw new InvalidDataException("No supported Main Mission dungeon catalog");
        var catalog = Parse(daily, weekly, proper, higher, id =>
        {
            templates.Prepare([id]);
            return templates.Get(id) ?? throw new InvalidDataException($"Main Mission reward {id} has no item template");
        });
        // Eligibility for a generic clear is separate from the frozen mission
        // and reward data, so correcting it preserves active daily/weekly rows.
        var expandedProper = proper.Concat(LocalDungeonCatalog.Client110MainMissionProperExtras
                .Where(id => index.Entries.ContainsKey(id)))
            .Distinct().Order().ToImmutableArray();
        return catalog with
        {
            ProperDungeons = expandedProper,
            HigherDungeons = LocalDungeonCatalog.Client110MainMissionAdvancedCompletions
                .ToArray().Where(id => index.Entries.ContainsKey(id)).ToImmutableArray()
        };
    }

    public static Client110MainMissionCatalog Parse(string daily, string weekly, ImmutableArray<int> proper,
        ImmutableArray<int> higher, Func<uint, LocalItemTemplate> resolve)
    {
        if (Number(Field(daily, "joinable charac level")) != 100 || Number(Field(weekly, "joinable charac level")) != 100 ||
            Number(Field(daily, "max accumulated point")) != 150 || Number(Field(weekly, "max accumulated point")) != 200 ||
            Field(daily, "category position index") != "`DungeonClear` 0 `DungeonPlay` 1 `System` 2 `Limit` 3")
            throw new InvalidDataException("Unsupported Main Mission resource rules");
        var hashInput = daily + "\n" + weekly + "\n" + string.Join(',', proper) + "\n" + string.Join(',', higher);
        return new(ReadMissions(daily, false), ReadMissions(weekly, true), proper, higher,
            Number(Field(daily, "free change mission count")), Numbers(Field(daily, "change mission gold")),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))))
        {
            MaxRest = Number(Field(daily, "max accumulated break count")),
            RestPerBonus = Number(Field(daily, "using break count bonus")),
            DailyTiers = Tiers(daily, false),
            WeeklyTiers = Tiers(weekly, true)
        };

        ImmutableArray<Client110MainMissionDefinition> ReadMissions(string source, bool isWeekly)
        {
            var rows = Blocks(source, "mission").ToDictionary(row => Number(Field(row, "index")));
            var result = ImmutableArray.CreateBuilder<Client110MainMissionDefinition>();
            var weeklySlots = isWeekly ? rows.Keys.Select(id => RootVariant(id, rows)).Distinct().Order().ToArray() : [];
            foreach (var (id, row) in rows)
            {
                string condition = Field(row, "clear condition");
                int stop = condition.IndexOf('`', 1);
                if (condition.Length < 3 || condition[0] != '`' || stop < 1)
                    throw new InvalidDataException($"Malformed Main Mission condition {id}");
                string predicate = condition[1..stop];
                var args = Numbers(condition[(stop + 1)..]);
                if (args.IsEmpty || args[^1] < 1) throw new InvalidDataException($"Invalid Main Mission count {id}");
                Client110MainMissionGoal? goal = predicate switch
                {
                    "proper dungeon" when args.Length == 3 && args[0] == -1 && args[1] == -1 => Client110MainMissionGoal.ProperClear,
                    "kill proper monster" when args.Length == 3 && args[0] is 0 or 1 or 2 && args[1] == -1
                        => Client110MainMissionGoal.ProperKill,
                    "disjoint equip" when args.Length == 1 => Client110MainMissionGoal.Disassemble,
                    "normal chat" when args.Length == 1 => Client110MainMissionGoal.NormalChat,
                    "guild chat" when args.Length == 1 => Client110MainMissionGoal.GuildChat,
                    "clear daily mission" when isWeekly && args.Length == 1 => Client110MainMissionGoal.DailyClaim,
                    "clear limit mission" when isWeekly && args.Length == 1 => Client110MainMissionGoal.LimitedClaim,
                    "higher dungeon" when isWeekly && args.Length == 1 => Client110MainMissionGoal.HigherClear,
                    "dungeon" when isWeekly && args.Length >= 4 && args[0] == -1 && args[1] == args.Length - 3
                        && args.Skip(2).Take(args[1]).Any(higher.Contains) => Client110MainMissionGoal.DungeonClear,
                    _ => null
                };
                if (goal is null) continue;
                var appearance = Block(row, "appear condition");
                int level = Math.Max(100, Threshold(appearance, "level"));
                int accountFame = Threshold(appearance, "account maximun fame");
                uint fame = checked((uint)Math.Max(accountFame, Threshold(appearance, "fame value")));
                int variant = RootVariant(id, rows);
                string category = Field(isWeekly ? rows[variant] : row, "category").Trim('`');
                int slot = isWeekly
                    ? Array.IndexOf(weeklySlots, variant)
                    : category switch { "DungeonClear" => 0, "DungeonPlay" => 1, "System" => 2, "Limit" => 3, _ => -1 };
                if (slot is < 0 or > 3) throw new InvalidDataException($"Unknown Main Mission category {category}");
                if (goal is Client110MainMissionGoal.HigherClear or Client110MainMissionGoal.DungeonClear)
                    level = Math.Max(110, level);
                var parameters = goal == Client110MainMissionGoal.DungeonClear ? args.Slice(2, args[1]) : args.RemoveAt(args.Length - 1);
                result.Add(new(id, slot, level, fame, goal.Value, args[^1], parameters,
                    Number(Field(row, "point reward")), Rewards(Field(row, "reward"), resolve))
                {
                    Variant = variant,
                    AccountFame = accountFame > 0
                });
            }
            return result.ToImmutable();
        }

        ImmutableArray<Client110MainMissionTier> Tiers(string source, bool isWeekly)
        {
            var result = ImmutableArray.CreateBuilder<Client110MainMissionTier>();
            foreach (var row in Blocks(Block(source, "accumulated point rewards"), "reward"))
            {
                int id = Number(row.TrimStart().Split('\n')[0].Trim());
                var appearance = Block(row, "appear condition");
                var rewards = ImmutableSortedDictionary.CreateBuilder<int, ImmutableArray<LocalAssetGrant>>();
                if (isWeekly)
                    rewards.Add(200, Rewards(Field(row, "items"), resolve));
                else
                    foreach (var group in Blocks(row, "point group"))
                        rewards.Add(Number(Field(group, "accumulated point")), Rewards(Field(group, "items"), resolve));
                result.Add(new(id, Math.Max(100, Threshold(appearance, "level")), checked((uint)Math.Max(
                    Threshold(appearance, "fame value"), Threshold(appearance, "account maximun fame"))), rewards.ToImmutable()));
            }
            return result.ToImmutable();
        }
    }

    private static ImmutableArray<LocalAssetGrant> Rewards(string value, Func<uint, LocalItemTemplate> resolve)
    {
        var fields = Numbers(value);
        if (fields.IsEmpty || (fields.Length & 1) != 0 || fields.Any(number => number <= 0))
            throw new InvalidDataException("Invalid Main Mission rewards");
        var result = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        for (int i = 0; i < fields.Length; i += 2)
            result.Add(new(resolve((uint)fields[i]), (uint)fields[i + 1], new(1, 0)));
        return result.ToImmutable();
    }

    private static int RootVariant(int id, Dictionary<int, string> rows)
    {
        var seen = new HashSet<int>();
        int current = id;
        while (seen.Add(current))
        {
            string type = Field(rows[current], "type");
            int delimiter = type.LastIndexOf(' ');
            if ((!type.StartsWith("`Replacement` ", StringComparison.Ordinal) && !type.StartsWith("`Base` ", StringComparison.Ordinal)) || delimiter < 0)
                return current;
            int parent = Number(type[(delimiter + 1)..]);
            if (parent < 0 || parent == current || !rows.ContainsKey(parent)) return current;
            current = parent;
        }
        throw new InvalidDataException($"Cyclic Main Mission variants at {id}");
    }

    private static string Field(string text, string key)
        => Regex.Match(text, "^(?:\\[" + Regex.Escape(key) + "\\])[ \\t]*\\r?\\n([^\\r\\n]*)", RegexOptions.Multiline).Groups[1].Value.Trim();

    private static string Block(string text, string key) => Blocks(text, key).FirstOrDefault() ?? "";

    private static IEnumerable<string> Blocks(string text, string key)
        => Regex.Matches(text, "(?s)\\[" + Regex.Escape(key) + "\\](.*?)\\[/" + Regex.Escape(key) + "\\]")
            .Select(match => match.Groups[1].Value);

    private static int Threshold(string text, string key)
    {
        string field = Field(text, key);
        if (field.Length == 0) return 0;
        if (!field.StartsWith("`>=` ", StringComparison.Ordinal)) throw new InvalidDataException($"Unsupported {key} comparator");
        return Number(field[5..]);
    }

    private static int Number(string value) => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static ImmutableArray<int> Numbers(string value)
        => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Number).ToImmutableArray();
}

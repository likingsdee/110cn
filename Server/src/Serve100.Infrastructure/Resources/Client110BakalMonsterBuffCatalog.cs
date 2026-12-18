using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed class Client110BakalMonsterBuffCatalog
{
    private const string Root = "contents/2022/bakalraid/etc/";
    public const sbyte NoBuff = 25;
    // 客户端 DNF.exe (0x11f4060 / 0xe79ba0 / 0xe78910 / 0xe76270 / 0xe78ff0) 与 ClientBakalResourceScript.cos 权威枚举顺序：
    // 0..4 为 5 项指挥官支援（注意 3=Invincible, 4=CampTeleport，与 bakalbuff.cos 文本出现顺序不同），5..24 为 20 项怪物 Buff。
    private static readonly string[] ClientBuffOrder =
    [
        "RaidBuffAllImmune",           // 0
        "RaidBuffAddCoin",             // 1
        "RaidBuffAddDamage",           // 2
        "RaidBuffInvincible",          // 3
        "RaidBuffCampTeleport",        // 4
        "SparazziDragonImmune",        // 5
        "SkasaDragonImmune",           // 6
        "HismaDragonImmune",           // 7
        "SparazziDragonDamage",        // 8
        "SkasaDragonDamage",           // 9
        "HismaDragonDamage",           // 10
        "AllDragonImmune",             // 11
        "AddDefense",                  // 12
        "CooltimeReduce",              // 13
        "StackablePotion",             // 14
        "AddRandomRaidBuff",           // 15
        "6MSparazziDragonImmune",      // 16
        "6MSkasaDragonImmune",         // 17
        "6MHismaDragonImmune",         // 18
        "4MSparazziDragonImmune",      // 19
        "4MSkasaDragonImmune",         // 20
        "4MHismaDragonImmune",         // 21
        "StrongSparazziDragonDamage",  // 22
        "StrongSkasaDragonDamage",     // 23
        "StrongHismaDragonDamage"      // 24
    ];
    private static readonly string[] MonsterTypes = ["bakal", "sparazzi", "skasa", "hisma", "basilisk", "blona",
        "gerda", "nympha", "swan", "steich", "eclair", "brute", "steel dragon", "zamir", "routund", "normal monsters"];
    private sealed record Pool(int Count, ImmutableArray<(sbyte Id, int Weight)> Main,
        ImmutableArray<(sbyte Id, int Weight)> Additional);
    private sealed record Entry(uint Partner, Pool Normal, Pool Hard);
    private readonly ImmutableDictionary<uint, Entry> _entries;
    private readonly ImmutableArray<uint> _durations;

    private Client110BakalMonsterBuffCatalog(ImmutableDictionary<uint, Entry> entries, ImmutableArray<uint> durations)
    {
        _entries = entries;
        _durations = durations;
    }

    public static Client110BakalMonsterBuffCatalog Load(PvfResourceProvider pvf)
    {
        string buffScript = pvf.ReadText(Root + "bakalbuff.cos", 65536);
        var durationsByName = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(buffScript, @"\[TYPE\]\s*`([^`]+)`(?:(?!\[TYPE\]).)*?\[DURATION\]\s*(\d+)", RegexOptions.Singleline))
        {
            durationsByName.Add(match.Groups[1].Value, uint.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        if (durationsByName.Count != NoBuff)
            throw new InvalidDataException("Bakal buff count does not match the client table");

        var names = new Dictionary<string, sbyte>(NoBuff, StringComparer.Ordinal);
        var durations = ImmutableArray.CreateBuilder<uint>(NoBuff);
        for (int i = 0; i < ClientBuffOrder.Length; i++)
        {
            string typeName = ClientBuffOrder[i];
            if (!durationsByName.TryGetValue(typeName, out uint duration))
                throw new InvalidDataException($"Bakal buff '{typeName}' is missing from bakalbuff.cos");
            names.Add(typeName, checked((sbyte)i));
            durations.Add(duration);
        }

        string monsterScript = pvf.ReadText(Root + "bakalmonster.cos", 65536);
        var entries = ImmutableDictionary.CreateBuilder<uint, Entry>();
        foreach (Match match in Regex.Matches(monsterScript, @"\[MONSTER INFO\](.*?)\[/MONSTER INFO\]", RegexOptions.Singleline))
        {
            string text = match.Groups[1].Value;
            string Field(string tag) => Regex.Match(text, @"\[" + tag + @"\]\s*`([^`]+)`").Groups[1].Value;
            uint id = MonsterId(Field("MONSTER TYPE"));
            string check = Field("BUFF CHECK");
            uint partner = check == "none" ? 0u : MonsterId(check);
            entries.Add(id, new(partner, ReadPool(""), ReadPool("HARD ")));

            Pool ReadPool(string prefix)
            {
                string count = Regex.Match(text, @"\[" + prefix + @"BUFF COUNT\]\s*(\d+)").Groups[1].Value;
                if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int draws))
                    throw new InvalidDataException($"Bakal monster {id} is missing its buff count");
                var main = ReadWeights(prefix + "BUFF LIST");
                var additional = ReadWeights(prefix + "ADDITIONAL BUFF LIST");
                if (draws > main.Length || draws + (additional.IsEmpty ? 0 : 1) > 3)
                    throw new InvalidDataException($"Bakal monster {id} has an invalid buff slot count");
                return new(draws, main, additional);
            }

            ImmutableArray<(sbyte Id, int Weight)> ReadWeights(string tag)
            {
                var block = Regex.Match(text, @"\[" + tag + @"\](.*?)\[/" + tag + @"\]", RegexOptions.Singleline);
                if (!block.Success) return [];
                const string rowPattern = @"`([^`]+)`\s+(\d+)";
                string rows = block.Groups[1].Value;
                if (Regex.Replace(rows, rowPattern, "").Trim().Length != 0)
                    throw new InvalidDataException($"Bakal monster {id} has invalid buff weights");
                var parsed = Regex.Matches(rows, rowPattern).Select(row =>
                    (Id: names[row.Groups[1].Value], Weight: int.Parse(row.Groups[2].Value, CultureInfo.InvariantCulture))).ToImmutableArray();
                if (parsed.IsEmpty || parsed.Any(row => row.Weight <= 0) || parsed.Select(row => row.Id).Distinct().Count() != parsed.Length)
                    throw new InvalidDataException($"Bakal monster {id} has an invalid buff pool");
                return parsed;
            }
        }
        if (entries.Count != MonsterTypes.Length || entries.Any(pair =>
                pair.Value.Partner != 0 && entries[pair.Value.Partner].Partner != pair.Key))
            throw new InvalidDataException("Bakal monster buff table is incomplete or has inconsistent partner rows");
        return new(entries.ToImmutable(), durations.ToImmutable());
    }

    public uint PartnerOf(uint type) => _entries.TryGetValue(type, out var entry) ? entry.Partner : 0;

    public uint Duration(uint buff) => _durations[checked((int)buff)];

    public (sbyte Buff0, sbyte Buff1, sbyte Buff2) Draw(uint type, bool hard, sbyte excluded = NoBuff,
        Func<int, int>? random = null)
    {
        if (!_entries.TryGetValue(type, out var entry)) return (NoBuff, NoBuff, NoBuff);
        random ??= Random.Shared.Next;
        var pool = hard ? entry.Hard : entry.Normal;
        var available = pool.Main.Where(row => row.Id != excluded).ToList();
        Span<sbyte> result = [NoBuff, NoBuff, NoBuff];
        for (int i = 0; i < pool.Count; i++)
        {
            var selected = Pick(available, random);
            result[i] = selected;
            available.RemoveAll(row => row.Id == selected);
        }
        if (!pool.Additional.IsEmpty)
            result[pool.Count] = Pick(pool.Additional, random);
        return (result[0], result[1], result[2]);
    }

    private static sbyte Pick(IReadOnlyList<(sbyte Id, int Weight)> rows, Func<int, int> random)
    {
        int total = rows.Sum(row => row.Weight);
        int value = random(total);
        if (value < 0 || value >= total) throw new InvalidDataException("Invalid Bakal buff draw");
        foreach (var row in rows)
        {
            value -= row.Weight;
            if (value < 0) return row.Id;
        }
        throw new InvalidDataException("Empty Bakal buff pool");
    }

    private static uint MonsterId(string name)
    {
        int index = Array.IndexOf(MonsterTypes, name);
        return index >= 0 ? (uint)index + 1 : throw new InvalidDataException($"Unknown Bakal monster type {name}");
    }
}

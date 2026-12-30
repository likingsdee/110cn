using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class Client110MonsterCollectionResourceLoader
{
    private readonly PvfResourceProvider? _pvf;
    private readonly ResourceIndex? _stackableIndex;
    private readonly ConcurrentDictionary<(uint BoosterId, uint FailDummyId), Client110MonsterDropTable?> _dropTableCache = new();

    public Client110MonsterCollectionCatalog Catalog { get; }

    public Client110MonsterCollectionResourceLoader(Client110MonsterCollectionCatalog catalog, PvfResourceProvider? pvf = null, ResourceIndex? stackableIndex = null)
    {
        Catalog = catalog;
        _pvf = pvf;
        _stackableIndex = stackableIndex;
    }

    public Client110MonsterDropTable? ResolveDropTable(int dropDataNo, uint dungeonId, byte difficulty)
    {
        if (Catalog.ResolveDropTable(dropDataNo, dungeonId, difficulty) is { } preloaded)
            return preloaded;
        if (Catalog.FindDropEntry(dropDataNo, dungeonId, difficulty) is not { } entry)
            return null;
        return _dropTableCache.GetOrAdd((entry.BoosterId, entry.FailDummyId), key =>
        {
            if (_pvf is null || _stackableIndex is null || !_stackableIndex.Entries.TryGetValue(key.BoosterId, out string? path))
                return null;
            try
            {
                string fullPath = LocalGameplayResourceText.Path(path, "stackable");
                string text = _pvf.ReadText(fullPath, _pvf.BudgetPolicy.MaxScriptBytes);
                return Client110MonsterCollectionResources.ParseDropBoosterTable(key.BoosterId, key.FailDummyId, text, Catalog.Pieces, Catalog.StackableToPieceNo);
            }
            catch
            {
                return null;
            }
        });
    }
}

public static class Client110MonsterCollectionResources
{
    public const string MonsterPath = "contents/2022/110levelextensionsystem/monstercollection/monster.cos";
    public const string PiecesPath = "contents/2022/110levelextensionsystem/monstercollection/pieces.cos";
    public const string GroupPath = "contents/2022/110levelextensionsystem/monstercollection/group.cos";
    public const string RewardsPath = "contents/2022/110levelextensionsystem/monstercollection/rewards.cos";
    public const string DropsPath = "contents/2022/110levelextensionsystem/monstercollection/drops.cos";

    public static Client110MonsterCollectionResourceLoader Load(PvfResourceProvider pvf)
    {
        int maxBytes = pvf.BudgetPolicy.MaxScriptBytes;
        string monsterText = pvf.ReadText(MonsterPath, maxBytes);
        string piecesText = pvf.ReadText(PiecesPath, maxBytes);
        string groupText = pvf.ReadText(GroupPath, maxBytes);
        string rewardsText = pvf.ReadText(RewardsPath, maxBytes);
        string dropsText = pvf.ReadText(DropsPath, maxBytes);
        var stackableIndex = pvf.ReadIndex("stackable", pvf.BudgetPolicy.MaxListBytes);

        var boosterCache = new Dictionary<uint, string?>();
        string? ReadBooster(uint itemId)
        {
            if (itemId == 0) return null;
            if (boosterCache.TryGetValue(itemId, out string? cached)) return cached;
            string? text = null;
            if (stackableIndex.Entries.TryGetValue(itemId, out string? path))
            {
                try { text = pvf.ReadText(LocalGameplayResourceText.Path(path, "stackable"), maxBytes); }
                catch { text = null; }
            }
            boosterCache[itemId] = text;
            return text;
        }

        var catalog = Parse(monsterText, piecesText, groupText, rewardsText, dropsText, ReadBooster, preloadDropBoosters: false);
        string? raid;
        try { raid = pvf.ReadText("contents/2022/bakalraid/etc/bakal.etc", maxBytes); }
        catch (FileNotFoundException) { raid = null; }
        if (raid is not null)
            catalog = catalog with { BakalReward = ParseBakalReward(raid, catalog, ReadBooster) };
        return new Client110MonsterCollectionResourceLoader(catalog, pvf, stackableIndex);
    }

    // Machine Revolution has no per-kill drops.cos entries. Its raid draws from a single weighted piece booster.
    internal static Client110BakalPieceReward? ParseBakalReward(string raid, Client110MonsterCollectionCatalog catalog,
        Func<uint, string?> readBooster)
    {
        var values = LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(raid, "MONSTER PIECE REWARD"));
        if (values.IsEmpty) return null;
        if (values.Length != 2 || values[0] is < 1 or > 255 || values[1] <= 0
            || readBooster((uint)values[1]) is not { } text
            || ParseDropBoosterTable((uint)values[1], 0, text, catalog.Pieces, catalog.StackableToPieceNo) is not { } pool
            || pool.Candidates.Sum(c => c.Weight) != pool.TotalWeight
            || pool.Candidates.Any(c => !catalog.Monsters.TryGetValue(c.CollectionNo, out var monster) || monster.GroupNo != 13))
            throw new InvalidDataException("Invalid Bakal MONSTER PIECE REWARD pool");
        return new(values[0], pool);
    }

    public static Client110MonsterCollectionCatalog Parse(
        string monsterText,
        string piecesText,
        string groupText,
        string rewardsText,
        string dropsText,
        Func<uint, string?>? readBoosterText = null,
        bool preloadDropBoosters = true)
    {
        var monsters = ImmutableDictionary.CreateBuilder<int, Client110MonsterDefinition>();
        var dungeonMonsterMap = new Dictionary<(uint DungeonId, uint MonsterCode), List<int>>();

        foreach (Match m in Regex.Matches(monsterText, @"\[collection\](.*?)\[/collection\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string body = m.Groups[1].Value;
            if (!TryReadInt(body, "no", out int no)) continue;
            TryReadInt(body, "group no", out int groupNo);
            TryReadInt(body, "drop item data unique no", out int dropDataNo);

            var grades = ImmutableArray.CreateBuilder<Client110MonsterGradeRequirement>();
            var gMatch = Regex.Match(body, @"\[grades\](.*?)\[/grades\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (gMatch.Success)
            {
                foreach (string line in gMatch.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var toks = ParseInts(line);
                    if (toks.Count >= 3)
                        grades.Add(new(toks[0], toks[1], toks[2]));
                }
            }

            var monsterCodes = ImmutableHashSet.CreateBuilder<uint>();
            var monMatch = Regex.Match(body, @"\[monsters\](.*?)\[/monsters\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (monMatch.Success)
            {
                foreach (uint code in ParseUints(monMatch.Groups[1].Value))
                    if (code > 0) monsterCodes.Add(code);
            }

            var dungeonIds = ImmutableHashSet.CreateBuilder<uint>();
            var dgnMatch = Regex.Match(body, @"\[dungeons\](.*?)\[/dungeons\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (dgnMatch.Success)
            {
                foreach (uint dgnId in ParseUints(dgnMatch.Groups[1].Value))
                    if (dgnId > 0) dungeonIds.Add(dgnId);
            }

            var def = new Client110MonsterDefinition(no, groupNo, dropDataNo, grades.ToImmutable(), monsterCodes.ToImmutable(), dungeonIds.ToImmutable());
            monsters[no] = def;

            foreach (uint dgnId in def.DungeonIds)
            {
                foreach (uint code in def.MonsterCodes)
                {
                    var key = (dgnId, code);
                    if (!dungeonMonsterMap.TryGetValue(key, out var list))
                        dungeonMonsterMap[key] = list = [];
                    if (!list.Contains(no))
                        list.Add(no);
                }
            }
        }

        var pieces = ImmutableDictionary.CreateBuilder<int, Client110MonsterPieceDefinition>();
        var piecesByCollection = new Dictionary<int, List<Client110MonsterPieceDefinition>>();
        var stackableToPiece = ImmutableDictionary.CreateBuilder<uint, int>();

        foreach (Match m in Regex.Matches(piecesText, @"\[piece\](.*?)\[/piece\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string body = m.Groups[1].Value;
            if (!TryReadInt(body, "no", out int no)) continue;
            TryReadInt(body, "grades", out int grade);
            TryReadInt(body, "collection no", out int collectionNo);

            var linkedIds = ImmutableArray.CreateBuilder<uint>();
            var linkedMatch = Regex.Match(body, @"\[linked stackable item index\]([^\r\n\[]+)", RegexOptions.IgnoreCase);
            if (linkedMatch.Success)
            {
                foreach (uint itemId in ParseUints(linkedMatch.Groups[1].Value))
                {
                    if (itemId == 0) continue;
                    linkedIds.Add(itemId);
                    stackableToPiece[itemId] = no;
                }
            }

            uint refineBoosterId = 0, failDummyId = 0, succDummyId = 0, greatDummyId = 0, superDummyId = 0;
            int refineReturnRate = 0, refineCost = 0;
            var refineMatch = Regex.Match(body, @"\[refine\](.*?)\[/refine\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (refineMatch.Success)
            {
                string rb = refineMatch.Groups[1].Value;
                var rewMatch = Regex.Match(rb, @"\[reward item index\]([^\r\n\[]+)", RegexOptions.IgnoreCase);
                if (rewMatch.Success)
                {
                    var ids = ParseUints(rewMatch.Groups[1].Value);
                    if (ids.Count >= 1) refineBoosterId = ids[0];
                    if (ids.Count >= 2) failDummyId = ids[1];
                    if (ids.Count >= 3) succDummyId = ids[2];
                    if (ids.Count >= 4) greatDummyId = ids[3];
                    if (ids.Count >= 5) superDummyId = ids[4];
                }
                TryReadInt(rb, "return cost rate", out refineReturnRate);
                TryReadInt(rb, "cost", out refineCost);
            }

            int decReturnRate = 0, decCost = 0;
            var decMatch = Regex.Match(body, @"\[decomposition\](.*?)\[/decomposition\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (decMatch.Success)
            {
                string db = decMatch.Groups[1].Value;
                TryReadInt(db, "lower grade item return rate", out decReturnRate);
                TryReadInt(db, "cost", out decCost);
            }

            var refineWeights = ParseRefineWeights(
                refineBoosterId, failDummyId, succDummyId, greatDummyId, superDummyId,
                refineBoosterId > 0 ? readBoosterText?.Invoke(refineBoosterId) : null);

            var piece = new Client110MonsterPieceDefinition(
                no, grade, collectionNo, linkedIds.ToImmutable(),
                refineBoosterId, failDummyId, succDummyId, greatDummyId, superDummyId,
                refineReturnRate, refineCost, decReturnRate, decCost, refineWeights);
            pieces[no] = piece;
            if (!piecesByCollection.TryGetValue(collectionNo, out var plist))
                piecesByCollection[collectionNo] = plist = [];
            plist.Add(piece);
        }

        var rewardsByGroup = new Dictionary<int, ImmutableArray<Client110MonsterGroupRewardStep>>();
        foreach (Match m in Regex.Matches(rewardsText, @"\[reward\](.*?)\[/reward\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string body = m.Groups[1].Value;
            if (!TryReadInt(body, "group no", out int groupNo)) continue;
            var valMatch = Regex.Match(body, @"\[values\](.*?)\[/values\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!valMatch.Success) continue;
            var steps = ImmutableArray.CreateBuilder<Client110MonsterGroupRewardStep>();
            ushort stepNo = 1;
            foreach (string line in valMatch.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var toks = ParseUints(line);
                if (toks.Count >= 3 && toks[1] > 0 && toks[2] > 0)
                {
                    steps.Add(new(stepNo++, checked((int)toks[0]), toks[1], toks[2]));
                }
            }
            if (steps.Count > 0)
                rewardsByGroup[groupNo] = steps.ToImmutable();
        }

        var groups = ImmutableDictionary.CreateBuilder<int, Client110MonsterGroupDefinition>();
        var groupInfoMatch = Regex.Match(groupText, @"\[group info\](.*)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        string groupSearchSpace = groupInfoMatch.Success ? groupInfoMatch.Groups[1].Value : groupText;
        foreach (Match m in Regex.Matches(groupSearchSpace, @"\[group\](.*?)\[/group\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string body = m.Groups[1].Value;
            if (!TryReadInt(body, "no", out int groupNo)) continue;
            TryReadInt(body, "reward no", out int rewardNo);
            var colNos = ImmutableArray.CreateBuilder<int>();
            var colMatch = Regex.Match(body, @"\[collection no\](.*?)\[/collection no\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (colMatch.Success)
            {
                foreach (int c in ParseInts(colMatch.Groups[1].Value))
                    if (c > 0) colNos.Add(c);
            }
            int rewardKey = rewardNo > 0 ? rewardNo : groupNo;
            var steps = rewardsByGroup.TryGetValue(rewardKey, out var foundSteps)
                ? foundSteps
                : rewardsByGroup.TryGetValue(groupNo, out var fallbackSteps) ? fallbackSteps : ImmutableArray<Client110MonsterGroupRewardStep>.Empty;
            groups[groupNo] = new Client110MonsterGroupDefinition(groupNo, rewardKey, colNos.ToImmutable(), steps);
        }

        var piecesImmutable = pieces.ToImmutable();
        var stackableImmutable = stackableToPiece.ToImmutable();

        var dropEntries = ImmutableDictionary.CreateBuilder<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropEntry>();
        var dropTables = ImmutableDictionary.CreateBuilder<(int DropDataNo, uint DungeonId, byte Difficulty), Client110MonsterDropTable>();
        foreach (Match m in Regex.Matches(dropsText, @"\[drop item\](.*?)\[/drop item\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string body = m.Groups[1].Value;
            if (!TryReadInt(body, "no", out int dropDataNo)) continue;
            var valMatch = Regex.Match(body, @"\[values\](.*?)\[/values\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!valMatch.Success) continue;
            foreach (string line in valMatch.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var toks = ParseUints(line);
                if (toks.Count < 4) continue;
                uint dgnId = toks[0];
                byte diff = (byte)Math.Min(255u, toks[1]);
                uint boosterId = toks[2];
                uint failId = toks[3];
                var key = (dropDataNo, dgnId, diff);
                dropEntries[key] = new Client110MonsterDropEntry(boosterId, failId);
                if (preloadDropBoosters && readBoosterText is not null && readBoosterText(boosterId) is { } bText)
                {
                    var table = ParseDropBoosterTable(boosterId, failId, bText, piecesImmutable, stackableImmutable);
                    if (table is not null)
                        dropTables[key] = table;
                }
            }
        }

        return new Client110MonsterCollectionCatalog(
            monsters.ToImmutable(),
            piecesImmutable,
            piecesByCollection.ToImmutableDictionary(kv => kv.Key, kv => kv.Value.OrderBy(p => p.Grade).ToImmutableArray()),
            stackableImmutable,
            groups.ToImmutable(),
            dungeonMonsterMap.ToImmutableDictionary(kv => kv.Key, kv => kv.Value.ToImmutableArray()),
            dropEntries.ToImmutable(),
            dropTables.ToImmutable());
    }

    internal static ImmutableArray<Client110MonsterRefineOutcome> ParseRefineWeights(
        uint boosterId,
        uint failDummyId,
        uint succDummyId,
        uint greatDummyId,
        uint superDummyId,
        string? boosterText)
    {
        if (boosterId == 0 || string.IsNullOrWhiteSpace(boosterText))
            return ImmutableArray<Client110MonsterRefineOutcome>.Empty;
        var entries = ParseBoosterEtcEntries(boosterText);
        if (entries.Count == 0)
            return ImmutableArray<Client110MonsterRefineOutcome>.Empty;

        var result = ImmutableArray.CreateBuilder<Client110MonsterRefineOutcome>();
        foreach (var (itemId, weight) in entries)
        {
            if (weight <= 0) continue;
            if (itemId == failDummyId) result.Add(new(0, weight));
            else if (itemId == succDummyId) result.Add(new(1, weight));
            else if (itemId == greatDummyId) result.Add(new(2, weight));
            else if (itemId == superDummyId) result.Add(new(3, weight));
        }
        return result.ToImmutable();
    }

    internal static Client110MonsterDropTable? ParseDropBoosterTable(
        uint boosterId,
        uint failDummyId,
        string boosterText,
        ImmutableDictionary<int, Client110MonsterPieceDefinition> pieces,
        ImmutableDictionary<uint, int> stackableToPiece)
    {
        var entries = ParseBoosterEtcEntries(boosterText);
        if (entries.Count == 0)
            return null;

        int totalWeight = 0;
        var candidates = ImmutableArray.CreateBuilder<Client110MonsterDropCandidate>();
        foreach (var (itemId, weight) in entries)
        {
            if (weight <= 0) continue;
            totalWeight = checked(totalWeight + weight);
            if (itemId == failDummyId)
                continue;
            if (stackableToPiece.TryGetValue(itemId, out int pieceNo) && pieces.TryGetValue(pieceNo, out var piece))
                candidates.Add(new(piece.CollectionNo, pieceNo, itemId, weight));
        }
        return totalWeight > 0 ? new Client110MonsterDropTable(boosterId, failDummyId, totalWeight, candidates.ToImmutable()) : null;
    }

    // [booster info] ... [etc] <drawCount> (<itemId> <weight> <count>)... [/etc]
    private static List<(uint ItemId, int Weight)> ParseBoosterEtcEntries(string boosterText)
    {
        var result = new List<(uint, int)>();
        var boosterMatch = Regex.Match(boosterText, @"\[booster info\](.*?)\[/booster info\]", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        string searchSpace = boosterMatch.Success ? boosterMatch.Groups[1].Value : boosterText;
        foreach (Match etcMatch in Regex.Matches(searchSpace, @"\[etc\](.*?)\[/etc\]", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var nums = ParseUints(etcMatch.Groups[1].Value);
            if (nums.Count < 4 || nums[0] == 0)
                continue;
            for (int i = 1; i + 2 < nums.Count; i += 3)
            {
                if (nums[i] > 0 && nums[i + 1] > 0)
                    result.Add((nums[i], checked((int)Math.Min(int.MaxValue, nums[i + 1]))));
            }
        }
        return result;
    }

    private static bool TryReadInt(string text, string tag, out int value)
    {
        var m = Regex.Match(text, @"\[" + Regex.Escape(tag) + @"\]\s*(-?\d+)", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        value = 0;
        return false;
    }

    private static List<int> ParseInts(string text)
    {
        var result = new List<int>();
        foreach (Match m in Regex.Matches(text, @"-?\d+"))
            if (int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                result.Add(v);
        return result;
    }

    private static List<uint> ParseUints(string text)
    {
        var result = new List<uint>();
        foreach (Match m in Regex.Matches(text, @"\b\d+\b"))
            if (uint.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v))
                result.Add(v);
        return result;
    }
}

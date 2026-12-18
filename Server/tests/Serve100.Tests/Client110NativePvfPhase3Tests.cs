using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110NativePvfPhase3Tests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Phase3 Client110SupplementalCatalog loads repository Server/Data/110CN independent drops and epic 105/110 options", SupplementalCatalogLoadsRepositoryDataAndDegradesWhenMissing);
        yield return ("110CN Phase3 ResourceBudgetPolicy.Client110 enforces 110CN limits and preserves Default100 negative guards", ResourceBudgetPolicyClient110BoundariesAndDefault100Guard);
        yield return ("110CN Phase3 Client110EntryPackets serializes Archer job 16 roster/town frames and rejects job 17", Client110EntryPacketsArcherJob16AndJob17Guard);
        yield return ("110CN Phase3 LocalCharacterTemplates.Parse accepts Archer job 16 and LocalProgressionCatalog.ParseThresholds supports 110/150 curves", CharacterTemplatesParseArcherAndProgressionThresholds110And150);
        yield return ("110CN Phase3 FoundationService 110CN legacy degradation logs warnings without breaking 100-cap strict fail-closed or Archer prewarm", FoundationServiceClient110DegradationPreserves100StrictBehaviorAndArcherPrewarm);
        yield return ("110CN Phase3 cross-version stale quest tolerance and Archer 110 progression preserve Default100 strictness", CrossVersionActiveQuestToleranceAndArcher110ProgressionRules);
    }

    public static async Task RunAsync()
    {
        foreach (var (_, run) in Cases())
            await run();
    }

    private static Task SupplementalCatalogLoadsRepositoryDataAndDegradesWhenMissing()
    {
        string repoDataDir = ResolveRepository110CnDataDirectory();
        Check.True(Directory.Exists(repoDataDir), "Repository Server/Data/110CN directory must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, Client110SupplementalCatalog.IndependentDropFileName)),
            "Server/Data/110CN/independent_drop_110.json must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, Client110SupplementalCatalog.EpicOptionsFileName)),
            "Server/Data/110CN/epic_105_110_options.json must exist");

        var catalog = Client110SupplementalCatalog.LoadFromDirectory(repoDataDir);
        Check.True(!catalog.IsEmpty, "Loaded 110CN supplemental catalog must not be empty");
        Check.True(catalog.HasIndependentDrops, "independent_drop_110.json must load");
        Check.True(catalog.HasEpicOptions, "epic_105_110_options.json must load");

        Check.Equal(Client110SupplementalCatalog.SupportedSchemaVersion, catalog.IndependentDrops.SchemaVersion);
        Check.Equal("client110", catalog.IndependentDrops.Profile);
        Check.True(catalog.IndependentDrops.Pools.Length >= 2, "Expected at least 2 independent drop pools");
        Check.True(catalog.IndependentDrops.TryGetPool(110001, out var normalPool) && normalPool is not null,
            "Pool 110001 (normal_110_materials) must exist");
        Check.Equal("normal_110_materials", normalPool!.Code);
        Check.Equal(10000L, normalPool.TotalWeight);
        Check.True(normalPool.Entries.Length >= 3, "Pool 110001 must define at least 3 entries");

        Check.True(catalog.IndependentDrops.TryGetPool(110002, out var advancedPool) && advancedPool is not null,
            "Pool 110002 (advanced_110_epic_105) must exist");
        Check.Equal("advanced_110_epic_105", advancedPool!.Code);
        Check.Equal(10000L, advancedPool.TotalWeight);
        Check.True(advancedPool.Entries.All(e => e.ItemId > 0 && e.Weight > 0 && e.MinCount >= 1 && e.MaxCount >= e.MinCount),
            "All drop entries must have positive itemId, weight and valid count range");

        Check.Equal(Client110SupplementalCatalog.SupportedSchemaVersion, catalog.EpicOptions.SchemaVersion);
        Check.Equal("client110", catalog.EpicOptions.Profile);
        Check.Equal(4, catalog.EpicOptions.OptionSlotCount);
        Check.Equal(80, catalog.EpicOptions.MaxOptionLevel);
        Check.Equal(80, catalog.EpicOptions.LevelCurve.Length);
        Check.True(catalog.EpicOptions.TryGetLevel(1, out var lv1) && lv1 is not null && lv1.RequiredExp == 0,
            "Option level 1 must require 0 exp");
        Check.True(catalog.EpicOptions.TryGetLevel(80, out var lv80) && lv80 is not null && lv80.RequiredExp > 0,
            "Option level 80 must require positive exp");
        Check.True(catalog.EpicOptions.FeedingCoefficients.NormalTransferRate > 0
            && catalog.EpicOptions.FeedingCoefficients.NormalTransferRate <= catalog.EpicOptions.FeedingCoefficients.PerfectTransferRate,
            "Feeding transfer rates must be ordered and positive");
        for (int i = 1; i < catalog.EpicOptions.LevelCurve.Length; i++)
        {
            var prev = catalog.EpicOptions.LevelCurve[i - 1];
            var curr = catalog.EpicOptions.LevelCurve[i];
            Check.Equal(prev.Level + 1, curr.Level);
            Check.True(curr.RequiredExp >= prev.RequiredExp, "Epic option requiredExp must be monotonic");
        }

        string missingDir = Path.Combine(
            string.IsNullOrWhiteSpace(Program.Work) ? Path.GetTempPath() : Program.Work,
            "missing-110cn-phase3-" + Guid.NewGuid().ToString("N"));
        var empty = Client110SupplementalCatalog.LoadFromDirectory(missingDir);
        Check.True(ReferenceEquals(Client110SupplementalCatalog.Empty, empty) && empty.IsEmpty,
            "Missing 110CN supplemental directory must degrade to Empty");

        return Task.CompletedTask;
    }

    private static Task ResourceBudgetPolicyClient110BoundariesAndDefault100Guard()
    {
        var client110 = ResourceBudgetPolicy.Client110;
        Check.True(client110.IsClient110, "Client110 must set IsClient110=true");
        Check.Equal("client110", client110.ProfileName);
        Check.Equal((byte)16, client110.MaxJobId);
        Check.Equal((ushort)110, client110.MaxLevel);
        Check.Equal(8 * 1024 * 1024, client110.MaxListBytes);
        Check.Equal(4 * 1024 * 1024, client110.MaxScriptBytes);
        Check.Equal(4 * 1024 * 1024, client110.MaxCommerceTextBytes);
        Check.Equal("list/character.lst", client110.ProbeScriptPath);
        Check.True(client110.IsSupportedJob(0) && client110.IsSupportedJob(15) && client110.IsSupportedJob(16),
            "Client110 must support jobs 0..16 including Archer");
        Check.True(!client110.IsSupportedJob(17), "Client110 must reject job 17");
        Check.True(!client110.IsSupportedLevel(0) && client110.IsSupportedLevel(1) && client110.IsSupportedLevel(110),
            "Client110 must support levels 1..110");
        Check.True(!client110.IsSupportedLevel(111), "Client110 must reject level 111");

        var default100 = ResourceBudgetPolicy.Default100;
        Check.True(!default100.IsClient110, "Default100 must set IsClient110=false");
        Check.Equal("client100", default100.ProfileName);
        Check.Equal((byte)15, default100.MaxJobId);
        Check.Equal((ushort)100, default100.MaxLevel);
        Check.Equal(1024 * 1024, default100.MaxListBytes);
        Check.Equal(1024 * 1024, default100.MaxScriptBytes);
        Check.True(default100.IsSupportedJob(0) && default100.IsSupportedJob(15), "Default100 must support jobs 0..15");
        Check.True(!default100.IsSupportedJob(16), "Default100 must reject Archer job 16");
        Check.True(!default100.IsSupportedLevel(0) && default100.IsSupportedLevel(100), "Default100 must support levels 1..100");
        Check.True(!default100.IsSupportedLevel(101), "Default100 must reject level 101");

        Check.Equal(client110, ResourceBudgetPolicy.ForVersion("110"));
        Check.Equal(client110, ResourceBudgetPolicy.ForVersion("110CN"));
        Check.Equal(default100, ResourceBudgetPolicy.ForVersion("100"));
        Check.Equal(default100, ResourceBudgetPolicy.ForVersion(null));
        Check.Throws<ArgumentException>(() => ResourceBudgetPolicy.ForVersion("115"));

        return Task.CompletedTask;
    }

    private static Task Client110EntryPacketsArcherJob16AndJob17Guard()
    {
        static LocalCharacterView BuildHero(ushort id, string name, byte job, byte level, byte growType)
        {
            byte[] stats = new byte[LocalEntryPackets.StatsBytes];
            stats[84] = 100;
            return new LocalCharacterView(id, name, job, level, growType, 1700000000u, stats, TutorialDone: true,
                Town: 38, Area: 1, X: 450, Y: 234, Direction: 5, AreaState: 3)
            {
                ServerGroup = 1,
                Channel = 19,
                ShowcasePosition = 1
            };
        }

        const string archerName = "Archer110"; // 9 ASCII bytes in GB18030
        var archer = BuildHero(16, archerName, job: 16, level: 110, growType: 1);

        // 1) Roster (N2 Mode 2) accepts Archer job=16, level=110.
        byte[] roster = Client110EntryPackets.Roster([archer]);
        Check.Equal((byte)2, roster[0]);
        Check.Equal((byte)1, roster[1]);
        // Header(15B) + index(2B) + DSTR(4B len + 9B ASCII) + rename(1B) + purchasedRename(1B) = offset 32
        Check.Equal((byte)16, roster[32]);
        Check.Equal((byte)1, roster[33]);
        Check.Equal((byte)110, roster[34]);

        // 2) Town entry frames (N2 Mode 0, N2 Mode 1, ACK4 Select, N23 Area, N24 Town) accept Archer job=16.
        byte[] mode0 = Client110EntryPackets.Mode0(archer);
        Check.Equal((byte)0, mode0[0]);
        // Header(5B) + raw(196B) + id(2B) + DSTR(4B + 9B) = offset 216
        Check.Equal((byte)16, mode0[216]);
        Check.Equal((byte)1, mode0[217]);
        Check.Equal((byte)110, mode0[218]);

        byte[] mode1 = Client110EntryPackets.Mode1(archer);
        Check.Equal((byte)1, mode1[0]);
        // Header(5B) + raw(61B) = offset 66 -> character ID
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(mode1.AsSpan(66, 2)));

        byte[] select = Client110EntryPackets.Select(archer);
        Check.Equal((byte)1, select[0]);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(select.AsSpan(9, 2)));

        byte[] area = Client110EntryPackets.Area(archer);
        Check.Equal(16, area.Length);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(area.AsSpan(0, 2)));

        byte[] town = Client110EntryPackets.Town(archer);
        Check.Equal(19, town.Length);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(town.AsSpan(10, 2)));

        // 3) Create options, CreateAccepted and Position accept job=16 with 12B standard payload.
        byte[] create12 = [0, 0, 0, 0, 0, 0, 255, 0, 1, 0, 0, 0];
        Check.True(Client110EntryPackets.IsSupportedCreateOptions(16, create12), "Client110 must allow Archer job=16 creation options");
        Check.Equal((byte)1, Client110EntryPackets.ReadCreateGrowType(16, create12));
        byte[] createAccepted = Client110EntryPackets.CreateAccepted(archer);
        Check.Equal((byte)1, createAccepted[0]);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(createAccepted.AsSpan(1, 2)));
        byte[] pos = Client110EntryPackets.Position(archer);
        Check.Equal(9, pos.Length);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(pos.AsSpan(0, 2)));

        // 4) Negative guard: job=17 must still be rejected by Client110EntryPackets, and 100-cap LocalEntryPackets still rejects job=16.
        var invalidJob17 = BuildHero(17, "Invalid17", job: 17, level: 110, growType: 0);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.CreateAccepted(invalidJob17));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Position(invalidJob17));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Roster([invalidJob17]));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode0(invalidJob17));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode1(invalidJob17));
        Check.True(!Client110EntryPackets.IsSupportedCreateOptions(17, create12), "Client110 must reject job=17 creation options");
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadCreateGrowType(17, create12));
        Check.Throws<ProtocolException>(() => LocalEntryPackets.Roster([archer]));

        return Task.CompletedTask;
    }

    private static Task CharacterTemplatesParseArcherAndProgressionThresholds110And150()
    {
        const string archerChr = """
            [initial value]
            [HP MAX] 95
            [MP MAX] 65
            [physical attack] 11.5
            [physical defense] 10
            [magical attack] 12
            [magical defense] 11
            [fire resistance] 0
            [water resistance] 0
            [dark resistance] 0
            [light resistance] 0
            [inventory limit] 100
            [move speed] 100
            [weight] 55
            [growtype 1]
            [HP MAX] 5
            [MP MAX] 3.5
            [physical attack] 0.3
            [physical defense] 0.35
            [magical attack] 0.35
            [magical defense] 0.25
            """;

        var parsed = LocalCharacterTemplates.Parse(16, archerChr);
        Check.Equal((byte)16, parsed.Job);
        Check.Equal(950L + 9800L, parsed.Stats.Get("hp_max"));
        Check.Equal(650L + 10500L, parsed.Stats.Get("mp_max"));
        Check.Equal(115L, parsed.Stats.Get("strength"));
        Check.Equal(100L, parsed.Stats.Get("vitality"));
        Check.Equal(120L, parsed.Stats.Get("intelligence"));
        Check.Equal(110L, parsed.Stats.Get("spirit"));
        Check.Equal(64, parsed.SourceHash.Length);

        static string BuildExpText(int levels)
        {
            var values = new string[levels];
            for (int lv = 1; lv <= levels; lv++)
            {
                long exp = lv <= 90
                    ? lv * 20_000_000L
                    : 2_200_000_000L + (lv - 90L) * 400_000_000L;
                values[lv - 1] = exp.ToString(CultureInfo.InvariantCulture);
            }
            return string.Join('\n', values);
        }

        string text110 = BuildExpText(110);
        string text150 = BuildExpText(150);

        var curve110 = LocalProgressionCatalog.ParseThresholds(text110, 110);
        Check.Equal(110, curve110.Length);
        Check.Equal(20_000_000L, curve110[0]);
        Check.Equal(2_200_000_000L + 20L * 400_000_000L, curve110[109]);

        var curve150Capped110 = LocalProgressionCatalog.ParseThresholds(text150, 110);
        Check.Equal(110, curve150Capped110.Length);
        Check.Equal(curve110[109], curve150Capped110[109]);

        var curve150Full = LocalProgressionCatalog.ParseThresholds(text150, 150);
        Check.Equal(150, curve150Full.Length);
        Check.Equal(2_200_000_000L + 60L * 400_000_000L, curve150Full[149]);

        // Default 100-cap overload remains strictly capped at 100 rows.
        var curveDefault100 = LocalProgressionCatalog.ParseThresholds(text150);
        Check.Equal(100, curveDefault100.Length);
        Check.Equal(2_200_000_000L + 10L * 400_000_000L, curveDefault100[99]);

        // Negative guards: truncated curve for 110 cap, non-monotonic curve, negative value, and unsupported maxLevel < 100.
        Check.Throws<InvalidDataException>(() => LocalProgressionCatalog.ParseThresholds(BuildExpText(108), 110));
        Check.Throws<InvalidDataException>(() => LocalProgressionCatalog.ParseThresholds(text110 + "\n10", 150));
        Check.Throws<InvalidDataException>(() => LocalProgressionCatalog.ParseThresholds("-1\n" + text110, 110));
        Check.Throws<ArgumentOutOfRangeException>(() => LocalProgressionCatalog.ParseThresholds(text110, 99));

        return Task.CompletedTask;
    }

    private static Task FoundationServiceClient110DegradationPreserves100StrictBehaviorAndArcherPrewarm()
    {
        var logger = new TestLogCapture();

        // 1) 100-cap mode (isClient110=false) MUST stay strictly fail-closed and emit zero skip warnings.
        Check.Throws<InvalidDataException>(() => FoundationService.TryRunLegacyCatalog(
            isClient110: false, logger, "Midsummer2021", () => throw new InvalidDataException("missing 2021 midsummer")));
        Check.Throws<FileNotFoundException>(() => FoundationService.TryRunLegacyCatalog(
            isClient110: false, logger, "EvildomWar", () => throw new FileNotFoundException("missing evildom")));
        Check.Throws<InvalidOperationException>(() => FoundationService.RunLegacyCatalog<uint[]>(
            isClient110: false, logger, "Midsummer2021", () => throw new InvalidOperationException("not registered"), []));
        Check.Equal(0, logger.Entries.Count);

        // 2) 110CN mode (isClient110=true) degrades expected PVF-incompatibility exceptions cleanly with Warning logs.
        bool midsummerRan = FoundationService.TryRunLegacyCatalog(
            isClient110: true, logger, "Midsummer2021", () => throw new FileNotFoundException("live/event/chn/2021 missing"));
        Check.True(!midsummerRan, "110CN TryRunLegacyCatalog must return false when skipped");

        uint[] summerRoots = FoundationService.RunLegacyCatalog<uint[]>(
            isClient110: true, logger, "Midsummer2021", () => throw new InvalidDataException("100-cap schema mismatch"), []);
        Check.Equal(0, summerRoots.Length);

        LocalAdventureEconomyCatalog? adventureEconomy = FoundationService.RunLegacyCatalog<LocalAdventureEconomyCatalog?>(
            isClient110: true, logger, "AdventureEconomy", () => throw new InvalidOperationException("arad changed"), null);
        Check.True(adventureEconomy is null, "110CN RunLegacyCatalog must return null fallback on skip");

        Check.Equal(3, logger.Entries.Count);
        Check.True(logger.Entries.All(e => e.Level == LogLevel.Warning && e.Message.Contains("Client110LegacyCatalogSkipped", StringComparison.Ordinal)),
            "Every 110CN legacy skip must emit a Warning containing Client110LegacyCatalogSkipped");
        Check.True(logger.Entries[0].Message.Contains("Midsummer2021", StringComparison.Ordinal),
            "Skip warning must identify catalog name");
        Check.True(logger.Entries[2].Message.Contains("AdventureEconomy", StringComparison.Ordinal),
            "Skip warning must identify AdventureEconomy");

        // Healthy legacy catalog succeeds normally without logging warnings.
        int countBeforeSuccess = logger.Entries.Count;
        Check.True(FoundationService.TryRunLegacyCatalog(isClient110: true, logger, "HealthyCatalog", () => { }),
            "Healthy catalog must return true");
        Check.Equal(42, FoundationService.RunLegacyCatalog(isClient110: true, logger, "HealthyCatalog", () => 42, 0));
        Check.Equal(countBeforeSuccess, logger.Entries.Count);

        // 3) Unknown / fatal errors MUST NEVER be silently swallowed even under 110CN.
        Check.Throws<OperationCanceledException>(() => FoundationService.TryRunLegacyCatalog(
            isClient110: true, logger, "EvildomChallenge", () => throw new OperationCanceledException()));
        Check.Throws<ArgumentException>(() => FoundationService.RunLegacyCatalog(
            isClient110: true, logger, "Fate", () => throw new ArgumentException("unexpected bug"), 0));

        // 4) Prewarm job count automatically includes Archer (job 16 -> 17 jobs) under Client110 and stays 16 under Default100.
        string tempDir = CreateTempDirectory();
        try
        {
            string pvfPath = Path.Combine(tempDir, "minimal_prewarm.pvf");
            File.WriteAllBytes(pvfPath, BuildMinimalSyntheticArchive("list/character.lst", "0 `character/swordman/swordman.chr`\n16 `character/archer/archer.chr`\n"));

            using var provider100 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Default100);
            using var provider110 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Client110);
            using var stubProvider = new StubResourceProvider();

            Check.Equal(16, FoundationService.ResolvePrewarmJobCount(provider100));
            Check.Equal(17, FoundationService.ResolvePrewarmJobCount(provider110));
            Check.Equal(16, FoundationService.ResolvePrewarmJobCount(stubProvider));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private sealed class SyntheticQuestCatalog(bool tolerateCrossVersion) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public System.Collections.Immutable.ImmutableArray<LocalQuestDefinition> All => [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
        public bool TolerateCrossVersionActive => tolerateCrossVersion;
    }

    private sealed class SyntheticProgressionCatalog(byte maxLevel, byte maxJob) : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => maxLevel;
        public byte EffectiveMaxJob => maxJob;
        public long ThresholdForNext(byte level) => level * 1000L;
        public ushort SkillPointsAtLevel(byte level) => 10;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private static Task CrossVersionActiveQuestToleranceAndArcher110ProgressionRules()
    {
        var baseStats = new LocalCharacterStats(System.Collections.Immutable.ImmutableDictionary<string, long>.Empty
            .Add("hp_max", 10000).Add("mp_max", 10000));
        var staleActive = new LocalActiveQuest(new string('A', 64), [1u], System.Collections.Immutable.ImmutableHashSet<string>.Empty);
        var gameplay = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            Quests = LocalQuestState.Empty with
            {
                Active = System.Collections.Immutable.ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3145, staleActive)
            }
        };
        var hero = new LocalCharacter(1, 0, "LegacyHero", 0, 100, 1, 1, baseStats, 38, 1, 450, 234, 5, 0, new string('B', 64))
        {
            Gameplay = gameplay
        };
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 1, []);
        var evidence = new LocalQuestDungeonEvent("k1", 3, LocalQuestDungeonEventKind.MonsterKilled, 100, MonsterKind: 1, MapId: 1, Difficulty: 0);

        // 100-cap default MUST throw on missing/mismatched active quest definition.
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.AdvanceDungeon(hero, assets, evidence, new SyntheticQuestCatalog(false)));
        // 110CN cross-version tolerance skips stale legacy quests cleanly without aborting combat.
        var advanced = LocalQuestsRules.AdvanceDungeon(hero, assets, evidence, new SyntheticQuestCatalog(true));
        Check.Equal(1, advanced.Gameplay.Quests.Active.Count);

        // 100-cap progression rejects Archer job 16 and caps at level 100.
        var prog100 = new SyntheticProgressionCatalog(100, 15);
        var prog110 = new SyntheticProgressionCatalog(110, 16);
        Check.Throws<InvalidDataException>(() => LocalProgressionRules.AddExperience(16, 1, baseStats, LocalProgressionState.Empty, 1000, prog100));
        var archerUp = LocalProgressionRules.AddExperience(16, 109, baseStats, LocalProgressionState.Empty with { Experience = 108_000 }, 2000, prog110);
        Check.Equal((byte)110, archerUp.Level);

        return Task.CompletedTask;
    }

    private static string ResolveRepository110CnDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Program.Root))
        {
            string fromRoot = Path.Combine(Program.Root, "Data", "110CN");
            if (Directory.Exists(fromRoot))
                return fromRoot;
        }

        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start))
                continue;
            var current = new DirectoryInfo(start);
            for (int depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
            {
                string direct = Path.Combine(current.FullName, "Data", "110CN");
                if (Directory.Exists(direct))
                    return direct;
                string underServer = Path.Combine(current.FullName, "Server", "Data", "110CN");
                if (Directory.Exists(underServer))
                    return underServer;
            }
        }

        return Path.Combine(Program.Root, "Data", "110CN");
    }

    private sealed class TestLogCapture : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class StubResourceProvider : IResourceProvider
    {
        public ResourceProbe Probe(string path) => new("stub", 0, path, 0, new string('0', 64));
        public byte[] Read(string path, int maximumBytes) => [];
        public void Dispose() { }
    }

    private static byte[] BuildMinimalSyntheticArchive(string fullPath, string content)
    {
        int slash = fullPath.LastIndexOf('/');
        string dir = slash >= 0 ? fullPath[..slash] : "";
        string file = slash >= 0 ? fullPath[(slash + 1)..] : fullPath;
        byte[] body = Encoding.UTF8.GetBytes(content);

        var poolA = new List<byte> { 0 };
        var poolW = new List<byte> { 0, 0 };

        int AddUtf16(string value)
        {
            int byteOffset = poolW.Count;
            poolW.AddRange(Encoding.Unicode.GetBytes(value));
            poolW.Add(0);
            poolW.Add(0);
            return byteOffset | 1;
        }

        int nameOffset = AddUtf16(file);
        int dirOffset = AddUtf16(dir);

        byte[] table = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(0, 4), nameOffset);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(4, 4), dirOffset);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(8, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(12, 4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(16, 4), body.Length);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(20, 4), 0);

        byte[] chunk = Crypt("mAIn", ZlibCompress(body), 0x269EC3u);
        byte[] groups = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(groups.AsSpan(0, 4), chunk.Length);

        byte[] BuildPoolRecord(string key, uint mask, byte[] rawBytes)
        {
            byte[] encoded = Crypt(key, ZlibCompress(rawBytes), 0x269EC9u);
            byte[] record = new byte[8 + encoded.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0, 4), unchecked((uint)encoded.Length) ^ mask);
            encoded.CopyTo(record, 8);
            return record;
        }

        byte[] strARecord = BuildPoolRecord("stAs", 0xE7ADF7EAu, poolA.ToArray());
        byte[] strWRecord = BuildPoolRecord("stWs", 0xB8DEA7ACu, poolW.ToArray());
        byte[] names = new byte[8 + strARecord.Length + strWRecord.Length];
        strARecord.CopyTo(names, 8);
        strWRecord.CopyTo(names, 8 + strARecord.Length);

        byte[] header = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), 0x69706B6Eu);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32, 4), chunk.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44, 4), names.Length);

        byte[] encHeader = Crypt("iNfO", header, 0x269EC3u);
        byte[] encGroups = Crypt("Gidx", groups, 0x269EC3u);

        byte[] archive = new byte[encHeader.Length + table.Length + names.Length + encGroups.Length + chunk.Length];
        int cursor = 0;
        encHeader.CopyTo(archive, cursor); cursor += encHeader.Length;
        table.CopyTo(archive, cursor); cursor += table.Length;
        names.CopyTo(archive, cursor); cursor += names.Length;
        encGroups.CopyTo(archive, cursor); cursor += encGroups.Length;
        chunk.CopyTo(archive, cursor);
        return archive;
    }

    private static byte[] ZlibCompress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static byte[] Crypt(string key, byte[] raw, uint magic)
    {
        uint seed = unchecked(0x339E9711u * key[0] + 0x393u * (key[3] + 0x393u * (key[2] + 0x393u * key[1])));
        byte[] result = (byte[])raw.Clone();
        for (int at = 0; at < result.Length; at += 4)
        {
            uint first = unchecked(0x343FDu * seed + magic);
            seed = unchecked(0x343FDu * first + magic);
            uint mask = (first & 0xFFFF0000u) + (seed >> 16);
            for (int offset = 0; offset < 4 && at + offset < result.Length; offset++)
                result[at + offset] ^= (byte)(mask >> (offset * 8));
        }
        return result;
    }

    private static string CreateTempDirectory()
    {
        string baseDir = string.IsNullOrWhiteSpace(Program.Work) ? Path.GetTempPath() : Program.Work;
        string dir = Path.Combine(baseDir, "client110-phase3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

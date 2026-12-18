using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

public static class Client110ResourcesPhase2Tests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Phase2 PvfArchive directory cache indexes and reads shared-directory UTF-16 entries identically", PvfArchiveDirectoryCacheConsistency);
        yield return ("110CN Phase2 LocalSkillCatalog rejects Archer job 16 under Default100 and loads job 16 under Client110", LocalSkillCatalogJob16VersionBoundary);
        yield return ("110CN Phase2 LocalProgressionCatalog keeps EffectiveMaxLevel 100 on Default100 and loads 150-row exptable with EffectiveMaxLevel 110 on Client110", LocalProgressionCatalogLevel110Boundary);
        yield return ("110CN Phase2 TownNpcPlacements falls back from gate_seria.map to (r)/(f)/gate_seria_0 under Client110 without weakening Default100", TownNpcPlacementsClient110SeriaGateFallback);
        yield return ("110CN Phase2 Client110SupplementalCatalog loads repository Server/Data/110CN tables and degrades cleanly when absent", Client110SupplementalCatalogLoadsRepositoryData);
        yield return ("110CN Phase2 Client110SupplementalCatalog rejects invalid schemaVersion, negative weights and non-monotonic growth curves", Client110SupplementalCatalogRejectsInvalidConfig);
    }

    private static Task PvfArchiveDirectoryCacheConsistency()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var entries = new List<SyntheticEntry>();

            // 24 files sharing the exact same UTF-16 directory offset ("equipment/character/archer").
            for (int i = 0; i < 24; i++)
            {
                string fileName = string.Create(CultureInfo.InvariantCulture, $"bow_{i:D2}.equ");
                string body = string.Create(CultureInfo.InvariantCulture, $"archer-equipment-payload-{i:D2}");
                entries.Add(new SyntheticEntry("equipment/character/archer", fileName, Encoding.UTF8.GetBytes(body), 0, UseUtf16: true));
            }

            // Shared unnormalized UTF-16 directory offset containing "./" and backslashes.
            for (int i = 0; i < 8; i++)
            {
                string fileName = string.Create(CultureInfo.InvariantCulture, $"skill_{i:D2}.skl");
                string body = string.Create(CultureInfo.InvariantCulture, $"archer-skill-payload-{i:D2}");
                entries.Add(new SyntheticEntry("./skill\\archer\\sub", fileName, Encoding.UTF8.GetBytes(body), 0, UseUtf16: true));
            }

            // Root-level file (empty directory), relative parent segment in name, and duplicate path (first entry must win).
            entries.Add(new SyntheticEntry("", "root_manifest.lst", Encoding.UTF8.GetBytes("root-payload"), 0, UseUtf16: true));
            entries.Add(new SyntheticEntry("list/nested", "../resolved.lst", Encoding.UTF8.GetBytes("resolved-parent-payload"), 0, UseUtf16: true));
            entries.Add(new SyntheticEntry("equipment/character/archer", "bow_00.equ", Encoding.UTF8.GetBytes("duplicate-must-not-shadow-first"), 0, UseUtf16: true));

            string pvfPath = Path.Combine(tempDir, "shared_dirs_utf16.pvf");
            File.WriteAllBytes(pvfPath, BuildSyntheticArchive(entries, deduplicateDirectories: true));

            using var archive = PvfArchive.Open(pvfPath);
            Check.Equal("client100_nkpi", archive.Format);
            Check.Equal(entries.Count, archive.FileCount);

            // Confirm shared UTF-16 directory offsets are genuinely deduplicated in the table.
            int sharedDirOffset = archive.Items[0].DirectoryOffset;
            Check.True((sharedDirOffset & 1) != 0, "Shared directory offset must point to UTF-16 _strW pool");
            for (int i = 1; i < 24; i++)
                Check.Equal(sharedDirOffset, archive.Items[i].DirectoryOffset);

            // Verify every file resolves to the exact index, path and payload bytes.
            for (int i = 0; i < 24; i++)
            {
                string expectedPath = string.Create(CultureInfo.InvariantCulture, $"equipment/character/archer/bow_{i:D2}.equ");
                int idx = archive.Find(expectedPath);
                Check.Equal(i, idx);
                Check.Equal(i, archive.Find(expectedPath.ToUpperInvariant().Replace('/', '\\')));
                Check.Equal(expectedPath, archive.GetPath(idx));
                Check.Equal(string.Create(CultureInfo.InvariantCulture, $"archer-equipment-payload-{i:D2}"), archive.ReadText(idx));
            }

            for (int i = 0; i < 8; i++)
            {
                string expectedPath = string.Create(CultureInfo.InvariantCulture, $"skill/archer/sub/skill_{i:D2}.skl");
                int idx = archive.Find(expectedPath);
                Check.Equal(24 + i, idx);
                Check.Equal(expectedPath, archive.GetPath(idx));
                Check.Equal(string.Create(CultureInfo.InvariantCulture, $"archer-skill-payload-{i:D2}"), archive.ReadText(idx));
            }

            int rootIdx = archive.Find("root_manifest.lst");
            Check.Equal(32, rootIdx);
            Check.Equal("root_manifest.lst", archive.GetPath(rootIdx));
            Check.Equal("root-payload", archive.ReadText(rootIdx));

            int parentResolvedIdx = archive.Find("list/resolved.lst");
            Check.Equal(33, parentResolvedIdx);
            Check.Equal("list/resolved.lst", archive.GetPath(parentResolvedIdx));
            Check.Equal("resolved-parent-payload", archive.ReadText(parentResolvedIdx));

            // Duplicate entry at the tail must not overwrite index 0.
            Check.Equal(0, archive.Find("equipment/character/archer/bow_00.equ"));
            Check.Equal("archer-equipment-payload-00", archive.ReadText(archive.Find("equipment/character/archer/bow_00.equ")));
            Check.Equal(-1, archive.Find("equipment/character/archer/missing.equ"));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task LocalSkillCatalogJob16VersionBoundary()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            const string skillList = "0 `SwordmanSkill.lst`\n16 `ArcherSkill.lst`\n";
            const string swordmanSkillList = "10 `swordman/slash.skl`\n";
            const string archerSkillList = "101 `archer/rapidshot.skl`\n102 `archer/muse_chord.skl`\n";
            const string activeSkillScript = """
                [type]
                `[active]`
                [required level]
                1
                [required level range]
                2
                [maximum level]
                10
                [purchase cost]
                20
                """;
            const string branchSkillScript = """
                [type]
                `[active]`
                [required level]
                15
                [required level range]
                2
                [maximum level]
                10
                [purchase cost]
                25
                """;
            const string characterList = "0 `Character/Swordman/Swordman.chr`\n16 `Character/Archer/Archer.chr`\n";
            const string swordmanChr = """
                [initial value]
                [HP MAX] 100
                [MP MAX] 50
                [physical attack] 10
                [physical defense] 12
                [magical attack] 11
                [magical defense] 13
                [skill]
                10 1 1
                [/skill]
                [growtype 1]
                [HP MAX] 5
                [MP MAX] 3
                [physical attack] 0.25
                [physical defense] 0.4
                [magical attack] 0.3
                [magical defense] 0.2
                [skill]
                10 1 1
                [/skill]
                [growtype name]
                `Swordman` `WeaponMaster`
                [/growtype name]
                """;
            const string archerChr = """
                [initial value]
                [HP MAX] 95
                [MP MAX] 65
                [physical attack] 11
                [physical defense] 10
                [magical attack] 12
                [magical defense] 11
                [skill]
                101 1 1
                [/skill]
                [growtype 1]
                [HP MAX] 4.5
                [MP MAX] 3.5
                [physical attack] 0.3
                [physical defense] 0.35
                [magical attack] 0.35
                [magical defense] 0.25
                [skill]
                101 1 1
                [/skill]
                [growtype 2]
                [HP MAX] 5.5
                [MP MAX] 4.0
                [physical attack] 0.35
                [physical defense] 0.4
                [magical attack] 0.4
                [magical defense] 0.3
                [skill]
                102 1 15
                [/skill]
                [growtype name]
                `Archer` `Muse` `Traveler`
                [/growtype name]
                """;

            var entries = new[]
            {
                Entry("skill/skilllist.lst", skillList),
                Entry("skill/SwordmanSkill.lst", swordmanSkillList),
                Entry("skill/ArcherSkill.lst", archerSkillList),
                Entry("skill/swordman/slash.skl", activeSkillScript),
                Entry("skill/archer/rapidshot.skl", activeSkillScript),
                Entry("skill/archer/muse_chord.skl", branchSkillScript),
                Entry("list/character.lst", characterList),
                Entry("Character/Swordman/Swordman.chr", swordmanChr),
                Entry("Character/Archer/Archer.chr", archerChr)
            };

            string pvfPath = Path.Combine(tempDir, "skills_17jobs.pvf");
            File.WriteAllBytes(pvfPath, BuildSyntheticArchive(entries));

            // 1) Default100 must strictly keep MaxJobId == 15 and reject job 16.
            using (var provider100 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Default100))
            {
                var catalog100 = new LocalSkillCatalog(provider100);
                Check.Equal(1, catalog100.Prepare([0]));
                Check.True(catalog100.Get(0, 10) is not null, "Default100 must prepare job 0");
                Check.Throws<InvalidDataException>(() => catalog100.Prepare([16]));
            }

            // 2) Client110 must allow job 16 (Archer) while still rejecting job 17.
            using (var provider110 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                var catalog110 = new LocalSkillCatalog(provider110);
                Check.Equal(3, catalog110.Prepare([0, 16]));

                var rapidShot = catalog110.Get(16, 101);
                var museChord = catalog110.Get(16, 102);
                Check.True(rapidShot is not null && rapidShot.Active && rapidShot.FreeLevel == 1, "Archer initial skill 101 must load");
                Check.True(museChord is not null && museChord.RequiredLevel == 15, "Archer branch skill 102 must load");

                var initial = catalog110.Initial(16);
                Check.Equal(1, initial.Length);
                Check.Equal((ushort)101, initial[0].Id);
                Check.Equal((byte)1, initial[0].Level);
                Check.True(catalog110.SupportsBranch(16, 1), "Archer branch 1 (Muse) must be supported");
                Check.Throws<InvalidDataException>(() => catalog110.Prepare([17]));
            }
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task LocalProgressionCatalogLevel110Boundary()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Build a 150-level native binary experience table (DataType = 1, Type 0 + Type 9 high/low words),
            // matching 110CN character/exptable.tbl semantics.
            long[] expRows = new long[150];
            for (int level = 1; level <= 150; level++)
            {
                expRows[level - 1] = level <= 90
                    ? (long)level * 20_000_000L
                    : 2_200_000_000L + (long)(level - 90) * 400_000_000L;
            }
            byte[] binaryExpTable = EncodeExperienceTableTokens(expRows);

            string spTable = "[sp table]\n"
                + string.Join('\n', Enumerable.Range(1, 110).Select(lv => string.Create(CultureInfo.InvariantCulture, $"{lv} {(lv >= 91 ? 270 : lv * 2)}")))
                + "\n[/sp table]\n[tp table]\n"
                + string.Join('\n', Enumerable.Range(50, 51).Select(lv => string.Create(CultureInfo.InvariantCulture, $"{lv} 1")))
                + "\n[/tp table]";

            const string growUp = "[grow up change lv]\n15 49\n[/grow up change lv]\n[grow up change gold]\n10000 20000\n[/grow up change gold]";
            string honorLevel = "[honor expert exp table]\n"
                + string.Join(' ', Enumerable.Range(1, 305).Select(n => string.Create(CultureInfo.InvariantCulture, $"{n} `{(ulong)n * 1_000_000UL}`")))
                + "\n[/honor expert exp table]";

            const string characterList = "0 `Character/Swordman/Swordman.chr`\n16 `Character/Archer/Archer.chr`\n";
            const string growthChr = """
                [initial value]
                [HP MAX] 100
                [MP MAX] 50
                [physical attack] 10
                [physical defense] 12
                [magical attack] 11
                [magical defense] 13
                [growtype 1]
                [HP MAX] 5
                [MP MAX] 3
                [physical attack] 0.25
                [physical defense] 0.4
                [magical attack] 0.3
                [magical defense] 0.2
                """;

            var entries = new[]
            {
                new SyntheticEntry("character", "exptable.tbl", binaryExpTable, 1, UseUtf16: true),
                Entry("etc/sptable.etc", spTable),
                Entry("character/growup.etc", growUp),
                Entry("etc/honorlevel.etc", honorLevel),
                Entry("list/character.lst", characterList),
                Entry("Character/Swordman/Swordman.chr", growthChr),
                Entry("Character/Archer/Archer.chr", growthChr)
            };

            string pvfPath = Path.Combine(tempDir, "progression_150rows.pvf");
            File.WriteAllBytes(pvfPath, BuildSyntheticArchive(entries));

            // 1) Default100 retains EffectiveMaxLevel == 100 and clamps thresholds at 100.
            using (var provider100 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Default100))
            {
                var catalog100 = new LocalProgressionCatalog(provider100);
                Check.Equal(100, catalog100.EffectiveMaxLevel);
                Check.Equal(1, catalog100.Prepare([0]));
                Check.Equal(expRows[98], catalog100.ThresholdForNext(99));
                Check.Equal(expRows[99], catalog100.ThresholdForNext(100));
                Check.Equal(long.MaxValue, catalog100.ThresholdForNext(101));
                Check.Equal((ulong)expRows[98], catalog100.ExperiencePresentation!.MaximumExperience);
                Check.Throws<InvalidDataException>(() => catalog100.TraitPointsAtLevel(101));
            }

            // 2) Client110 exposes EffectiveMaxLevel == 110, reads thresholds up to 110, and supports Archer growth at level 110.
            using (var provider110 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                var catalog110 = new LocalProgressionCatalog(provider110);
                Check.Equal(110, catalog110.EffectiveMaxLevel);
                Check.Equal(2, catalog110.Prepare([0, 16]));
                Check.Equal(expRows[108], catalog110.ThresholdForNext(109));
                Check.Equal(expRows[109], catalog110.ThresholdForNext(110));
                Check.Equal(long.MaxValue, catalog110.ThresholdForNext(111));
                Check.Equal((ulong)expRows[108], catalog110.ExperiencePresentation!.MaximumExperience);
                Check.Equal((ushort)270, catalog110.SkillPointsAtLevel(110));
                Check.Equal((ushort)0, catalog110.TraitPointsAtLevel(110));

                var saved = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty);
                var stats110 = catalog110.Growth(16, 110, 0, saved);
                Check.Equal(checked((long)((100 + 109 * 5) * 10) + 9800), stats110.Get("hp_max"));
            }

            // 3) Direct ValidateThresholds boundary checks: Default100 requires >= 100; Client110 allows >= 109 and rejects <= 108.
            var rows109 = expRows.Take(109).ToImmutableArray();
            var rows108 = expRows.Take(108).ToImmutableArray();
            var rows99 = expRows.Take(99).ToImmutableArray();
            Check.Equal(109, LocalProgressionCatalog.ValidateThresholds(rows109, 110).Length);
            Check.Equal(expRows[108], LocalProgressionCatalog.ValidateThresholds(rows109, 110)[110 - 2]);
            Check.Throws<InvalidDataException>(() => LocalProgressionCatalog.ValidateThresholds(rows108, 110));
            Check.Throws<InvalidDataException>(() => LocalProgressionCatalog.ValidateThresholds(rows99));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task TownNpcPlacementsClient110SeriaGateFallback()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            const string mainScript = "[import script]\n`Common/Gate_Seria.map`\n";
            const string seria110Import = "[NPC]\n2 `[right]` 480 140 0 400001002 `[right]` 550 -55 0\n[/NPC]\n";
            string mainHash = new('A', 64);
            string import110Hash = new('C', 64);

            // 1) Default100 must NEVER probe (f)gate_seria.map or gate_seria_0.map.
            var defaultCandidates = TownNpcPlacements.SeriaImportCandidates(ResourceBudgetPolicy.Default100);
            Check.Equal(2, defaultCandidates.Count);
            Check.Equal("map/common/gate_seria.map", defaultCandidates[0]);
            Check.Equal("map/common/(r)gate_seria.map", defaultCandidates[1]);

            var probed100 = new List<string>();
            Check.Throws<FileNotFoundException>(() => TownNpcPlacements.ReadSeriaCommerce(
                TownNpcPlacements.SeriaRoomMap,
                mainScript,
                mainHash,
                path =>
                {
                    probed100.Add(path);
                    return path.Equals("map/common/gate_seria_0.map", StringComparison.OrdinalIgnoreCase)
                        ? (seria110Import, TownNpcPlacements.SeriaResourceHash)
                        : null;
                },
                ResourceBudgetPolicy.Default100));
            Check.Equal(2, probed100.Count);
            Check.Equal("map/common/gate_seria.map", probed100[0]);
            Check.Equal("map/common/(r)gate_seria.map", probed100[1]);

            // 2) Client110 probes in priority order: gate_seria.map -> (r)gate_seria.map -> (f)gate_seria.map -> gate_seria_0.map.
            var probedR = new List<string>();
            var resolvedR = TownNpcPlacements.ReadSeriaCommerce(
                TownNpcPlacements.SeriaRoomMap,
                mainScript,
                mainHash,
                path =>
                {
                    probedR.Add(path);
                    return path.Equals("map/common/(r)gate_seria.map", StringComparison.OrdinalIgnoreCase)
                        ? (seria110Import, import110Hash)
                        : null;
                },
                ResourceBudgetPolicy.Client110);
            Check.Equal(2, probedR.Count);
            Check.Equal("map/common/gate_seria.map", probedR[0]);
            Check.Equal("map/common/(r)gate_seria.map", probedR[1]);
            Check.Equal(1, resolvedR.Npcs.Length);
            Check.Equal(new TownNpcPlacements.Placement(2, 480, 140), resolvedR.Npcs[0]);

            var probedZero = new List<string>();
            var resolvedZero = TownNpcPlacements.ReadSeriaCommerce(
                TownNpcPlacements.SeriaRoomMap,
                mainScript,
                mainHash,
                path =>
                {
                    probedZero.Add(path);
                    return path.Equals("map/common/gate_seria_0.map", StringComparison.OrdinalIgnoreCase)
                        ? (seria110Import, import110Hash)
                        : null;
                },
                ResourceBudgetPolicy.Client110);
            Check.Equal(4, probedZero.Count);
            Check.Equal("map/common/gate_seria.map", probedZero[0]);
            Check.Equal("map/common/(r)gate_seria.map", probedZero[1]);
            Check.Equal("map/common/(f)gate_seria.map", probedZero[2]);
            Check.Equal("map/common/gate_seria_0.map", probedZero[3]);
            Check.Equal(1, resolvedZero.Npcs.Length);
            Check.Equal(new TownNpcPlacements.Placement(2, 480, 140), resolvedZero.Npcs[0]);
            Check.True(resolvedR.ResourceHash != resolvedZero.ResourceHash, "Combined resource hash must reflect the resolved fallback dependency path");

            // 3) End-to-end synthetic PVF load via PvfResourceProvider with Client110 policy when gate_seria.map is absent.
            string pvfPath = Path.Combine(tempDir, "seria_gate_110.pvf");
            File.WriteAllBytes(pvfPath, BuildSyntheticArchive([
                Entry(TownNpcPlacements.SeriaRoomMap, mainScript),
                Entry("map/common/gate_seria_0.map", seria110Import)
            ]));

            using (var provider110 = new PvfResourceProvider(pvfPath, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                string loadedMain = provider110.ReadText(TownNpcPlacements.SeriaRoomMap, provider110.BudgetPolicy.MaxScriptBytes);
                string loadedMainHash = provider110.Probe(TownNpcPlacements.SeriaRoomMap).Sha256;
                var fromProvider = TownNpcPlacements.ReadSeriaCommerce(provider110, TownNpcPlacements.SeriaRoomMap, loadedMain, loadedMainHash);
                Check.Equal(1, fromProvider.Npcs.Length);
                Check.Equal(new TownNpcPlacements.Placement(2, 480, 140), fromProvider.Npcs[0]);
            }

            // 4) Client110 still fails closed when all candidates are absent or when the fallback file contains conditional/cyclic imports.
            Check.Throws<FileNotFoundException>(() => TownNpcPlacements.ReadSeriaCommerce(
                TownNpcPlacements.SeriaRoomMap, mainScript, mainHash, _ => null, ResourceBudgetPolicy.Client110));
            Check.Throws<InvalidDataException>(() => TownNpcPlacements.ReadSeriaCommerce(
                TownNpcPlacements.SeriaRoomMap, mainScript, mainHash,
                path => path.Equals("map/common/gate_seria_0.map", StringComparison.OrdinalIgnoreCase)
                    ? (mainScript + seria110Import, import110Hash)
                    : null,
                ResourceBudgetPolicy.Client110));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task Client110SupplementalCatalogLoadsRepositoryData()
    {
        string repoDataDir = Path.Combine(Program.Root, "Data", "110CN");
        Check.True(Directory.Exists(repoDataDir), "Repository Server/Data/110CN directory must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, "README.md")), "Server/Data/110CN/README.md must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, Client110SupplementalCatalog.IndependentDropFileName)), "independent_drop_110.json must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, Client110SupplementalCatalog.EpicOptionsFileName)), "epic_105_110_options.json must exist");

        var catalog = Client110SupplementalCatalog.LoadFromDirectory(repoDataDir);
        Check.True(!catalog.IsEmpty, "Repository 110CN supplemental catalog must not be empty");
        Check.True(catalog.HasIndependentDrops, "Independent drop pools must load");
        Check.True(catalog.HasEpicOptions, "105/110 epic option growth table must load");

        Check.Equal(Client110SupplementalCatalog.SupportedSchemaVersion, catalog.IndependentDrops.SchemaVersion);
        Check.True(catalog.IndependentDrops.Pools.Length >= 2, "Repository drop table must define at least 2 pools");
        Check.True(catalog.IndependentDrops.TryGetPool(110001, out var normalPool) && normalPool is not null, "Normal 110 material pool 110001 must exist");
        Check.True(normalPool!.TotalWeight > 0 && normalPool.Entries.Length >= 3, "Normal pool must have positive total weight and entries");
        Check.True(catalog.IndependentDrops.TryGetPool(110002, out var advancedPool) && advancedPool is not null, "Advanced 110 epic pool 110002 must exist");
        Check.True(advancedPool!.TotalWeight > 0 && advancedPool.Entries.All(e => e.Weight >= 0 && e.MinCount >= 1 && e.MaxCount >= e.MinCount), "Every drop entry must satisfy weight and count invariants");

        Check.Equal(Client110SupplementalCatalog.SupportedSchemaVersion, catalog.EpicOptions.SchemaVersion);
        Check.Equal(4, catalog.EpicOptions.OptionSlotCount);
        Check.Equal(80, catalog.EpicOptions.MaxOptionLevel);
        Check.Equal(80, catalog.EpicOptions.LevelCurve.Length);
        Check.True(catalog.EpicOptions.TryGetLevel(1, out var level1) && level1 is not null && level1.RequiredExp == 0, "Option level 1 must require 0 exp");
        Check.True(catalog.EpicOptions.TryGetLevel(80, out var level80) && level80 is not null && level80.RequiredExp > 0, "Option level 80 must have positive exp");
        Check.True(catalog.EpicOptions.FeedingCoefficients.NormalTransferRate > 0
            && catalog.EpicOptions.FeedingCoefficients.NormalTransferRate <= catalog.EpicOptions.FeedingCoefficients.PerfectTransferRate,
            "Feeding transfer rates must stay ordered and positive");

        // Verify monotonic level curve end-to-end.
        for (int i = 1; i < catalog.EpicOptions.LevelCurve.Length; i++)
        {
            var prev = catalog.EpicOptions.LevelCurve[i - 1];
            var curr = catalog.EpicOptions.LevelCurve[i];
            Check.True(curr.Level > prev.Level, "Option growth level must strictly increase");
            Check.True(curr.RequiredExp >= prev.RequiredExp, "Option requiredExp must be monotonic");
        }

        // Missing or empty directory degrades cleanly to Empty.
        string baseWorkDir = string.IsNullOrWhiteSpace(Program.Work) ? Path.GetTempPath() : Program.Work;
        string missingDir = Path.Combine(baseWorkDir, "missing-110cn-supplemental-" + Guid.NewGuid().ToString("N"));
        var emptyCatalog = Client110SupplementalCatalog.LoadFromDirectory(missingDir);
        Check.True(ReferenceEquals(Client110SupplementalCatalog.Empty, emptyCatalog) && emptyCatalog.IsEmpty, "Missing directory must degrade safely to Empty");
        return Task.CompletedTask;
    }

    private static Task Client110SupplementalCatalogRejectsInvalidConfig()
    {
        // Invalid independent_drop_110.json payloads.
        const string validDropJson = """
            {
              "schemaVersion": 1,
              "profile": "client110",
              "pools": [
                {
                  "poolId": 110001,
                  "code": "sample_pool",
                  "name": "Sample",
                  "minDungeonLevel": 100,
                  "maxDungeonLevel": 110,
                  "rollCount": 1,
                  "entries": [
                    { "itemId": 1001, "name": "Beryl", "category": "material", "weight": 100, "minCount": 1, "maxCount": 3, "accountBound": false }
                  ]
                }
              ]
            }
            """;
        Check.Equal(1, Client110SupplementalCatalog.ParseIndependentDrops(validDropJson).Pools.Length);

        foreach (string invalidDrop in new[]
        {
            validDropJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal),
            validDropJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 0", StringComparison.Ordinal),
            validDropJson.Replace("\"weight\": 100", "\"weight\": -1", StringComparison.Ordinal),
            validDropJson.Replace("\"weight\": 100", "\"weight\": 0", StringComparison.Ordinal),
            validDropJson.Replace("\"minCount\": 1, \"maxCount\": 3", "\"minCount\": 4, \"maxCount\": 3", StringComparison.Ordinal),
            validDropJson.Replace("\"itemId\": 1001", "\"itemId\": 0", StringComparison.Ordinal),
            "{ not valid json"
        })
        {
            Check.Throws<InvalidDataException>(() => Client110SupplementalCatalog.ParseIndependentDrops(invalidDrop));
        }

        // Invalid epic_105_110_options.json payloads.
        const string validEpicJson = """
            {
              "schemaVersion": 1,
              "profile": "client110",
              "optionSlotCount": 4,
              "maxOptionLevel": 3,
              "feedingCoefficients": {
                "normalTransferRate": 0.3,
                "perfectTransferRate": 1.0,
                "sameEquipmentBonusRate": 1.0,
                "baseGoldCost": 50000,
                "baseBerylCost": 50,
                "perfectGoldMultiplier": 4.0,
                "perfectBerylMultiplier": 4.0
              },
              "levelCurve": [
                { "level": 1, "requiredExp": 0, "damageValueBonus": 100, "buffPowerBonus": 40, "fameBonus": 15 },
                { "level": 2, "requiredExp": 100, "damageValueBonus": 150, "buffPowerBonus": 60, "fameBonus": 25 },
                { "level": 3, "requiredExp": 250, "damageValueBonus": 200, "buffPowerBonus": 80, "fameBonus": 35 }
              ]
            }
            """;
        Check.Equal(3, Client110SupplementalCatalog.ParseEpicOptions(validEpicJson).LevelCurve.Length);

        foreach (string invalidEpic in new[]
        {
            validEpicJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99", StringComparison.Ordinal),
            validEpicJson.Replace("\"level\": 3, \"requiredExp\": 250", "\"level\": 2, \"requiredExp\": 250", StringComparison.Ordinal),
            validEpicJson.Replace("\"level\": 3, \"requiredExp\": 250", "\"level\": 3, \"requiredExp\": 50", StringComparison.Ordinal),
            validEpicJson.Replace("\"level\": 1, \"requiredExp\": 0", "\"level\": 1, \"requiredExp\": 10", StringComparison.Ordinal),
            validEpicJson.Replace("\"optionSlotCount\": 4", "\"optionSlotCount\": 5", StringComparison.Ordinal),
            validEpicJson.Replace("\"normalTransferRate\": 0.3", "\"normalTransferRate\": 1.5", StringComparison.Ordinal),
            validEpicJson.Replace("\"baseBerylCost\": 50", "\"baseBerylCost\": -5", StringComparison.Ordinal)
        })
        {
            Check.Throws<InvalidDataException>(() => Client110SupplementalCatalog.ParseEpicOptions(invalidEpic));
        }

        // LoadFromDirectory must also reject invalid files placed on disk rather than silently falling back to Empty.
        string tempDir = CreateTempDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, Client110SupplementalCatalog.IndependentDropFileName),
                validDropJson.Replace("\"weight\": 100", "\"weight\": -10", StringComparison.Ordinal));
            Check.Throws<InvalidDataException>(() => Client110SupplementalCatalog.LoadFromDirectory(tempDir));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private sealed record SyntheticEntry(string Directory, string FileName, byte[] Body, int DataType, bool UseUtf16);

    private static SyntheticEntry Entry(string fullPath, string text, bool useUtf16 = true)
    {
        int slash = fullPath.LastIndexOf('/');
        string dir = slash >= 0 ? fullPath[..slash] : "";
        string file = slash >= 0 ? fullPath[(slash + 1)..] : fullPath;
        return new SyntheticEntry(dir, file, Encoding.UTF8.GetBytes(text), 0, useUtf16);
    }

    private static byte[] EncodeExperienceTableTokens(IReadOnlyList<long> thresholds)
    {
        using var stream = new MemoryStream(thresholds.Count * 10);
        Span<byte> scalar = stackalloc byte[5];
        Span<byte> pair = stackalloc byte[10];
        foreach (long threshold in thresholds)
        {
            if (threshold <= int.MaxValue)
            {
                scalar[0] = 0;
                BinaryPrimitives.WriteInt32LittleEndian(scalar.Slice(1, 4), (int)threshold);
                stream.Write(scalar);
            }
            else
            {
                ulong value = checked((ulong)threshold);
                pair[0] = 9;
                BinaryPrimitives.WriteUInt32LittleEndian(pair.Slice(1, 4), (uint)(value >> 32));
                pair[5] = 9;
                BinaryPrimitives.WriteUInt32LittleEndian(pair.Slice(6, 4), (uint)(value & 0xFFFFFFFFUL));
                stream.Write(pair);
            }
        }
        return stream.ToArray();
    }

    private static byte[] BuildSyntheticArchive(IReadOnlyList<SyntheticEntry> entries, bool deduplicateDirectories = true)
    {
        var poolA = new List<byte> { 0 };
        var poolW = new List<byte> { 0, 0 };
        var utf16DirOffsets = new Dictionary<string, int>(StringComparer.Ordinal);
        var asciiDirOffsets = new Dictionary<string, int>(StringComparer.Ordinal);

        int AddAscii(string value)
        {
            int byteOffset = poolA.Count;
            poolA.AddRange(Encoding.ASCII.GetBytes(value));
            poolA.Add(0);
            return byteOffset * 2;
        }

        int AddUtf16(string value)
        {
            int byteOffset = poolW.Count;
            poolW.AddRange(Encoding.Unicode.GetBytes(value));
            poolW.Add(0);
            poolW.Add(0);
            return byteOffset | 1;
        }

        int AddDirectory(string dir, bool useUtf16)
        {
            if (useUtf16)
            {
                if (deduplicateDirectories && utf16DirOffsets.TryGetValue(dir, out int existing))
                    return existing;
                int added = AddUtf16(dir);
                if (deduplicateDirectories)
                    utf16DirOffsets[dir] = added;
                return added;
            }

            if (deduplicateDirectories && asciiDirOffsets.TryGetValue(dir, out int existingAscii))
                return existingAscii;
            int addedAscii = AddAscii(dir);
            if (deduplicateDirectories)
                asciiDirOffsets[dir] = addedAscii;
            return addedAscii;
        }

        var table = new byte[entries.Count * 24];
        var groups = new byte[entries.Count * 8];
        var chunks = new List<byte>();

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            int nameOffset = entry.UseUtf16 ? AddUtf16(entry.FileName) : AddAscii(entry.FileName);
            int dirOffset = AddDirectory(entry.Directory, entry.UseUtf16);

            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24, 4), nameOffset);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 4, 4), dirOffset);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 8, 4), i);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 12, 4), 0);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 16, 4), entry.Body.Length);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 20, 4), entry.DataType);

            chunks.AddRange(Crypt("mAIn", ZlibCompress(entry.Body), 0x269EC3u));
            BinaryPrimitives.WriteInt32LittleEndian(groups.AsSpan(i * 8, 4), chunks.Count);
        }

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
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), entries.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32, 4), chunks.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36, 4), entries.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44, 4), names.Length);

        byte[] encHeader = Crypt("iNfO", header, 0x269EC3u);
        byte[] encGroups = Crypt("Gidx", groups, 0x269EC3u);

        byte[] archive = new byte[encHeader.Length + table.Length + names.Length + encGroups.Length + chunks.Count];
        int cursor = 0;
        encHeader.CopyTo(archive, cursor); cursor += encHeader.Length;
        table.CopyTo(archive, cursor); cursor += table.Length;
        names.CopyTo(archive, cursor); cursor += names.Length;
        encGroups.CopyTo(archive, cursor); cursor += encGroups.Length;
        chunks.CopyTo(archive, cursor);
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
        string dir = Path.Combine(baseDir, "client110-res-p2-" + Guid.NewGuid().ToString("N"));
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

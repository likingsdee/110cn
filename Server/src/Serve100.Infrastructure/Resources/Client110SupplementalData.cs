using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Infrastructure.Resources;

public sealed record IndependentDrop110Entry(
    uint ItemId,
    string Name,
    string Category,
    int Weight,
    int MinCount,
    int MaxCount,
    bool AccountBound);

public sealed record IndependentDrop110Pool(
    int PoolId,
    string Code,
    string Name,
    int MinDungeonLevel,
    int MaxDungeonLevel,
    int RollCount,
    ImmutableArray<IndependentDrop110Entry> Entries)
{
    public long TotalWeight => Entries.IsDefault ? 0L : Entries.Sum(entry => (long)entry.Weight);
}

public sealed record IndependentDrop110Table(
    int SchemaVersion,
    string Profile,
    ImmutableArray<IndependentDrop110Pool> Pools)
{
    public static IndependentDrop110Table Empty { get; } = new(
        Client110SupplementalCatalog.SupportedSchemaVersion,
        "client110",
        ImmutableArray<IndependentDrop110Pool>.Empty);

    public bool TryGetPool(int poolId, [NotNullWhen(true)] out IndependentDrop110Pool? pool)
    {
        if (!Pools.IsDefault)
        {
            foreach (var candidate in Pools)
            {
                if (candidate.PoolId == poolId)
                {
                    pool = candidate;
                    return true;
                }
            }
        }

        pool = null;
        return false;
    }
}

public sealed record EpicOptionFeedingCoefficients(
    double NormalTransferRate,
    double PerfectTransferRate,
    double SameEquipmentBonusRate,
    long BaseGoldCost,
    int BaseBerylCost,
    double PerfectGoldMultiplier,
    double PerfectBerylMultiplier);

public sealed record EpicOptionLevelRow(
    int Level,
    long RequiredExp,
    int DamageValueBonus,
    int BuffPowerBonus,
    int FameBonus);

public sealed record Epic105110OptionsTable(
    int SchemaVersion,
    string Profile,
    int OptionSlotCount,
    int MaxOptionLevel,
    EpicOptionFeedingCoefficients FeedingCoefficients,
    ImmutableArray<EpicOptionLevelRow> LevelCurve)
{
    public static Epic105110OptionsTable Empty { get; } = new(
        Client110SupplementalCatalog.SupportedSchemaVersion,
        "client110",
        0,
        0,
        new EpicOptionFeedingCoefficients(0, 0, 0, 0, 0, 0, 0),
        ImmutableArray<EpicOptionLevelRow>.Empty);

    public bool TryGetLevel(int level, [NotNullWhen(true)] out EpicOptionLevelRow? row)
    {
        if (!LevelCurve.IsDefault)
        {
            foreach (var candidate in LevelCurve)
            {
                if (candidate.Level == level)
                {
                    row = candidate;
                    return true;
                }
            }
        }

        row = null;
        return false;
    }
}

/// <summary>
/// Strongly-typed immutable loader for server-owned 110CN supplemental JSON tables
/// (Server/Data/110CN/independent_drop_110.json and epic_105_110_options.json).
/// Missing directories or files degrade cleanly to <see cref="Empty"/>; present files
/// are validated strictly and fail closed with <see cref="InvalidDataException"/>.
/// </summary>
public sealed class Client110SupplementalCatalog
{
    public const int SupportedSchemaVersion = 1;
    public const int MaxTableFileBytes = 4 * 1024 * 1024;
    public const string IndependentDropFileName = "independent_drop_110.json";
    public const string EpicOptionsFileName = "epic_105_110_options.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    public static Client110SupplementalCatalog Empty { get; } = new(
        IndependentDrop110Table.Empty,
        Epic105110OptionsTable.Empty);

    public IndependentDrop110Table IndependentDrops { get; }
    public Epic105110OptionsTable EpicOptions { get; }
    public bool HasIndependentDrops => !IndependentDrops.Pools.IsDefaultOrEmpty;
    public bool HasEpicOptions => !EpicOptions.LevelCurve.IsDefaultOrEmpty;
    public bool IsEmpty => !HasIndependentDrops && !HasEpicOptions;

    private Client110SupplementalCatalog(
        IndependentDrop110Table independentDrops,
        Epic105110OptionsTable epicOptions)
    {
        IndependentDrops = independentDrops;
        EpicOptions = epicOptions;
    }

    public static Client110SupplementalCatalog LoadFromDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Empty;

        string dropPath = Path.Combine(directory, IndependentDropFileName);
        string epicPath = Path.Combine(directory, EpicOptionsFileName);

        bool hasDropFile = File.Exists(dropPath);
        bool hasEpicFile = File.Exists(epicPath);
        if (!hasDropFile && !hasEpicFile)
            return Empty;

        IndependentDrop110Table drops = hasDropFile
            ? ParseIndependentDrops(ReadBoundedFile(dropPath))
            : IndependentDrop110Table.Empty;
        Epic105110OptionsTable options = hasEpicFile
            ? ParseEpicOptions(ReadBoundedFile(epicPath))
            : Epic105110OptionsTable.Empty;

        return new Client110SupplementalCatalog(drops, options);
    }

    public static IndependentDrop110Table ParseIndependentDrops(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("110CN independent drop table JSON is empty.");

        IndependentDropDocumentDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<IndependentDropDocumentDto>(json, JsonOptions)
                ?? throw new InvalidDataException("110CN independent drop table JSON decoded to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("110CN independent drop table JSON is malformed.", ex);
        }

        if (dto.SchemaVersion != SupportedSchemaVersion)
            throw new InvalidDataException(
                $"Unsupported 110CN independent drop schemaVersion '{dto.SchemaVersion}'. Expected {SupportedSchemaVersion}.");

        string profile = RequireNonEmpty(dto.Profile, "independent drop profile");
        if (dto.Pools is null || dto.Pools.Count == 0)
            throw new InvalidDataException("110CN independent drop table requires at least one pool.");

        var seenPoolIds = new HashSet<int>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pools = ImmutableArray.CreateBuilder<IndependentDrop110Pool>(dto.Pools.Count);

        foreach (var poolDto in dto.Pools)
        {
            if (poolDto is null)
                throw new InvalidDataException("110CN independent drop pool entry cannot be null.");
            if (poolDto.PoolId <= 0 || !seenPoolIds.Add(poolDto.PoolId))
                throw new InvalidDataException($"Invalid or duplicate 110CN independent drop poolId '{poolDto.PoolId}'.");

            string code = RequireNonEmpty(poolDto.Code, "independent drop pool code");
            if (!seenCodes.Add(code))
                throw new InvalidDataException($"Duplicate 110CN independent drop pool code '{code}'.");

            string name = RequireNonEmpty(poolDto.Name, "independent drop pool name");
            if (poolDto.MinDungeonLevel < 1 || poolDto.MaxDungeonLevel < poolDto.MinDungeonLevel || poolDto.MaxDungeonLevel > 150)
                throw new InvalidDataException($"Invalid dungeon level range [{poolDto.MinDungeonLevel}, {poolDto.MaxDungeonLevel}] in pool '{code}'.");
            if (poolDto.RollCount <= 0)
                throw new InvalidDataException($"Invalid rollCount '{poolDto.RollCount}' in pool '{code}'.");
            if (poolDto.Entries is null || poolDto.Entries.Count == 0)
                throw new InvalidDataException($"110CN independent drop pool '{code}' requires at least one entry.");

            var entries = ImmutableArray.CreateBuilder<IndependentDrop110Entry>(poolDto.Entries.Count);
            long totalWeight = 0;

            foreach (var entryDto in poolDto.Entries)
            {
                if (entryDto is null)
                    throw new InvalidDataException($"Null drop entry in pool '{code}'.");
                if (entryDto.ItemId == 0)
                    throw new InvalidDataException($"Invalid itemId '0' in pool '{code}'.");
                if (entryDto.Weight < 0)
                    throw new InvalidDataException($"Negative drop weight '{entryDto.Weight}' for item '{entryDto.ItemId}' in pool '{code}'.");
                if (entryDto.MinCount <= 0 || entryDto.MaxCount < entryDto.MinCount)
                    throw new InvalidDataException($"Invalid count range [{entryDto.MinCount}, {entryDto.MaxCount}] for item '{entryDto.ItemId}' in pool '{code}'.");

                string entryName = RequireNonEmpty(entryDto.Name, "independent drop entry name");
                string category = RequireNonEmpty(entryDto.Category, "independent drop entry category");
                totalWeight = checked(totalWeight + entryDto.Weight);

                entries.Add(new IndependentDrop110Entry(
                    entryDto.ItemId,
                    entryName,
                    category,
                    entryDto.Weight,
                    entryDto.MinCount,
                    entryDto.MaxCount,
                    entryDto.AccountBound));
            }

            if (totalWeight <= 0)
                throw new InvalidDataException($"110CN independent drop pool '{code}' must have positive total weight.");

            pools.Add(new IndependentDrop110Pool(
                poolDto.PoolId,
                code,
                name,
                poolDto.MinDungeonLevel,
                poolDto.MaxDungeonLevel,
                poolDto.RollCount,
                entries.MoveToImmutable()));
        }

        return new IndependentDrop110Table(dto.SchemaVersion, profile, pools.MoveToImmutable());
    }

    public static Epic105110OptionsTable ParseEpicOptions(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("110CN epic options table JSON is empty.");

        EpicOptionsDocumentDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<EpicOptionsDocumentDto>(json, JsonOptions)
                ?? throw new InvalidDataException("110CN epic options table JSON decoded to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("110CN epic options table JSON is malformed.", ex);
        }

        if (dto.SchemaVersion != SupportedSchemaVersion)
            throw new InvalidDataException(
                $"Unsupported 110CN epic options schemaVersion '{dto.SchemaVersion}'. Expected {SupportedSchemaVersion}.");

        string profile = RequireNonEmpty(dto.Profile, "epic options profile");
        if (dto.OptionSlotCount is < 1 or > 4)
            throw new InvalidDataException($"Invalid 110CN optionSlotCount '{dto.OptionSlotCount}'. Expected 1..4.");
        if (dto.MaxOptionLevel is < 1 or > 200)
            throw new InvalidDataException($"Invalid 110CN maxOptionLevel '{dto.MaxOptionLevel}'.");
        if (dto.FeedingCoefficients is null)
            throw new InvalidDataException("110CN epic options table requires feedingCoefficients.");

        var coeffDto = dto.FeedingCoefficients;
        if (!IsFinitePositive(coeffDto.NormalTransferRate)
            || !IsFinitePositive(coeffDto.PerfectTransferRate)
            || !IsFinitePositive(coeffDto.SameEquipmentBonusRate)
            || coeffDto.NormalTransferRate > coeffDto.PerfectTransferRate
            || coeffDto.BaseGoldCost < 0
            || coeffDto.BaseBerylCost < 0
            || !IsFiniteNonNegative(coeffDto.PerfectGoldMultiplier)
            || !IsFiniteNonNegative(coeffDto.PerfectBerylMultiplier))
        {
            throw new InvalidDataException("110CN epic options feedingCoefficients are invalid.");
        }

        if (dto.LevelCurve is null || dto.LevelCurve.Count == 0)
            throw new InvalidDataException("110CN epic options table requires a non-empty levelCurve.");

        var curve = ImmutableArray.CreateBuilder<EpicOptionLevelRow>(dto.LevelCurve.Count);
        int previousLevel = 0;
        long previousExp = -1;

        foreach (var rowDto in dto.LevelCurve)
        {
            if (rowDto is null)
                throw new InvalidDataException("110CN epic options levelCurve row cannot be null.");
            if (rowDto.Level <= previousLevel || rowDto.Level > dto.MaxOptionLevel)
                throw new InvalidDataException(
                    $"110CN epic options levelCurve must be strictly increasing within 1..{dto.MaxOptionLevel}; found level {rowDto.Level} after {previousLevel}.");
            if (rowDto.RequiredExp < 0 || rowDto.RequiredExp < previousExp)
                throw new InvalidDataException(
                    $"110CN epic options requiredExp must be non-negative and monotonic; found {rowDto.RequiredExp} at level {rowDto.Level}.");
            if (rowDto.Level == 1 && rowDto.RequiredExp != 0)
                throw new InvalidDataException("110CN epic options level 1 must require 0 experience.");
            if (rowDto.DamageValueBonus < 0 || rowDto.BuffPowerBonus < 0 || rowDto.FameBonus < 0)
                throw new InvalidDataException($"110CN epic options bonuses cannot be negative at level {rowDto.Level}.");

            previousLevel = rowDto.Level;
            previousExp = rowDto.RequiredExp;
            curve.Add(new EpicOptionLevelRow(
                rowDto.Level,
                rowDto.RequiredExp,
                rowDto.DamageValueBonus,
                rowDto.BuffPowerBonus,
                rowDto.FameBonus));
        }

        if (curve[0].Level != 1)
            throw new InvalidDataException("110CN epic options levelCurve must start at level 1.");

        var coefficients = new EpicOptionFeedingCoefficients(
            coeffDto.NormalTransferRate,
            coeffDto.PerfectTransferRate,
            coeffDto.SameEquipmentBonusRate,
            coeffDto.BaseGoldCost,
            coeffDto.BaseBerylCost,
            coeffDto.PerfectGoldMultiplier,
            coeffDto.PerfectBerylMultiplier);

        return new Epic105110OptionsTable(
            dto.SchemaVersion,
            profile,
            dto.OptionSlotCount,
            dto.MaxOptionLevel,
            coefficients,
            curve.MoveToImmutable());
    }

    private static string ReadBoundedFile(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxTableFileBytes)
            throw new InvalidDataException($"110CN supplemental table '{Path.GetFileName(path)}' exceeds {MaxTableFileBytes} byte limit.");
        return File.ReadAllText(path);
    }

    private static string RequireNonEmpty(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException($"110CN supplemental table field '{fieldName}' must be non-empty.");
        return value.Trim();
    }

    private static bool IsFinitePositive(double value) => double.IsFinite(value) && value > 0;
    private static bool IsFiniteNonNegative(double value) => double.IsFinite(value) && value >= 0;

    private sealed class IndependentDropDocumentDto
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonPropertyName("profile")] public string? Profile { get; set; }
        [JsonPropertyName("pools")] public List<IndependentDropPoolDto?>? Pools { get; set; }
    }

    private sealed class IndependentDropPoolDto
    {
        [JsonPropertyName("poolId")] public int PoolId { get; set; }
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("minDungeonLevel")] public int MinDungeonLevel { get; set; }
        [JsonPropertyName("maxDungeonLevel")] public int MaxDungeonLevel { get; set; }
        [JsonPropertyName("rollCount")] public int RollCount { get; set; }
        [JsonPropertyName("entries")] public List<IndependentDropEntryDto?>? Entries { get; set; }
    }

    private sealed class IndependentDropEntryDto
    {
        [JsonPropertyName("itemId")] public uint ItemId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("weight")] public int Weight { get; set; }
        [JsonPropertyName("minCount")] public int MinCount { get; set; }
        [JsonPropertyName("maxCount")] public int MaxCount { get; set; }
        [JsonPropertyName("accountBound")] public bool AccountBound { get; set; }
    }

    private sealed class EpicOptionsDocumentDto
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonPropertyName("profile")] public string? Profile { get; set; }
        [JsonPropertyName("optionSlotCount")] public int OptionSlotCount { get; set; }
        [JsonPropertyName("maxOptionLevel")] public int MaxOptionLevel { get; set; }
        [JsonPropertyName("feedingCoefficients")] public EpicFeedingCoefficientsDto? FeedingCoefficients { get; set; }
        [JsonPropertyName("levelCurve")] public List<EpicOptionLevelRowDto?>? LevelCurve { get; set; }
    }

    private sealed class EpicFeedingCoefficientsDto
    {
        [JsonPropertyName("normalTransferRate")] public double NormalTransferRate { get; set; }
        [JsonPropertyName("perfectTransferRate")] public double PerfectTransferRate { get; set; }
        [JsonPropertyName("sameEquipmentBonusRate")] public double SameEquipmentBonusRate { get; set; }
        [JsonPropertyName("baseGoldCost")] public long BaseGoldCost { get; set; }
        [JsonPropertyName("baseBerylCost")] public int BaseBerylCost { get; set; }
        [JsonPropertyName("perfectGoldMultiplier")] public double PerfectGoldMultiplier { get; set; }
        [JsonPropertyName("perfectBerylMultiplier")] public double PerfectBerylMultiplier { get; set; }
    }

    private sealed class EpicOptionLevelRowDto
    {
        [JsonPropertyName("level")] public int Level { get; set; }
        [JsonPropertyName("requiredExp")] public long RequiredExp { get; set; }
        [JsonPropertyName("damageValueBonus")] public int DamageValueBonus { get; set; }
        [JsonPropertyName("buffPowerBonus")] public int BuffPowerBonus { get; set; }
        [JsonPropertyName("fameBonus")] public int FameBonus { get; set; }
    }
}

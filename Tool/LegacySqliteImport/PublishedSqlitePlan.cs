using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static readonly (string Name, int Version)[] SnapshotVersions =
        [("foundation", 1), ("counter", 1), ("adjustment", 1), ("local-entry", 35)];

    internal static (IReadOnlyList<(string Name, int Version)> Modules, string[] BusinessTables) InspectSealedSnapshot(
        SqliteConnection db, SqliteTransaction transaction)
    {
        var versions = ReadMetadata(db, transaction);
        if (!versions.ContainsKey("foundation"))
            throw Invalid("foundation must be initialized in a sealed snapshot");
        var modules = SnapshotVersions.Where(module => versions.ContainsKey(module.Name)).ToArray();
        foreach (var (name, version) in modules)
            if (versions[name] != version)
                throw Invalid($"the Plan reader requires {name} v{version}; normalize an authorized working copy first");
        if (versions.ContainsKey("adjustment") && !versions.ContainsKey("counter"))
            throw Invalid("adjustment requires the counter module");

        using var reference = Reference(versions);
        ValidateSealedCatalog(db, transaction, reference, marked: true);
        string[] tables = Tables(reference, null).Where(name => name is not (MetadataTable or ModulesTable))
            .Order(StringComparer.Ordinal).ToArray();
        return (modules, tables);
    }

    internal static (NextSchemaModule Module, string Name, int Version)[] InspectLegacySealedSnapshot(
        SqliteConnection db, SqliteTransaction transaction)
    {
        var tables = Tables(db, transaction);
        bool marked = tables.Contains(MetadataTable) || tables.Contains(ModulesTable);
        Dictionary<string, int> versions;
        if (marked)
        {
            if (!tables.Contains(MetadataTable) || !tables.Contains(ModulesTable))
                throw Invalid("incomplete schema metadata");
            versions = ReadMetadata(db, transaction);
        }
        else
        {
            if (Scalar(db, transaction, "PRAGMA user_version") != 0)
                throw Invalid("unrecognized database version marker");
            RequireOnlyTables(db, transaction);
            versions = IdentifyLegacy(db, transaction, tables);
        }
        if (versions.ContainsKey("adjustment") && !versions.ContainsKey("counter"))
            throw Invalid("adjustment requires the counter module");

        // Match the historical references the published chain recognizes.
        // The offline gate also checks indexes and auxiliary catalog objects.
        int? legacyOculusBase = LegacyOculusBaseVersion(db, transaction, versions);
        bool legacyCrystal = IsLegacyCrystalBranch(db, transaction, versions);
        IReadOnlyDictionary<string, int> referenceVersions = versions;
        if (legacyOculusBase is not null || legacyCrystal)
            referenceVersions = new Dictionary<string, int>(versions)
                { ["local-entry"] = legacyOculusBase ?? (versions["local-entry"] - 1) };
        using var reference = Reference(referenceVersions);
        if (legacyOculusBase is not null || legacyCrystal)
        {
            using var referenceTransaction = reference.BeginTransaction();
            if (legacyOculusBase is not null)
                UpgradeOculusBindingsAsync(reference, referenceTransaction, CancellationToken.None).GetAwaiter().GetResult();
            else
                UpgradeCrystalPremiumAsync(reference, referenceTransaction, CancellationToken.None).GetAwaiter().GetResult();
            referenceTransaction.Commit();
        }
        ValidateSealedCatalog(db, transaction, reference, marked);
        return Modules.Where(module => versions.ContainsKey(module.Key))
            .Select(module => (module.Id, module.Key, versions[module.Key])).ToArray();
    }

    private static void ValidateSealedCatalog(SqliteConnection db, SqliteTransaction transaction,
        SqliteConnection reference, bool marked)
    {
        var expected = SnapshotCatalog(reference, null);
        if (!marked)
            foreach (var entry in expected.Where(item => item.Value.Table is MetadataTable or ModulesTable).ToArray())
                expected.Remove(entry.Key);
        var actual = SnapshotCatalog(db, transaction);
        foreach (var entry in actual.Keys.Except(expected.Keys))
            throw Invalid($"unexpected catalog {entry.Type}: {entry.Name}");
        foreach (var entry in expected.Keys)
            if (!actual.TryGetValue(entry, out var definition) || definition != expected[entry])
                throw Invalid($"missing or changed catalog {entry.Type}: {entry.Name}");
        ValidateCatalogAgainst(db, transaction, reference, marked);
    }

    private static Dictionary<(string Type, string Name), (string Table, string? Sql)> SnapshotCatalog(
        SqliteConnection db, SqliteTransaction? transaction)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
        using var rows = command.ExecuteReader();
        var entries = new Dictionary<(string Type, string Name), (string Table, string? Sql)>();
        while (rows.Read())
            entries.Add((rows.GetString(0), rows.GetString(1)), (rows.GetString(2),
                rows.IsDBNull(3) ? null : NormalizeDefinition(rows.GetString(3))));
        return entries;
    }
}

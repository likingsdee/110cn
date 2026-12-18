using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Minimal storage contract for the foundation; no migrated player schema.</summary>
public sealed partial class SqliteStateStore : IStateStore, ICounterStore, ILocalEntryStore
{
    private readonly string _connectionString;
    private readonly ILocalAssetCarryPolicy? _currentCarryPolicy;
    private ILocalItemTemplates? _weaponTemplates;
    public void BindWeaponTemplates(ILocalItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var prior=Interlocked.CompareExchange(ref _weaponTemplates,templates,null);
        if(prior is not null && !ReferenceEquals(prior,templates))throw new InvalidOperationException("Weapon resource catalog is already bound");
    }
    private LocalItemAsset RestoreReservedWeapon(LocalItemAsset asset)=>asset with {Template=RestoreWeaponTemplate(asset.Template)};
    private LocalItemTemplate RestoreWeaponTemplate(LocalItemTemplate template)
    {
        if(template.Kind!=LocalItemKind.Weapon)return template;
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Saved reserved weapon template is invalid");
        if(template.WeaponQualification.Verified)return template;
        var candidate=_weaponTemplates?.Get(template.TemplateId);
        return candidate is {Kind:LocalItemKind.Weapon} && LocalItemRules.ValidTemplate(candidate)
            && candidate==template with {WeaponQualification=candidate.WeaponQualification}
            ?template with {WeaponQualification=candidate.WeaponQualification}:template;
    }
    private LocalWeaponQualification WeaponQualification(uint id,string hash,string saved,ushort maximum,byte minimum,ushort jobs,string? attributesJson=null)
    {
        var qualification=saved=="null"?LocalWeaponQualification.Unknown:
            System.Text.Json.JsonSerializer.Deserialize<LocalWeaponQualification>(saved)??throw new InvalidDataException("Saved weapon qualification is absent");
        if(!qualification.Valid)throw new InvalidDataException("Saved weapon qualification is invalid");
        if(qualification.Verified)return qualification;
        if(attributesJson is not null && ReadFrozenWeaponTemplate(attributesJson) is {} frozen)
            return frozen.WeaponQualification;
        return RestoreWeaponTemplate(new(id,LocalItemKind.Weapon,9,64,12,1,maximum,minimum,jobs,hash)
            {WeaponQualification=qualification}).WeaponQualification;
    }
    public SqliteStateStore(string path,ILocalAssetCarryPolicy? carryPolicy=null)
    {
        _currentCarryPolicy=carryPolicy;
        path = Path.GetFullPath(path);
        SqliteWindowsLoader.Register();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = SqliteWindowsLoader.DatabasePath(path), Pooling = false, ForeignKeys = true }.ToString();
    }
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Foundation, cancellationToken);
    }
    public async Task WriteBatchAsync(IReadOnlyList<StateValue> values, CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        using var transaction = db.BeginTransaction();
        try
        {
            foreach (var value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var command = db.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "INSERT INTO foundation_state(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
                command.Parameters.AddWithValue("$key", value.Key); command.Parameters.AddWithValue("$value", value.Value);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested(); await transaction.CommitAsync(cancellationToken);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None); throw; }
    }
    public async Task<string?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        using var command = db.CreateCommand(); command.CommandText = "SELECT value FROM foundation_state WHERE key=$key";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }
}

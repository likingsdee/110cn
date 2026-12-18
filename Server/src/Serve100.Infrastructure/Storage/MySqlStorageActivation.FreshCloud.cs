using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal sealed record MySqlFreshCloudActivationReport(Guid DatabaseId, string Modules,
    long WriterGeneration, string Policy, bool Replayed, string ActivationMarkerSha256);

internal static partial class MySqlStorageActivation
{
    private const string FreshCloudPolicy = "storage-activation/cloud-fresh-v1";

    internal static async Task RebindFreshCloudModulesAsync(MySqlConnection db, MySqlTransaction transaction,
        MySqlConnectionFactory factory, MySqlStorageState state, string modules, bool apply, CancellationToken token,IReadOnlySet<string>? preGuildTables=null)
    {
        if (state.Phase != MySqlStoragePhase.Active || state.WriterGeneration != 1)
            return;
        await VerifyFirstWriterAsync(db, transaction, factory, state, null, token,preGuildTables);
        await MySqlReleaseInitialization.VerifyPristineAsync(db, transaction,
            MySqlReleaseInitialization.CreateMarker(state.DatabaseId), 2, token,preGuildTables);
        if (!apply)
            return;
        using var marker = new MySqlCommand("SELECT `value` FROM foundation_state WHERE key_hash=@hash AND ordinal=1 AND `key`=@key FOR UPDATE", db, transaction);
        marker.Parameters.AddWithValue("@hash", MarkerHash);
        marker.Parameters.AddWithValue("@key", MarkerKey);
        byte[] original = await marker.ExecuteScalarAsync(token) as byte[]
            ?? throw new InvalidDataException("The pristine activation marker is absent.");
        var document = JsonNode.Parse(original)?.AsObject()
            ?? throw new InvalidDataException("The pristine activation marker is invalid.");
        document["Modules"] = modules;
        marker.CommandText = "UPDATE foundation_state SET `value`=@next WHERE key_hash=@hash AND ordinal=1 AND `key`=@key AND `value`=@original";
        marker.Parameters.AddWithValue("@next", JsonSerializer.SerializeToUtf8Bytes(document));
        marker.Parameters.AddWithValue("@original", original);
        if (await marker.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The pristine activation marker changed during module extension.");
    }

    internal static async Task<MySqlFreshCloudActivationReport> ActivateFreshCloudAsync(
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token,
        string expectedManifest = MySqlReleaseInitialization.Manifest)
    {
        if (!MySqlReleaseInitialization.IsReleaseManifest(expectedManifest))
            throw new ArgumentException("The fresh cloud module manifest is unsupported.", nameof(expectedManifest));
        if (databaseId == Guid.Empty)
            throw new ArgumentException("A fresh cloud database identity is required.", nameof(databaseId));
        var db = await factory.OpenAsync(token, dedicated: true);
        MySqlTransaction? transaction = null;
        Exception? failure = null;
        try
        {
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, MySqlSchemaMigrations.LockName(factory), token);
            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, expectedManifest, token);
            transaction = await db.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, " FOR UPDATE", token);
            if (state is null || state.DatabaseId != databaseId || state.Modules != expectedManifest)
                throw new InvalidDataException("The fresh cloud target identity or module manifest differs.");
            bool replay = state.Phase == MySqlStoragePhase.Active && state.WriteAdmissionOpened &&
                state.WriterGeneration == 1 && state.WriterConnection is null;
            if (!replay && (state.Phase != MySqlStoragePhase.Validated || state.WriteAdmissionOpened ||
                state.WriterGeneration != 0 || state.WriterConnection is not null))
                throw new InvalidDataException("Fresh cloud activation requires the pristine initialized database before its first writer.");
            await MySqlReleaseInitialization.VerifyPristineAsync(db, transaction,
                MySqlReleaseInitialization.CreateMarker(databaseId), replay ? 2 : 1, token);
            byte[] marker = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = FreshCloudPolicy,
                DatabaseId = databaseId,
                factory.ServerUuid,
                factory.Database,
                factory.Port,
                Modules = state.Modules,
                PreviousWriterGeneration = 0,
                WriterGeneration = 1,
                AccountSchemaVersion = MySqlSchemaDefinition.AccountSchemaVersion
            });
            if (!replay)
            {
                await InsertMarkerAsync(db, transaction, marker, token);
                await OpenAdmissionAsync(db, transaction, state, 1, token);
            }
            await VerifyMarkerAsync(db, transaction, marker, token);
            var expected = state with
            {
                Phase = MySqlStoragePhase.Active,
                WriterGeneration = 1,
                WriteAdmissionOpened = true
            };
            if (await MySqlSchemaMigrations.ReadStateAsync(db, transaction, "", token) != expected)
                throw new InvalidDataException("The fresh cloud activation readback differs.");
            token.ThrowIfCancellationRequested();
            // Replay can resolve an ambiguous COMMIT only before the first writer starts.
            await transaction.CommitAsync(CancellationToken.None);
            return new(databaseId, state.Modules, 1, FreshCloudPolicy, replay, Convert.ToHexString(SHA256.HashData(marker)));
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            catch (Exception cleanup) when (failure is not null)
            {
                failure.Data["MySqlFreshCloudTransactionCleanup"] = cleanup.GetType().FullName;
            }
            finally
            {
                try { await db.DisposeAsync(); }
                catch (Exception cleanup) when (failure is not null)
                {
                    failure.Data["MySqlFreshCloudConnectionCleanup"] = cleanup.GetType().FullName;
                }
            }
        }
    }
}

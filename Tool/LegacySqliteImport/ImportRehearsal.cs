using System.Data;
using System.Globalization;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record ImportLedgerEntry(string Table, byte[] Digest, long Rows);
internal sealed record ImportBatch(string Modules, byte[] MigrationId, byte[] SourceSha, ImportTable[] Tables,
    ImportLedgerEntry[] Ledger);

internal static class ImportRehearsal
{
    private const string SchemaPrefix = "s9a1_test_";
    private const string TestGrantScope = " ON `s9a1\\_test\\_%`.*";

    internal static void RequireTarget(MySqlConnectionFactory factory, Guid databaseId)
    {
        if (!factory.Database.StartsWith(SchemaPrefix, StringComparison.Ordinal) ||
            factory.Database.Length != SchemaPrefix.Length + 32 ||
            !Guid.TryParseExact(factory.Database.AsSpan(SchemaPrefix.Length), "N", out Guid randomSchema) ||
            randomSchema == Guid.Empty)
            throw new InvalidDataException("Rehearsal requires an isolated random s9a1_test_ schema.");
        if (databaseId == Guid.Empty)
            throw new InvalidDataException("Rehearsal requires the prepared logical database identity.");
    }

    internal static async Task<bool> ApplyAsync(MySqlConnectionFactory factory, Guid databaseId, ImportBatch batch,
        CancellationToken token)
    {
        var db = await factory.OpenAsync(token, dedicated: true);
        MySqlTransaction? transaction = null;
        Exception? failure = null;
        try
        {
            await RequireTestGrantAsync(db, token);
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, MySqlSchemaMigrations.LockName(factory), token);
            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
            await ValidateTargetSchemaAsync(db,batch.Modules,token);
            transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, " FOR UPDATE", token);
            if (state is null || state.Modules != batch.Modules || state.DatabaseId != databaseId)
                throw new InvalidDataException("The prepared target database identity or module manifest differs.");
            if (state is not
                {
                    Phase: MySqlStoragePhase.SchemaReady or MySqlStoragePhase.Validated,
                    WriterGeneration: 0, WriterConnection: null, WriteAdmissionOpened: false
                })
                throw new InvalidDataException("The rehearsal requires a prepared target with a closed writer gate.");

            bool replay = state.Phase == MySqlStoragePhase.Validated;
            if (!replay)
            {
                await RequireEmptyAsync(db, transaction, batch.Tables, token);
                await MappedTableWriter.WriteAsync(db, transaction, batch.Tables, token);
                await WriteLedgerAsync(db, transaction, batch, token);
                await RecordValidationAsync(db, transaction, databaseId, batch.Modules, token);
            }
            await VerifyLedgerAsync(db, transaction, batch, token);
            await MappedTableWriter.VerifyAsync(db, transaction, batch.Tables, token);
            await VerifySupplementalTablesAsync(db,transaction,batch.Modules,token);
            var validated = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, "", token);
            if (validated != state with { Phase = MySqlStoragePhase.Validated })
                throw new InvalidDataException("The validation state differs from the expected readback.");

            token.ThrowIfCancellationRequested();
            // A lost COMMIT result is not retried on this connection. A fresh
            // invocation must read the matching ledger and every exact row.
            await transaction.CommitAsync(token);
            return replay;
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
                failure.Data["ImportTransactionCleanup"] = cleanup.GetType().FullName;
            }
            finally
            {
                try { await db.DisposeAsync(); }
                catch (Exception cleanup) when (failure is not null)
                { failure.Data["ImportConnectionCleanup"] = cleanup.GetType().FullName; }
            }
        }
    }

    internal static async Task RequireTestGrantAsync(MySqlConnection db, CancellationToken token)
    {
        using var query = db.CreateCommand();
        query.CommandText = "SELECT CURRENT_ROLE()";
        if (await query.ExecuteScalarAsync(token) is not "NONE")
            throw new InvalidOperationException("The MySQL rehearsal user must have no active roles.");
        // SHOW GRANTS includes mandatory roles, unlike SHOW GRANTS FOR CURRENT_USER.
        query.CommandText = "SHOW GRANTS";
        await using var rows = await query.ExecuteReaderAsync(token);
        bool restricted = false;
        while (await rows.ReadAsync(token))
        {
            string grant = rows.GetString(0);
            int recipient = grant.IndexOf(" TO ", StringComparison.Ordinal);
            if (recipient < 0 || grant.Contains("WITH GRANT OPTION", StringComparison.Ordinal))
                throw new InvalidOperationException("The MySQL rehearsal user has an unexpected grant.");
            string permission = grant[..recipient];
            if (permission == "GRANT USAGE ON *.*")
                continue;
            if (!permission.StartsWith("GRANT ", StringComparison.Ordinal) ||
                !permission.EndsWith(TestGrantScope, StringComparison.Ordinal))
                throw new InvalidOperationException("MySQL rehearsal credentials must be restricted to s9a1_test_.");
            restricted = true;
        }
        if (!restricted)
            throw new InvalidOperationException("MySQL rehearsal credentials lack the isolated schema grant.");
    }

    internal static async Task ValidateTargetSchemaAsync(MySqlConnection db,string modules,CancellationToken token)
    {
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,modules,token);
        if(!modules.Split(',').Contains("local-entry",StringComparer.Ordinal))return;
        // No guild exists in a v35 import. Verify the exact seed on every
        // first run and replay, without rewriting any target high-water mark.
        using var query=new MySqlCommand("SELECT COUNT(*)=1 AND MIN(singleton)=1 AND MIN(high_water)=0 FROM local_guild_state",db);
        if(Convert.ToInt64(await query.ExecuteScalarAsync(token))!=1)
            throw new InvalidDataException("A v35 import requires the pristine guild sequence.");
    }

    internal static async Task VerifySupplementalTablesAsync(MySqlConnection db,MySqlTransaction transaction,string modules,CancellationToken token)
    {
        if(!modules.Split(',').Contains("local-entry",StringComparer.Ordinal))return;
        string query=string.Join(" OR ",SnapshotTargetMap.EmptyTargetTables.Select(table=>$"EXISTS(SELECT 1 FROM {ImportTable.Quote(table)})"));
        using var command=new MySqlCommand("SELECT "+query,db,transaction);
        if(Convert.ToInt32(await command.ExecuteScalarAsync(token))!=0)
            throw new InvalidDataException("The v35 source has no rows for the later MySQL tables.");
        await MySqlAuctionIndex.VerifyAsync(db,transaction,token);
    }

    private static async Task RequireEmptyAsync(MySqlConnection db, MySqlTransaction transaction,
        ImportTable[] tables, CancellationToken token)
    {
        string exists = string.Join(" OR ", tables.Select(table => $"EXISTS(SELECT 1 FROM {ImportTable.Quote(table.Name)})")
            .Append("EXISTS(SELECT 1 FROM s9a1_import_ledger)"));
        using var query = new MySqlCommand("SELECT " + exists, db, transaction);
        if (Convert.ToInt64(await query.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) != 0)
            throw new InvalidDataException("A SchemaReady target must have empty business tables and import ledger.");
    }

    private static async Task WriteLedgerAsync(MySqlConnection db, MySqlTransaction transaction, ImportBatch batch,
        CancellationToken token)
    {
        using var insert = new MySqlCommand("""
            INSERT INTO s9a1_import_ledger(batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count)
            VALUES(@batch,@id,@source,@table,@payload,@rows)
            """, db, transaction);
        insert.Parameters.Add("@id", MySqlDbType.Binary).Value = batch.MigrationId;
        insert.Parameters.Add("@source", MySqlDbType.Binary).Value = batch.SourceSha;
        var ordinal = insert.Parameters.Add("@batch", MySqlDbType.Int64);
        var table = insert.Parameters.Add("@table", MySqlDbType.VarBinary);
        var digest = insert.Parameters.Add("@payload", MySqlDbType.Binary);
        var count = insert.Parameters.Add("@rows", MySqlDbType.Int64);
        for (int index = 0; index < batch.Ledger.Length; index++)
        {
            var entry = batch.Ledger[index];
            ordinal.Value = (long)index;
            table.Value = SourceSnapshotPlanner.StrictUtf8.GetBytes(entry.Table);
            digest.Value = entry.Digest;
            count.Value = entry.Rows;
            if (await insert.ExecuteNonQueryAsync(token) != 1)
                throw new InvalidDataException("The rehearsal did not insert exactly one ledger entry.");
        }
    }

    private static async Task VerifyLedgerAsync(MySqlConnection db, MySqlTransaction transaction, ImportBatch batch,
        CancellationToken token)
    {
        using var query = new MySqlCommand("""
            SELECT batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count
            FROM s9a1_import_ledger ORDER BY batch_no
            """, db, transaction);
        await using var rows = await query.ExecuteReaderAsync(token);
        for (int index = 0; index < batch.Ledger.Length; index++)
        {
            var entry = batch.Ledger[index];
            if (!await rows.ReadAsync(token) || rows.GetInt64(0) != index || !EqualsBlob(1, batch.MigrationId) ||
                !EqualsBlob(2, batch.SourceSha) || !EqualsBlob(3, SourceSnapshotPlanner.StrictUtf8.GetBytes(entry.Table)) ||
                !EqualsBlob(4, entry.Digest) || rows.GetInt64(5) != entry.Rows)
                throw new InvalidDataException("The import ledger does not match the sealed source and batch.");
        }
        if (await rows.ReadAsync(token))
            throw new InvalidDataException("The import ledger has an unexpected source batch.");

        bool EqualsBlob(int ordinal, byte[] expected) =>
            rows.GetFieldValue<byte[]>(ordinal).AsSpan().SequenceEqual(expected);
    }

    internal static async Task RecordValidationAsync(MySqlConnection db, MySqlTransaction transaction, Guid databaseId,
        string modules, CancellationToken token)
    {
        using var update = new MySqlCommand("""
            UPDATE s9a1_storage_state SET phase='Validated'
            WHERE singleton=1 AND database_id=@database AND modules=@modules AND phase='SchemaReady'
                AND writer_generation=0 AND writer_connection IS NULL AND write_admission_opened=0
            """, db, transaction);
        update.Parameters.Add("@database", MySqlDbType.Binary).Value = databaseId.ToByteArray();
        update.Parameters.Add("@modules", MySqlDbType.VarChar).Value = modules;
        if (await update.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The rehearsal did not advance the intended validation state.");
    }
}

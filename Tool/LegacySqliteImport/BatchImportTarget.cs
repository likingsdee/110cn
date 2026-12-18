using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record PreparedBatches(string Modules, IReadOnlyList<string> Tables,
    Func<CancellationToken, IEnumerable<MappedBatch>> ReadBatches, long MaxMappedRowBytes, byte[] MigrationId);
internal sealed record BatchOutcome(long Total, long Previous, bool Replayed);
internal sealed record BatchVerification(long Total, string LedgerSha256, CanonicalRedumpResult? Redump);
internal sealed record HeldVerificationConnection(string LockName, ulong LockOwner, string Account);

internal static class BatchImportTarget
{
    internal static string ResolveOriginalSha(SealedSqliteSnapshot source, string? originalSha256)
    {
        string original = originalSha256 ?? source.Sha256;
        if (original.Length != 64 || !original.All(Uri.IsHexDigit))
            throw new ArgumentException("The original SHA-256 must contain 64 hexadecimal digits.", nameof(originalSha256));
        return original.ToUpperInvariant();
    }

    internal static async Task<BatchOutcome> ApplyAsync(MySqlConnectionFactory factory, Guid databaseId,
        SealedSqliteSnapshot source, PreparedBatches prepared, CancellationToken token, ReviewedBatchTarget? review = null)
    {
        var ledger = new BatchLedger(prepared.MigrationId, Convert.FromHexString(source.Sha256), prepared.Tables);
        await using var db = await factory.OpenAsync(token, dedicated: true);
        await LockAndValidateTargetAsync(db, factory, prepared.Modules, review, token);
        await RequirePacketRoomAsync(db, prepared.MaxMappedRowBytes, token);

        using var batches = prepared.ReadBatches(token).GetEnumerator();
        MySqlStorageState state;
        long previous;
        await using (var read = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token))
        {
            state = await ReadClosedStateAsync(db, read, databaseId, prepared.Modules, token);
            await ImportRehearsal.VerifySupplementalTablesAsync(db,read,prepared.Modules,token);
            previous = await ledger.VerifyPrefixAsync(db, read, batches, state.Phase == MySqlStoragePhase.Validated, token);
            await read.CommitAsync(token);
        }
        if (state.Phase == MySqlStoragePhase.Validated)
        {
            await source.VerifyAsync(token);
            return new(previous, previous, Replayed: true);
        }

        while (batches.MoveNext())
        {
            var batch = batches.Current;
            await using var write = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            await RequireUnchangedStateAsync(db, write, state, token);
            await MappedTableWriter.WriteAsync(db, write, [batch.Table], token, prepare: true);
            await ledger.AppendAsync(db, write, batch, token);
            await MappedTableWriter.VerifyBatchAsync(db, write, batch.Table, batch.AfterKey, token);
            await RequireUnchangedStateAsync(db, write, state, token);
            // An uncertain COMMIT is resolved by verifying this prefix in a new invocation.
            await write.CommitAsync(token);
        }

        await source.VerifyAsync(token);
        await using var validation = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await RequireUnchangedStateAsync(db, validation, state, token);
        await ImportRehearsal.VerifySupplementalTablesAsync(db,validation,prepared.Modules,token);
        await ImportRehearsal.RecordValidationAsync(db, validation, databaseId, prepared.Modules, token);
        using var finalBatches = prepared.ReadBatches(token).GetEnumerator();
        long total = await ledger.VerifyPrefixAsync(db, validation, finalBatches, complete: true, token);
        await RequireUnchangedStateAsync(db, validation, state with { Phase = MySqlStoragePhase.Validated }, token);
        await validation.CommitAsync(token);
        return new(total, previous, Replayed: false);
    }

    internal static async Task<BatchVerification> VerifyAsync(MySqlConnectionFactory factory, Guid databaseId,
        SealedSqliteSnapshot source, PreparedBatches prepared, CancellationToken token, ReviewedBatchTarget? review = null,
        bool readOnlyGrant = false, Func<HeldVerificationConnection, CancellationToken, Task<CanonicalRedumpResult>>? canonicalRedump = null)
    {
        await using var db = await factory.OpenAsync(token, dedicated: true);
        await LockAndValidateTargetAsync(db, factory, prepared.Modules, review, token, readOnlyGrant);
        await using var read = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,
            isReadOnly: canonicalRedump is null, cancellationToken: token);
        if (canonicalRedump is not null)
        {
            var tables=prepared.Modules.Split(',').Contains("local-entry",StringComparer.Ordinal)
                ?prepared.Tables.Concat(SnapshotTargetMap.EmptyTargetTables).Concat(MySqlSchemaDefinition.AuctionIndexTables.Select(table=>table.Name)).ToArray():prepared.Tables;
            await FenceSnapshotAsync(db, read, tables, token);
        }
        var state = await ReadClosedStateAsync(db, read, databaseId, prepared.Modules, token, lockRow: false);
        if (state.Phase != MySqlStoragePhase.Validated)
            throw new InvalidDataException("Read-only verification requires an already Validated target.");

        var verified = await VerifyLockedRowsAsync(db, read, source, prepared, token);
        CanonicalRedumpResult? redump = null;
        if (canonicalRedump is not null)
        {
            string lockName = MySqlSchemaMigrations.LockName(factory);
            var held = await ReadHeldConnectionAsync(db, read, lockName, token);
            redump = await canonicalRedump(held, token);
            if (await ReadHeldConnectionAsync(db, read, lockName, token) != held)
                throw new InvalidOperationException("MySQL maintenance ownership changed during the canonical redump.");
        }
        await source.VerifyAsync(token);
        await read.CommitAsync(token);
        return verified with { Redump = redump };
    }

    internal static async Task<BatchVerification> VerifyLockedRowsAsync(MySqlConnection db, MySqlTransaction transaction,
        SealedSqliteSnapshot source, PreparedBatches prepared, CancellationToken token)
    {
        byte[] sourceSha = Convert.FromHexString(source.Sha256);
        await ImportRehearsal.VerifySupplementalTablesAsync(db,transaction,prepared.Modules,token);
        var ledger = new BatchLedger(prepared.MigrationId, sourceSha, prepared.Tables);
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        fingerprint.AppendData("S9A1-ImportLedger/v1\n"u8);
        fingerprint.AppendData(prepared.MigrationId);
        fingerprint.AppendData(sourceSha);
        using var batches = prepared.ReadBatches(token).GetEnumerator();
        long total = await ledger.VerifyPrefixAsync(db, transaction, batches, complete: true, token, fingerprint);
        return new(total, Convert.ToHexString(fingerprint.GetHashAndReset()), Redump: null);
    }

    private static async Task FenceSnapshotAsync(MySqlConnection db, MySqlTransaction transaction,
        IReadOnlyList<string> tables, CancellationToken token)
    {
        // Current shared reads establish the range fence before the first
        // consistent read. The dump can read these rows from its own session.
        foreach (string table in tables.Prepend("s9a1_import_ledger").Prepend("s9a1_storage_state"))
        {
            using var command = new MySqlCommand($"SELECT 1 FROM {ImportTable.Quote(table)} FORCE INDEX (PRIMARY) FOR SHARE", db, transaction);
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token)) { }
        }
    }

    private static async Task<HeldVerificationConnection> ReadHeldConnectionAsync(MySqlConnection db,
        MySqlTransaction transaction, string lockName, CancellationToken token)
    {
        using var command = new MySqlCommand("SELECT CONNECTION_ID(), CURRENT_USER() WHERE IS_USED_LOCK(@name)=CONNECTION_ID()", db, transaction);
        command.Parameters.AddWithValue("@name", lockName);
        await using var row = await command.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token))
            throw new InvalidOperationException("The converter no longer holds the MySQL maintenance lock.");
        return new(lockName, row.GetUInt64(0), row.GetString(1));
    }

    private static async Task LockAndValidateTargetAsync(MySqlConnection db, MySqlConnectionFactory factory,
        string modules, ReviewedBatchTarget? review, CancellationToken token, bool readOnlyGrant = false)
    {
        if (review is null)
            await ImportRehearsal.RequireTestGrantAsync(db, token);
        else
            await review.RequireGrantAsync(db, token, readOnlyGrant);
        await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, MySqlSchemaMigrations.LockName(factory), token);
        await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
        await ImportRehearsal.ValidateTargetSchemaAsync(db,modules,token);
    }

    private static async Task<MySqlStorageState> ReadClosedStateAsync(MySqlConnection db, MySqlTransaction transaction,
        Guid databaseId, string modules, CancellationToken token, bool lockRow = true)
    {
        var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, lockRow ? " FOR UPDATE" : "", token);
        if (state is null || state.DatabaseId != databaseId || state.Modules != modules)
            throw new InvalidDataException("The prepared target identity or module manifest differs.");
        if (state is not
            {
                Phase: MySqlStoragePhase.SchemaReady or MySqlStoragePhase.Validated,
                WriterGeneration: 0, WriterConnection: null, WriteAdmissionOpened: false
            })
            throw new InvalidDataException("The batch import requires a closed writer gate.");
        return state;
    }

    private static async Task RequireUnchangedStateAsync(MySqlConnection db, MySqlTransaction transaction,
        MySqlStorageState expected, CancellationToken token)
    {
        if (await ReadClosedStateAsync(db, transaction, expected.DatabaseId, expected.Modules, token) != expected)
            throw new InvalidDataException("The batch import state changed.");
    }

    private static async Task RequirePacketRoomAsync(MySqlConnection db, long mappedBytes, CancellationToken token)
    {
        if (new MySqlConnectionStringBuilder(db.ConnectionString).IgnorePrepare)
            throw new InvalidDataException("The batch import requires MySQL prepared statements.");
        using var query = new MySqlCommand("SELECT @@session.max_allowed_packet", db);
        long capacity = Convert.ToInt64(await query.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
        if (mappedBytes + 4096 > capacity)
            throw new InvalidDataException("The target packet limit cannot carry the largest mapped row.");
    }

    private sealed class BatchLedger(byte[] id, byte[] sourceSha, IReadOnlyList<string> tables)
    {
        internal async Task<long> VerifyPrefixAsync(MySqlConnection db, MySqlTransaction transaction,
            IEnumerator<MappedBatch> batches, bool complete, CancellationToken token, IncrementalHash? fingerprint = null)
        {
            using var counts = new MySqlCommand("SELECT COUNT(*) FROM s9a1_import_ledger", db, transaction);
            long committed = Convert.ToInt64(await counts.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            var byTable = tables.ToDictionary(table => table, _ => 0L, StringComparer.Ordinal);
            for (long number = 0; number < committed; number++)
            {
                if (!batches.MoveNext() || batches.Current.Number != number)
                    throw new InvalidDataException("The target ledger has an unexpected source batch.");
                var batch = batches.Current;
                byte[] digest = batch.Table.Digest(token);
                await VerifyEntryAsync(db, transaction, batch, digest, token);
                await MappedTableWriter.VerifyBatchAsync(db, transaction, batch.Table, batch.AfterKey, token);
                fingerprint?.AppendData(digest);
                byTable[batch.Table.Name] = checked(byTable[batch.Table.Name] + batch.Table.Rows.Count);
            }
            if (complete && batches.MoveNext())
                throw new InvalidDataException("The target ledger is missing a source batch.");
            counts.CommandText = "SELECT " + string.Join(',', tables.Select(table =>
                $"(SELECT COUNT(*) FROM {ImportTable.Quote(table)})"));
            await using var rows = await counts.ExecuteReaderAsync(token);
            if (!await rows.ReadAsync(token))
                throw new InvalidDataException("The target prefix row counts could not be read.");
            for (int index = 0; index < tables.Count; index++)
                if (rows.GetInt64(index) != byTable[tables[index]])
                    throw new InvalidDataException($"The target row count differs from the verified prefix in {tables[index]}.");
            return committed;
        }

        internal async Task AppendAsync(MySqlConnection db, MySqlTransaction transaction, MappedBatch batch,
            CancellationToken token)
        {
            byte[] digest = batch.Table.Digest(token);
            using var insert = new MySqlCommand("""
                INSERT INTO s9a1_import_ledger(batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count)
                VALUES(@batch,@id,@source,@table,@payload,@rows)
                """, db, transaction);
            insert.Parameters.Add("@batch", MySqlDbType.Int64).Value = batch.Number;
            insert.Parameters.Add("@id", MySqlDbType.Binary).Value = id;
            insert.Parameters.Add("@source", MySqlDbType.Binary).Value = sourceSha;
            insert.Parameters.Add("@table", MySqlDbType.VarBinary).Value = SourceSnapshotPlanner.StrictUtf8.GetBytes(batch.Table.Name);
            insert.Parameters.Add("@payload", MySqlDbType.Binary).Value = digest;
            insert.Parameters.Add("@rows", MySqlDbType.Int64).Value = (long)batch.Table.Rows.Count;
            if (await insert.ExecuteNonQueryAsync(token) != 1)
                throw new InvalidDataException("The batch import did not insert exactly one ledger entry.");
            await VerifyEntryAsync(db, transaction, batch, digest, token);
        }

        private async Task VerifyEntryAsync(MySqlConnection db, MySqlTransaction transaction, MappedBatch batch,
            byte[] digest, CancellationToken token)
        {
            using var query = new MySqlCommand("""
                SELECT migration_id,source_sha256,table_name,payload_sha256,row_count
                FROM s9a1_import_ledger WHERE batch_no=@batch
                """, db, transaction);
            query.Parameters.Add("@batch", MySqlDbType.Int64).Value = batch.Number;
            await using var rows = await query.ExecuteReaderAsync(token);
            if (!await rows.ReadAsync(token) || !EqualsBytes(0, id) || !EqualsBytes(1, sourceSha) ||
                !EqualsBytes(2, SourceSnapshotPlanner.StrictUtf8.GetBytes(batch.Table.Name)) ||
                !EqualsBytes(3, digest) || rows.GetInt64(4) != batch.Table.Rows.Count)
                throw new InvalidDataException("The batch ledger does not match the sealed source batch.");

            bool EqualsBytes(int column, byte[] expected) =>
                rows.GetFieldValue<byte[]>(column).AsSpan().SequenceEqual(expected);
        }
    }
}

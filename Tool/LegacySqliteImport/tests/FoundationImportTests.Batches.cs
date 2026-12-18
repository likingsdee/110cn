using MySqlConnector;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;
using Serve100.Tests;

internal static partial class FoundationImportTests
{
    private static async Task ResumesBatchesAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(encoding: "UTF-16le", foundationOnly: true);
        source.Execute("""
            WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<1027)
                INSERT INTO foundation_state SELECT printf('%04d雪',x),'原'||char(0)||'文' FROM n;
            """);
        string hash = source.Hash();
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var factory = target.Factory;
        var state = await Prepare(factory, token);
        await FaultAtBatchAsync(1);
        await Reject<MySqlException>(() => ImportAsync(), "synthetic batch interruption");
        await CheckStagedAsync(1, 1024, 0);

        await Reject<InvalidDataException>(() => ImportAsync(new string('1', 64)), "source");
        using (var unrelated = await Fixture.CreateAsync(foundationOnly: true))
        {
            unrelated.Execute("INSERT INTO foundation_state VALUES('unrelated','source')");
            await Reject<InvalidDataException>(() => FoundationBatchImport.ImportAsync(unrelated.Path, unrelated.Hash(),
                null, factory, state.DatabaseId, token), "source");
        }
        await CheckStagedAsync(1, 1024, 0);
        await Sql(factory, "UPDATE s9a1_import_ledger SET batch_no=7 WHERE batch_no=0", token);
        await Reject<InvalidDataException>(() => ImportAsync(), "source batch");
        await Sql(factory, "UPDATE s9a1_import_ledger SET batch_no=0 WHERE batch_no=7", token);
        await Sql(factory, "INSERT INTO foundation_key_buckets VALUES(UNHEX(REPEAT('FF',32)))", token);
        await Reject<InvalidDataException>(() => ImportAsync(), "row count");
        await CheckStagedAsync(1, 1025, 0);
        await Sql(factory, "DELETE FROM foundation_key_buckets WHERE key_hash=UNHEX(REPEAT('FF',32))", token);

        await FaultAtBatchAsync(3);
        await Reject<MySqlException>(() => ImportAsync(), "synthetic batch interruption");
        await CheckStagedAsync(3, 1027, 1024);
        await Sql(factory, "UPDATE foundation_state SET `value`=X'00' ORDER BY key_hash,ordinal LIMIT 1", token);
        await Reject<InvalidDataException>(() => ImportAsync(), "readback");
        await CheckStagedAsync(3, 1027, 1024);
        await Sql(factory, """
            UPDATE foundation_state SET `value`=X'E58E9F00E69687' ORDER BY key_hash,ordinal LIMIT 1;
            DROP TRIGGER interrupt_batch;
            CREATE TRIGGER interrupt_validation BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic final validation interruption';
            """, token);
        await Reject<MySqlException>(() => ImportAsync(), "synthetic final validation interruption");
        await CheckStagedAsync(4, 1027, 1027);

        await Sql(factory, """
            DROP TRIGGER interrupt_validation;
            CREATE TRIGGER forbid_batch_replay_ledger BEFORE INSERT ON s9a1_import_ledger
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed ledger write';
            CREATE TRIGGER forbid_batch_replay_data BEFORE INSERT ON foundation_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed data write';
            """, token);
        var resumed = await ImportAsync();
        Check(resumed is { Rows: 1027, Batches: 4, PreviouslyCommittedBatches: 4, Replayed: false },
            "The import did not resume validation after the complete committed prefix");
        await CheckValidated(factory, state.DatabaseId, token);
        Check(await Number(factory, "SELECT COUNT(*) FROM foundation_state WHERE `value`=X'E58E9F00E69687'", token) == 1027,
            "The resumed rows lost exact UTF-8 bytes");
        await Sql(factory, """
            CREATE TRIGGER forbid_batch_replay_state BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed state write';
            """, token);
        var replay = await ImportAsync();
        Check(replay is { PreviouslyCommittedBatches: 4, Replayed: true } && replay.MigrationId == resumed.MigrationId,
            "Validated replay did not recognize the exact manifest");
        Check(source.Hash() == hash, "The source hash changed");

        Task<FoundationBatchImportReport> ImportAsync(string? originalSha256 = null) =>
            FoundationBatchImport.ImportAsync(source.Path, hash, originalSha256, factory, state.DatabaseId, token);

        async Task FaultAtBatchAsync(int ordinal)
        {
            await Sql(factory, $"""
                DROP TRIGGER IF EXISTS interrupt_batch;
                CREATE TRIGGER interrupt_batch BEFORE INSERT ON s9a1_import_ledger
                    FOR EACH ROW BEGIN
                        IF NEW.batch_no={ordinal} THEN
                            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic batch interruption';
                        END IF;
                    END
                """, token);
        }

        async Task CheckStagedAsync(long batches, long buckets, long rows)
        {
            Check(await Number(factory, "SELECT COUNT(*) FROM s9a1_import_ledger", token) == batches, "Ledger prefix differs");
            Check(await Number(factory, "SELECT COUNT(*) FROM foundation_key_buckets", token) == buckets, "Bucket prefix differs");
            Check(await Number(factory, "SELECT COUNT(*) FROM foundation_state", token) == rows, "Data prefix differs");
            await using var db = await factory.OpenAsync(token);
            Check(await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token) == state,
                "Interrupted import changed the closed SchemaReady state");
        }
    }

    private static async Task HandlesLargeAndEmptyBatchesAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(foundationOnly: true);
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await Prepare(target.Factory, token);
        var empty = await FoundationBatchImport.ImportAsync(source.Path, source.Hash(), null, target.Factory, state.DatabaseId, token);
        Check(empty is { Rows: 0, Batches: 2, Replayed: false }, "The empty source was not bound to a replay ledger");
        await CheckValidated(target.Factory, state.DatabaseId, token);
        await using var largeTarget = await MySqlTestDatabase.CreateAsync(token);
        var largeState = await Prepare(largeTarget.Factory, token);
        source.Execute("""
            INSERT INTO foundation_state VALUES('small','other'),('large',CAST(zeroblob(34603008) AS TEXT));
            """);
        string hash = source.Hash();
        var large = await FoundationBatchImport.ImportAsync(source.Path, hash, null, largeTarget.Factory, largeState.DatabaseId, token);
        Check(large is { Rows: 2, Batches: 3 }, "The 33 MiB row was not isolated");
        Check(await Number(largeTarget.Factory, """
            SELECT COUNT(*) FROM foundation_state WHERE `key`=X'6C61726765' AND LENGTH(`value`)=34603008
                AND SHA2(`value`,256)=SHA2(REPEAT(CHAR(0),34603008),256)
            """, token) == 1, "Large row bytes differ after import");
        Check(source.Hash() == hash, "The large source hash changed");
    }
}

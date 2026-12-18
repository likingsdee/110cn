using System.Text;
using MySqlConnector;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;
using Serve100.Tests;

internal static partial class FoundationImportTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL Foundation rehearsal seals one exact batch and verifies a same-source rerun without writing", ImportsAndReplays);
        yield return ("MySQL Foundation rehearsal rolls back rows and ledger when validation state cannot commit", RollsBackAsOneBatch);
        yield return ("MySQL Foundation rehearsal refuses an unrelated target, existing data or the wrong source", RejectsMismatch);
        yield return ("MySQL batched Foundation import resumes an exact closed prefix after a committed interruption", ResumesBatchesAsync);
        yield return ("MySQL batched Foundation import isolates oversized payload rows and binds an empty snapshot", HandlesLargeAndEmptyBatchesAsync);
    }

    private static async Task ImportsAndReplays()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(encoding: "UTF-16le", foundationOnly: true);
        source.Execute("""
            INSERT INTO foundation_state VALUES('雪'||char(0)||'山','峰'||char(0)||'界'),('name',''),('name ','v');
            """);
        string hash = source.Hash();
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await Prepare(target.Factory, token);
        var imported = await FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token);
        Check(!imported.Replayed && imported.Rows == 3, "Initial import did not write one batch");
        await CheckValidated(target.Factory, state.DatabaseId, token);
        await using (var db = await target.Factory.OpenAsync(token))
        {
            using var query = db.CreateCommand();
            query.CommandText = "SELECT `key`,`value` FROM foundation_state";
            await using var rows = await query.ExecuteReaderAsync(token);
            var values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            while (await rows.ReadAsync(token))
                values.Add(Encoding.UTF8.GetString(rows.GetFieldValue<byte[]>(0)), rows.GetFieldValue<byte[]>(1));
            Check(values.Count == 3 && values["name"].Length == 0 && values["name "].SequenceEqual("v"u8.ToArray()) &&
                values["雪\0山"].SequenceEqual(Encoding.UTF8.GetBytes("峰\0界")), "Exact UTF-8 key/value bytes were not imported");
        }
        await Sql(target.Factory, """
            CREATE TRIGGER forbid_replay_state BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed state write';
            CREATE TRIGGER forbid_replay_ledger BEFORE INSERT ON s9a1_import_ledger
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed ledger write';
            CREATE TRIGGER forbid_replay_data BEFORE INSERT ON foundation_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replayed data write';
            """, token);
        var replay = await FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token);
        Check(replay.Replayed && replay.MigrationId == imported.MigrationId && replay.Rows == 3, "Replay was not recognized");
        Check(await Number(target.Factory, "SELECT COUNT(*) FROM s9a1_import_ledger", token) == 1, "Replay changed the ledger");
        Check(source.Hash() == hash, "Import changed the sealed source");
        await Sql(target.Factory, """
            UPDATE foundation_state SET `value`=X'77' WHERE `key`=X'6E616D6520';
            """, token);
        await Reject<InvalidDataException>(() => FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token),
            "readback");
    }

    private static async Task RollsBackAsOneBatch()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(foundationOnly: true);
        source.Execute("INSERT INTO foundation_state VALUES('one','value')");
        string hash = source.Hash();
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await Prepare(target.Factory, token);
        await Sql(target.Factory, """
            CREATE TRIGGER fail_before_validation BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic validation fault';
            """, token);
        await Reject<MySqlException>(() => FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token),
            "synthetic validation fault");
        foreach (string table in new[] { "foundation_key_buckets", "foundation_state", "s9a1_import_ledger" })
            Check(await Number(target.Factory, "SELECT COUNT(*) FROM " + table, token) == 0, "Uncommitted rows leaked from " + table);
        await using (var db = await target.Factory.OpenAsync(token))
        {
            var prior = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
            Check(prior == state && !prior!.WriteAdmissionOpened, "Failed rehearsal advanced schema state");
        }
        Check(source.Hash() == hash, "Failed rehearsal changed the sealed source");
        await Sql(target.Factory, "DROP TRIGGER fail_before_validation", token);
        var retry = await FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token);
        Check(!retry.Replayed && retry.Rows == 1, "Retry did not import from the rolled-back state");
        await CheckValidated(target.Factory, state.DatabaseId, token);
    }

    private static async Task RejectsMismatch()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(foundationOnly: true);
        source.Execute("INSERT INTO foundation_state VALUES('one','first')");
        string hash = source.Hash();
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await Prepare(target.Factory, token);
        await Reject<InvalidDataException>(() => FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, Guid.NewGuid(), token),
            "identity");
        await Sql(target.Factory, "INSERT INTO foundation_key_buckets VALUES(UNHEX(SHA2('stray',256)))", token);
        await Reject<InvalidDataException>(() => FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token),
            "empty");
        Check(await Number(target.Factory, "SELECT COUNT(*) FROM foundation_key_buckets", token) == 1, "Rehearsal replaced unrelated data");
        await Sql(target.Factory, "DELETE FROM foundation_key_buckets", token);
        await FoundationRehearsal.ImportAsync(source.Path, hash, target.Factory, state.DatabaseId, token);
        source.Execute("UPDATE foundation_state SET value='other'");
        string anotherHash = source.Hash();
        await Reject<InvalidDataException>(() => FoundationRehearsal.ImportAsync(source.Path, anotherHash, target.Factory, state.DatabaseId, token),
            "source");
        Check(await Number(target.Factory, "SELECT COUNT(*) FROM s9a1_import_ledger", token) == 1, "Another source changed the ledger");
        Check(source.Hash() == anotherHash, "Rejected source was changed");
        await CheckValidated(target.Factory, state.DatabaseId, token);
    }

    private static Task<MySqlStorageState> Prepare(MySqlConnectionFactory factory, CancellationToken token) =>
        MySqlSchemaMigrations.PrepareAsync(factory, ["foundation"], token);

    private static async Task CheckValidated(MySqlConnectionFactory factory, Guid id, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        var actual = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
        Check(actual is { Phase: MySqlStoragePhase.Validated, WriteAdmissionOpened: false, WriterGeneration: 0, WriterConnection: null } &&
            actual.DatabaseId == id, "Rehearsal did not preserve the closed writer gate");
    }

    private static async Task Sql(MySqlConnectionFactory factory, string text, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = text;
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<long> Number(MySqlConnectionFactory factory, string text, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = text;
        return Convert.ToInt64(await command.ExecuteScalarAsync(token));
    }

    private static async Task Reject<T>(Func<Task> action, string text) where T : Exception
    {
        try { await action(); }
        catch (T error) when (error.Message.Contains(text, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} containing {text}");
    }

    private static void Check(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException(text);
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LegacyGmReconciliationCommandTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Legacy GM operator command redacts invalid arguments, evidence and maintenance secrets", RedactsFailures);
        yield return ("Legacy GM v1 tag stays byte-exact and v2 evidence is version-strict", EvidenceVersions);
        yield return ("Reviewed legacy GM staging rejects mixed and incomplete command arguments", LegacyGmStagingTests.RejectsArguments);
    }

    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("Legacy GM operator command reads the explicit maintenance root and exact logical database", SelectsTarget);
        yield return ("Reviewed legacy GM staging fences queue publication and retries only the same immutable intent", LegacyGmStagingTests.StagesReviewedIntent);
    }

    private static async Task RedactsFailures()
    {
        Check.Equal(4, await Host.Program.Main(["--reconcile-legacy-gm"]));
        using var inputs = new FrozenInputs();
        const string secret = "fixture-must-never-appear-in-output";
        var arguments = inputs.Arguments();
        await Expect([.. arguments, "--connection-string", secret], 4, "Unsupported", "Unverified");
        await Expect([.. arguments, "--root", secret], 4, "Unsupported", "Unverified");
        Environment.SetEnvironmentVariable(inputs.KeyVariable, secret);
        await Expect(arguments, 4, "Unsupported", "Unverified");
        Environment.SetEnvironmentVariable(inputs.KeyVariable, Convert.ToHexString(inputs.Key));

        await File.WriteAllTextAsync(inputs.Proof, "{\"AuthenticationTag\":\"" + secret + "\"}");
        await Expect(arguments, 4, "Unsupported", "Unverified");
        await inputs.WriteEvidence();
        await Expect(arguments, 5, "Unavailable", "Unverified");
        await inputs.WriteRoot(inputs.Root, "s9a1_test_redacted", Guid.NewGuid(), inputs.DatabaseId);
        Environment.SetEnvironmentVariable(inputs.MaintenanceVariable, "Unknown=" + secret);
        await Expect(arguments, 5, "Unavailable", "Unverified");
    }

    private static async Task EvidenceVersions()
    {
        byte[] key = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        var operation = Guid.Parse("00000000-0000-0000-0000-0000000000ab");
        var database = Guid.Parse("00000000-0000-0000-0000-0000000000cd");
        var v1 = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.WebRequest, operation,
            new(database, new('A', 64), new('B', 64), new('C', 64), new('D', 64)), """{"old":true}"""u8, key);
        Check.Equal("DD5BD9926EE66FB517AC5A2617D13C198732F640705F5EDC0438C9FE0B257D3E", v1.FrozenJsonSha256);
        Check.Equal("AF93E4C7B1C5544015F67E740FA2BABBBF75FD36ACD98E8B14D2BA3CA6DA0421", v1.AuthenticationTag);

        using var inputs = new FrozenInputs(database);
        await inputs.WriteEvidence();
        var args = inputs.Arguments();
        byte[] frozen = await File.ReadAllBytesAsync(inputs.Frozen);
        using var parsed = JsonDocument.Parse(await File.ReadAllBytesAsync(inputs.Proof));
        Guid queued = parsed.RootElement.GetProperty("OperationId").GetGuid();
        var binding = new LegacyGmReviewedBinding(database, Guid.NewGuid(), 13316, "s9a1_test_legacy", "foundation,local-entry",
            new('A', 64), new('E', 64), new('B', 64), null, new('D', 64), new('F', 64), new('1', 64),
            new('2', 64), new('3', 64), new('4', 64), 20, LegacyGmClosedDisposition.Absent);
        var proof = MySqlLegacyGmReconciliationTests.SignReviewed(LegacyGmIntentKind.MailOutbox, queued, binding, frozen, inputs.Key);
        string exact = JsonSerializer.Serialize(proof);
        await File.WriteAllTextAsync(inputs.Proof, exact);
        await Expect(args, 5, "Unavailable", "Unverified");
        foreach (string invalid in new[]
        {
            exact.Replace("\"FormatVersion\":2", "\"FormatVersion\":1,\"FormatVersion\":2"),
            exact.Replace("\"FormatVersion\":2", "\"FormatVersion\":1"),
            exact.Replace("\"FormatVersion\":2", "\"FormatVersion\":\"2\""),
            exact.Replace("\"ClosedDisposition\":2", "\"ClosedDisposition\":0"),
            exact.Replace("\"LegacyWebSourceIdentity\":null,", ""),
            exact.Replace("\"Batches\":20", "\"Batches\":20,\"Unreviewed\":\"ignored\""),
            exact.Replace(binding.NormalizedSha256, binding.NormalizedSha256.ToLowerInvariant())
        })
        {
            Check.True(invalid != exact);
            await File.WriteAllTextAsync(inputs.Proof, invalid);
            await Expect(args, 4, "Unsupported", "Unverified");
        }
    }

    private static async Task SelectsTarget()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(database.Factory, ["foundation", "local-entry"], token);
        using var inputs = new FrozenInputs(state.DatabaseId);
        var (connectionString, _, instance) = await MySqlTestDatabase.LoadProfileAsync(token);
        var options = new MySqlConnector.MySqlConnectionStringBuilder(connectionString) { Database = database.Schema };
        Environment.SetEnvironmentVariable(inputs.MaintenanceVariable, options.ConnectionString);
        await inputs.WriteEvidence();
        byte[] originalProof = await File.ReadAllBytesAsync(inputs.Proof, token);
        byte[] originalFrozen = await File.ReadAllBytesAsync(inputs.Frozen, token);
        await inputs.WriteRoot(inputs.Root, database.Schema, instance, state.DatabaseId);
        string wrongRoot = Path.Combine(inputs.Root, "wrong-root");
        await inputs.WriteRoot(wrongRoot, database.Schema, instance, Guid.NewGuid());
        await Expect(inputs.Arguments(wrongRoot), 3, "Mismatch", "Unverified");

        await using var db = await database.Factory.OpenAsync(token);
        using var seed = db.CreateCommand();
        seed.CommandText = """
            INSERT INTO local_entry_accounts(account,phase) VALUES ('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES (7,'local',0,'Ab','ab',0,1,0,1,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100);
            INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(7,X'7B7D');
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """;
        await seed.ExecuteNonQueryAsync(token);
        byte[] migration = Convert.FromHexString(new string('B', 64));
        byte[] source = Convert.FromHexString(inputs.Binding.SourceDatabaseSha256);
        await MySqlLegacyGmReconciliationTests.SeedLedgerAsync(db, state.Modules, migration, source, 1, splitRoles: false, token);

        await Expect(inputs.Arguments(), 2, "Absent", "Match");
        byte[] persistedProof = await File.ReadAllBytesAsync(inputs.Proof, token);
        byte[] persistedFrozen = await File.ReadAllBytesAsync(inputs.Frozen, token);
        Check.True(originalProof.SequenceEqual(persistedProof));
        Check.True(originalFrozen.SequenceEqual(persistedFrozen));
        seed.CommandText = "SELECT COUNT(*) FROM local_character_receipts WHERE receipts_json=X'7B7D'";
        Check.Equal(1L, (long)(await seed.ExecuteScalarAsync(token))!);

        var (ledger, rows, batches) = await MySqlLegacyGmReconciliationTests.FingerprintAsync(db, migration, source, token);
        var original = JsonSerializer.Deserialize<LegacyGmFrozenIntentProof>(originalProof)!;
        var binding = new LegacyGmReviewedBinding(state.DatabaseId, instance, database.Factory.Port, database.Schema, state.Modules,
            new('E', 64), inputs.Binding.SourceDatabaseSha256, inputs.Binding.SourcePvfSha256, null,
            inputs.Binding.TemplateResourceHash, new('F', 64), new('1', 64), Convert.ToHexString(migration),
            ledger, rows, batches, LegacyGmClosedDisposition.Absent);
        var reviewed = MySqlLegacyGmReconciliationTests.SignReviewed(original.Kind, original.OperationId, binding, originalFrozen, inputs.Key);
        await File.WriteAllBytesAsync(inputs.Proof, JsonSerializer.SerializeToUtf8Bytes(reviewed), token);
        await Expect([.. inputs.Arguments(), "--pvf-sha256", binding.SourcePvfSha256], 2, "Absent", "Match");
        await Expect(inputs.Arguments(), 4, "Unsupported", "Unverified");
        await Expect([.. inputs.Arguments(wrongRoot), "--pvf-sha256", binding.SourcePvfSha256], 3, "Mismatch", "Unverified");
    }

    private static async Task Expect(string[] args, int exitCode, string status, string resources)
    {
        using var output = new StringWriter();
        Check.Equal(exitCode, await LegacyGmReconciliationCommand.RunAsync(args, output));
        using var report = JsonDocument.Parse(output.ToString());
        Check.Equal(2, report.RootElement.EnumerateObject().Count());
        Check.Equal(status, report.RootElement.GetProperty("status").GetString());
        Check.Equal(resources, report.RootElement.GetProperty("resourceMatch").GetString());
    }

    private sealed class FrozenInputs : IDisposable
    {
        private readonly string _suffix = Guid.NewGuid().ToString("N");
        private readonly LocalGmMailGrantCommand _intent = new("local", 7, 110, 3, Guid.NewGuid(), "original");
        public FrozenInputs(Guid? id = null)
        {
            Root = Path.Combine(Program.Work, "gm-reconcile-command-" + _suffix);
            Directory.CreateDirectory(Root);
            DatabaseId = id ?? Guid.NewGuid();
            Binding = new(DatabaseId, new('A', 64), new('B', 64), null, new('D', 64));
            Environment.SetEnvironmentVariable(KeyVariable, Convert.ToHexString(Key));
        }

        public Guid DatabaseId { get; }
        public string Root { get; }
        public string Frozen => Path.Combine(Root, "frozen.json");
        public string Proof => Path.Combine(Root, "proof.json");
        public string KeyVariable => "S9A1_GM_KEY_" + _suffix;
        public string MaintenanceVariable => "S9A1_GM_MAINTENANCE_" + _suffix;
        public byte[] Key { get; } = RandomNumberGenerator.GetBytes(32);
        public LegacyGmSourceBinding Binding { get; }

        public string[] Arguments(string? root = null) => ["--root", root ?? Root, "--reconcile-legacy-gm", "--frozen", Frozen,
            "--proof", Proof, "--key-env", KeyVariable, "--template-sha256", Binding.TemplateResourceHash.ToLowerInvariant()];

        public async Task WriteEvidence()
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Intent = _intent, State = "Queued", Created = DateTimeOffset.UtcNow, ResourceHash = Binding.TemplateResourceHash,
                Result = (string?)null
            });
            var proof = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.MailOutbox, _intent.OperationId, Binding, json, Key);
            await File.WriteAllBytesAsync(Frozen, json);
            await File.WriteAllBytesAsync(Proof, JsonSerializer.SerializeToUtf8Bytes(proof));
        }

        public Task WriteRoot(string root, string schema, Guid instance, Guid id)
        {
            string config = Path.Combine(root, "config");
            Directory.CreateDirectory(config);
            return File.WriteAllTextAsync(Path.Combine(config, "server.json"), JsonSerializer.Serialize(new
            {
                Storage = new
                {
                    Provider = "MySql",
                    MySql = new
                    {
                        Database = schema, ServerUuid = instance, DatabaseId = id,
                        MaintenanceConnectionStringEnvironmentVariable = MaintenanceVariable
                    }
                }
            }));
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(KeyVariable, null);
            Environment.SetEnvironmentVariable(MaintenanceVariable, null);
            CryptographicOperations.ZeroMemory(Key);
        }
    }
}

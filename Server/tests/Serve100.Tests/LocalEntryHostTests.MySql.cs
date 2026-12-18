using System.Data;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryHostTests
{
    private const string HostSecretVariable = "S9A1_MYSQL_FORMAL_HOST";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private sealed record HostStorage(MySqlConnectionFactory Factory, Guid DatabaseId, long BootstrapGeneration,
        string ReleaseSeedMarkerSha256, string PvfSha256, IReadOnlyDictionary<string,string> Environment,
        Func<string,string> Safe, CancellationToken Token);
    private sealed record OpeningFacts(Guid Owner, long Epoch, LocalEntryPhase Phase, ushort? Selected,
        ushort Character, long Revision, ushort Town, ushort Area, ushort X, ushort Y, byte Direction, byte State,
        long Cera, long Gold, long Coin, LocalTutorialProgress? Tutorial, string GameplaySha256, string ReceiptsJson);

    private static (string Trace,string Stop) PrepareEntryHostRoot(string root, HostStorage storage, string channelScript,
        string pvf, string probe, string? profile)
    {
        Directory.CreateDirectory(Path.Combine(root, "config"));
        BatTests.CopyHost(root);
        foreach (string bat in new[] { "START_SERVER.bat", "STOP_SERVER.bat" })
            File.Copy(Path.Combine(Program.Root, bat), Path.Combine(root, bat));
        const string trace = "runtime/logs/formal frames.jsonl", stop = "runtime/requests/formal stop.request";
        File.WriteAllText(Path.Combine(root, "config/server.json"), new JsonObject
        {
            ["Server"] = new JsonObject { ["Address"] = "127.0.0.1", ["ChannelPort"] = 0, ["GamePort"] = 0,
                ["ReceiveQueueCapacity"] = 1, ["SendQueueCapacity"] = 1, ["SessionQueueCapacity"] = 1 },
            ["Gameplay"] = new JsonObject { ["LocalAccountEnabled"] = true, ["ClientDelegatedCombatEnabled"] = true,
                ["ChannelScript"] = channelScript },
            ["TestModules"] = new JsonObject { ["CounterEnabled"] = false, ["SharedBoundaryEnabled"] = false },
            ["Storage"] = new JsonObject { ["Provider"] = "MySql", ["MySql"] = new JsonObject
                { ["Database"] = storage.Factory.Database, ["DatabaseId"] = storage.DatabaseId.ToString("D"),
                    ["ServerUuid"] = storage.Factory.ServerUuid.ToString("D"), ["ConnectionStringEnvironmentVariable"] = HostSecretVariable } },
            ["Diagnostics"] = new JsonObject { ["Frames"] = trace }, ["Lifecycle"] = new JsonObject { ["StopFile"] = stop },
            ["Resources"] = new JsonObject { ["Pvf"] = "missing default/Script.pvf", ["Probe"] = "missing/default", ["ClientProfile"] = "" }
        }.ToJsonString());
        File.WriteAllText(Path.Combine(root, "config/local.json"), new JsonObject
        {
            ["Resources"] = new JsonObject { ["Pvf"] = pvf, ["Probe"] = probe, ["ClientProfile"] = profile },
            ["Gameplay"] = new JsonObject { ["ExperienceMultiplier"] = 10 }
        }.ToJsonString());
        return (Path.GetFullPath(trace, root), Path.GetFullPath(stop, root));
    }

    private static async Task<OpeningFacts> ReadOpeningFacts(HostStorage storage)
    {
        await using var db = await storage.Factory.OpenAsync(storage.Token, dedicated: true);
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, storage.Token);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT a.owner,a.epoch,a.phase,a.selected_id,c.id,c.revision,c.town,c.area,c.x,c.y,c.direction,c.state,
                a.cera,c.gold,c.coin,c.gameplay_json,r.receipts_json
            FROM local_entry_accounts a JOIN local_entry_characters c ON c.account=a.account
                JOIN local_character_receipts r ON r.character_id=c.id WHERE a.account='local'
            """;
        OpeningFacts facts;
        await using (var row = await command.ExecuteReaderAsync(storage.Token))
        {
            Check.True(await row.ReadAsync(storage.Token));
            byte[] gameplay = row.GetFieldValue<byte[]>(15);
            var profile = JsonSerializer.Deserialize<LocalGameplayProfile>(gameplay)
                ?? throw new InvalidDataException("Opening character gameplay facts are missing.");
            facts = new(Guid.ParseExact(StrictUtf8.GetString(row.GetFieldValue<byte[]>(0)), "N"), row.GetInt64(1),
                (LocalEntryPhase)row.GetInt64(2), row.IsDBNull(3) ? null : checked((ushort)row.GetInt64(3)),
                checked((ushort)row.GetInt64(4)), row.GetInt64(5), checked((ushort)row.GetInt64(6)), checked((ushort)row.GetInt64(7)),
                checked((ushort)row.GetInt64(8)), checked((ushort)row.GetInt64(9)), checked((byte)row.GetInt64(10)), checked((byte)row.GetInt64(11)),
                row.GetInt64(12), row.GetInt64(13), row.GetInt64(14), profile.Tutorial,
                Convert.ToHexString(SHA256.HashData(gameplay)), StrictUtf8.GetString(row.GetFieldValue<byte[]>(16)));
            Check.True(!await row.ReadAsync(storage.Token));
        }
        await transaction.CommitAsync(storage.Token);
        return facts;
    }

    private static async Task<object> CompleteOpeningForOrdinaryEntry(Socket socket, HostStorage storage,
        OpeningFacts created, LocalCharacterTemplate template, InitialSkills initial)
    {
        Check.Equal(LocalEntryPhase.CharacterList, created.Phase);Check.True(created.Selected is null);
        Check.Equal("{}", created.ReceiptsJson);
        var selected = await ReadOpeningFacts(storage);
        Check.Equal(LocalEntryPhase.Selected, selected.Phase);Check.Equal((ushort?)created.Character, selected.Selected);
        Check.Equal((created.Owner, created.Epoch), (selected.Owner, selected.Epoch));
        Check.True(selected.Tutorial is { Completed: false });
        var target = selected.Tutorial!.ReturnPoint;
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("001F00000001"),90);
        var ack = await LocalEntryTests.ReadExpected(socket,1,143,90);Check.Bytes([1,0],ack.Body);
        var actor = await LocalEntryTests.ReadExpected(socket,0,2,90);AssertInitialActor(actor.Body,selected.Character,template,initial);
        var area = await LocalEntryTests.ReadExpected(socket,0,23,90);
        var areaReader = new InitialCursor(area.Body);
        areaReader.Word(selected.Character);areaReader.Dword(target.Town);areaReader.Byte(checked((byte)target.Area));
        areaReader.Word(target.X);areaReader.Word(target.Y);areaReader.Byte(target.Direction);areaReader.Byte(0);areaReader.End();
        var town = await LocalEntryTests.ReadExpected(socket,0,24,90);
        var townReader = new InitialCursor(town.Body);
        townReader.Byte(checked((byte)target.Town));townReader.Byte(checked((byte)target.Area));townReader.Word(1);townReader.Word(selected.Character);
        townReader.Word(target.X);townReader.Word(target.Y);townReader.Byte(target.Direction);townReader.Byte(0);townReader.End();
        var completed = await ReadOpeningFacts(storage);
        Check.Equal(LocalEntryPhase.Selected, completed.Phase);
        Check.Equal((selected.Owner, selected.Epoch, selected.Character, selected.Selected),
            (completed.Owner, completed.Epoch, completed.Character, completed.Selected));
        Check.Equal(selected.Revision+1, completed.Revision);
        Check.True(completed.Tutorial is { Completed: true });
        Check.Equal((target.Town,target.Area,target.X,target.Y,target.Direction,(byte)0),
            (completed.Town,completed.Area,completed.X,completed.Y,completed.Direction,completed.State));
        Check.Equal((created.Cera,created.Gold,created.Coin,created.ReceiptsJson),
            (completed.Cera,completed.Gold,completed.Coin,completed.ReceiptsJson));
        await LocalEntryTests.Send(socket,7,[],91);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,7,91)).Body);
        LocalEntryTests.AssertRoster(await LocalEntryTests.ReadExpected(socket,0,2,91),1,"HOSTENTRY");
        var returned = await ReadOpeningFacts(storage);
        Check.Equal(LocalEntryPhase.CharacterList, returned.Phase);Check.True(returned.Selected is null);
        await LocalEntryTests.Send(socket,4,[0,0],92);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,4,92)).Body[0]);
        await LocalEntryTests.ReadExpected(socket,0,1378,92);await ReadFarmingCounts(socket,92);
        var reselected = await ReadOpeningFacts(storage);
        Check.Equal(LocalEntryPhase.Selected, reselected.Phase);
        Check.Equal((completed.Owner,completed.Epoch,completed.Character,completed.ReceiptsJson),
            (reselected.Owner,reselected.Epoch,reselected.Character,reselected.ReceiptsJson));
        Check.True(reselected.Tutorial is { Completed: true });Check.Equal((byte)0,reselected.State);
        return new { Route="Supported selected-state native C143 completion",RequestBodyHex="001F00000001",
            Created=created,Selected=selected,Completed=completed,Returned=returned,Reselected=reselected,
            CompletionFrames=new[]{ack,actor,area,town}.Select(frame=>new{frame.Class,frame.Opcode,frame.Sequence,RawHex=Convert.ToHexString(frame.Raw)}),
            TutorialCombat="NOT_RUN",ClientUI="NOT_OBSERVED" };
    }

    private static async Task<HostStorage> PrepareHostStorage(MySqlTestDatabase fixture, string pvfSha256, CancellationToken token)
    {
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        var seed = await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);
        await using (var db = await fixture.Factory.OpenAsync(token, dedicated: true))
        {
            using var activate = db.CreateCommand();
            // This random test schema uses a fixture bootstrap, independently of reviewed release activation.
            activate.CommandText = "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1 AND phase='Validated'";
            Check.Equal(1, await activate.ExecuteNonQueryAsync(token));
        }
        await using (var bootstrap = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, token))
        {
            Check.Equal(1L, bootstrap.Generation);
            await new MySqlStateStore(bootstrap).InitializeLocalEntryAsync(token);
        }
        var (profile, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        var options = new MySqlConnectionStringBuilder(profile) { Database = fixture.Schema };
        var environment = new Dictionary<string,string> { [HostSecretVariable] = options.ConnectionString };
        var privateValues = environment.Values.Append(options.Password).Where(value => value.Length != 0)
            .SelectMany(value => new[] { value, JsonEncodedText.Encode(value).ToString() }).Distinct(StringComparer.Ordinal).ToArray();
        string Safe(string text)
        {
            foreach (string value in privateValues) text = text.Replace(value, "<redacted>", StringComparison.Ordinal);
            return text;
        }
        var storage = new HostStorage(fixture.Factory, prepared.DatabaseId, 1, seed.MarkerSha256, pvfSha256, environment, Safe, token);
        await CheckHostStorage(storage, 1, held: false);
        Check.Equal(1_000_000L, Scalar(fixture.Factory, "SELECT cera FROM local_entry_accounts", token));
        Check.Equal(0L, Scalar(fixture.Factory, "SELECT COUNT(*) FROM local_entry_characters", token));
        Check.Equal(0L, Scalar(fixture.Factory, "SELECT high_water FROM local_character_id_sequence", token));
        return storage;
    }

    private static async Task<MySqlStorageState> CheckHostStorage(HostStorage storage, long generation, bool held)
    {
        await using var db = await storage.Factory.OpenAsync(storage.Token, dedicated: true);
        var state = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", storage.Token)
            ?? throw new InvalidDataException("Formal Host storage state is missing.");
        Check.Equal(storage.DatabaseId, state.DatabaseId);
        Check.Equal("foundation,local-entry", state.Modules);
        Check.Equal(MySqlStoragePhase.Active, state.Phase);
        Check.True(state.WriteAdmissionOpened);
        Check.Equal(generation, state.WriterGeneration);
        Check.True(state.WriterConnection is > 0);
        using var ownership = MySqlWriteTransaction.OwnershipCommand(db, null, MySqlSchemaMigrations.LockName(storage.Factory));
        object? holder = await ownership.ExecuteScalarAsync(storage.Token);
        if (held) Check.Equal(state.WriterConnection!.Value, Convert.ToUInt64(holder));
        else Check.True(holder is null or DBNull, "The stopped test Host must release its MySQL writer lock.");
        return state;
    }

    private static async Task<string> DatabaseSnapshot(MySqlConnectionFactory factory, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token, dedicated: true);
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, token);
        var names = new List<string>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() ORDER BY TABLE_NAME";
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token)) names.Add(rows.GetString(0));
        }
        var tables = new List<object>();
        foreach (string name in names)
        {
            string quoted = "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SHOW CREATE TABLE " + quoted;
            string[] structureColumns;
            object?[] structure;
            await using (var row = await command.ExecuteReaderAsync(token))
            {
                Check.True(await row.ReadAsync(token));
                structureColumns = Enumerable.Range(0, row.FieldCount).Select(row.GetName).ToArray();
                structure = Enumerable.Range(0, row.FieldCount).Select(at => row.IsDBNull(at) ? null : row.GetValue(at)).ToArray();
                Check.True(!await row.ReadAsync(token));
            }
            command.CommandText = "SELECT * FROM " + quoted;
            await using var data = await command.ExecuteReaderAsync(token);
            string[] columns = Enumerable.Range(0, data.FieldCount).Select(data.GetName).ToArray();
            var rows = new List<string>();
            while (await data.ReadAsync(token))
                rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, data.FieldCount).Select(at => data.IsDBNull(at) ? null : data.GetValue(at)).ToArray()));
            rows.Sort(StringComparer.Ordinal);
            tables.Add(new { Name = name, StructureColumns = structureColumns, Structure = structure, Columns = columns, Rows = rows });
        }
        using var triggers = db.CreateCommand();
        triggers.Transaction = transaction;
        triggers.CommandText = "SHOW TRIGGERS";
        string[] triggerColumns;
        var triggerRows = new List<string>();
        await using (var rows = await triggers.ExecuteReaderAsync(token))
        {
            triggerColumns = Enumerable.Range(0, rows.FieldCount).Select(rows.GetName).ToArray();
            while (await rows.ReadAsync(token))
                triggerRows.Add(JsonSerializer.Serialize(Enumerable.Range(0, rows.FieldCount).Select(at => rows.IsDBNull(at) ? null : rows.GetValue(at)).ToArray()));
        }
        triggerRows.Sort(StringComparer.Ordinal);
        await transaction.CommitAsync(token);
        return JsonSerializer.Serialize(new { Tables = tables, Triggers = new { Columns = triggerColumns, Rows = triggerRows } });
    }

    private static string SnapshotHash(string snapshot) => Convert.ToHexString(SHA256.HashData(StrictUtf8.GetBytes(snapshot)));

    private static long Scalar(MySqlConnectionFactory factory, string sql, CancellationToken token)
    {
        using var db = factory.OpenAsync(token, dedicated: true).GetAwaiter().GetResult();
        using var command = new MySqlCommand(sql, db);
        return Convert.ToInt64(command.ExecuteScalarAsync(token).GetAwaiter().GetResult());
    }

    private static string Text(MySqlConnectionFactory factory, string sql, CancellationToken token)
    {
        using var db = factory.OpenAsync(token, dedicated: true).GetAwaiter().GetResult();
        using var command = new MySqlCommand(sql, db);
        return command.ExecuteScalarAsync(token).GetAwaiter().GetResult() switch
        {
            byte[] bytes => StrictUtf8.GetString(bytes),
            string text => text,
            _ => throw new InvalidDataException("The formal Host cold read expected UTF-8 text.")
        };
    }
}

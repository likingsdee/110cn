using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlLocalEntryIdentityTests
{
    private static readonly LocalCharacterTemplate Template =
        new(0, new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("Hp", 250)), new string('a', 64));

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL rename reservation rolls back with the name and preserves binary spelling and expiry", RenameReservation);
        yield return ("MySQL character ID high water survives highest-row deletion and refuses exhausted allocation", HighWater);
        yield return ("MySQL competing account owners and names serialize without leaking abandoned leases", CompetingOwners);
    }

    private static async Task RenameReservation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var list = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        list = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(list, "ÉOld", Template, 100, token));
        list = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(list, "Taken", Template, 101, token));
        var original = list.Characters[0];
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var entitled = original.Gameplay with { CharacterRename = new(LocalCharacterRenameRules.PurchaseSource, now - 1, 0, 0) };
        await using (var db = await fixture.Factory.OpenAsync(token, dedicated: true))
        {
            using var seed = db.CreateCommand();
            seed.CommandText = "UPDATE local_entry_characters SET gameplay_json=@gameplay WHERE id=@id";
            seed.Parameters.Add("@gameplay", MySqlDbType.LongBlob).Value = JsonSerializer.SerializeToUtf8Bytes(entitled);
            seed.Parameters.AddWithValue("@id", original.Id);
            Check.Equal(1, await seed.ExecuteNonQueryAsync(token));
        }
        list = await store.ReadLocalEntryAsync(list.OwnerGuid, list.Epoch, token);
        var request = new LocalCharacterRenameCommand(1, 0, "ÉOld", "ÉNew", 1);
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async () =>
        {
            using var duplicate = await store.PrepareCharacterRenameAsync(list, request with { NewName = "taken" }, now, token);
        });
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, """
            CREATE TRIGGER abort_rename BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic name update failure'
            """, token);
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
            {
                using var failed = await store.PrepareCharacterRenameAsync(list, request, now, token);
            });
        }
        finally { await MySqlCounterTests.ExecuteAsync(fixture.Factory, "DROP TRIGGER abort_rename", token); }
        Check.Equal(JsonSerializer.Serialize(list), JsonSerializer.Serialize(await store.ReadLocalEntryAsync(list.OwnerGuid, list.Epoch, token)));
        Check.Equal(0L, await Number(fixture, "SELECT COUNT(*) FROM local_name_reservations", token));
        Check.True(await store.IsLocalNameAvailableAsync(list, "ÉNew", token));
        await CheckUnlocked(fixture, token);

        var renamed = MySqlLocalEntryTests.Commit(await store.PrepareCharacterRenameAsync(list, request, now, token));
        var cold = await new MySqlStateStore(lease).ReadLocalEntryAsync(renamed.OwnerGuid, renamed.Epoch, token);
        Check.Equal("ÉNew", cold.Characters[0].Name);
        Check.Equal(original.Revision + 1, cold.Characters[0].Revision);
        Check.True(!await store.IsLocalNameAvailableAsync(cold, "ÉOLD", token));
        Check.True(await store.IsLocalNameAvailableAsync(cold, "éold", token));
        Check.True(!await store.IsLocalNameAvailableAsync(cold, "Éold ", token));
        await Check.ThrowsAsync<ArgumentException>(async () =>
        {
            using var invalid = await store.PrepareCreateAsync(cold, "Éold ", Template, 102, token);
        });

        await using (var db = await fixture.Factory.OpenAsync(token, dedicated: true))
        {
            using var command = db.CreateCommand();
            // Imported reservation keys can retain bytes that live character-name validation rejects.
            command.CommandText = "INSERT INTO local_name_reservations(name_key,character_id,expires_at) VALUES(@key,@id,@until)";
            command.Parameters.Add("@key", MySqlDbType.VarBinary).Value = Encoding.UTF8.GetBytes("Éold ");
            command.Parameters.AddWithValue("@id", original.Id);
            command.Parameters.AddWithValue("@until", now + LocalCharacterRenameRules.ReservationSeconds);
            Check.Equal(1, await command.ExecuteNonQueryAsync(token));
            command.CommandText = "SELECT name_key,character_id,expires_at FROM local_name_reservations WHERE name_key=@key";
            foreach (string spelling in new[] { "Éold", "Éold " })
            {
                byte[] expected = Encoding.UTF8.GetBytes(spelling);
                command.Parameters["@key"].Value = expected;
                await using var row = await command.ExecuteReaderAsync(token);
                Check.True(await row.ReadAsync(token));
                Check.Bytes(expected, row.GetFieldValue<byte[]>(0));
                Check.Equal((long)original.Id, row.GetInt64(1));
                Check.Equal(now + LocalCharacterRenameRules.ReservationSeconds, row.GetInt64(2));
                Check.True(!await row.ReadAsync(token));
            }
            command.Parameters["@key"].Value = Encoding.UTF8.GetBytes("Éold");
            command.CommandText = "UPDATE local_name_reservations SET expires_at=1 WHERE name_key=@key";
            Check.Equal(1, await command.ExecuteNonQueryAsync(token));
            command.Parameters["@key"].Value = Encoding.UTF8.GetBytes("Éold ");
            command.CommandText = "SELECT expires_at FROM local_name_reservations WHERE name_key=@key";
            Check.Equal(now + LocalCharacterRenameRules.ReservationSeconds, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
        }
        Check.True(await store.IsLocalNameAvailableAsync(cold, "ÉOLD", token));
        var reused = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(cold, "ÉOld", Template, 103, token));
        Check.Equal("ÉOld", reused.Characters[2].Name);
        Check.Equal(2L, await Number(fixture, "SELECT COUNT(*) FROM local_name_reservations", token));
    }

    private static async Task HighWater()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture, 163);
        var store = new MySqlStateStore(lease);
        var list = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        list = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(list, "Lower", Template, 100, token));
        list = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(list, "Highest", Template, 101, token));
        Check.Equal((ushort)165, list.Characters[1].Id);
        // Simulate a historical deletion while retaining the imported allocator high water.
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, """
            DELETE FROM local_character_receipts WHERE character_id=165;
            DELETE FROM local_entry_characters WHERE id=165
            """, token);
        list = await store.ReadLocalEntryAsync(list.OwnerGuid, list.Epoch, token);
        var created = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(list, "Fresh", Template, 102, token));
        Check.Equal((ushort)166, created.Characters[1].Id);
        Check.Equal(list.Characters[0].Id, created.Characters[0].Id);
        Check.Equal(166L, await Number(fixture, "SELECT high_water FROM local_character_id_sequence", token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, "UPDATE local_character_id_sequence SET high_water=65534", token);
        var last = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(created, "LastId", Template, 103, token));
        Check.Equal(ushort.MaxValue, last.Characters[2].Id);
        await Check.ThrowsAsync<LocalEntryCapacityException>(async () =>
        {
            using var exhausted = await store.PrepareCreateAsync(last, "Unwritten", Template, 104, token);
        });
        Check.Equal(JsonSerializer.Serialize(last), JsonSerializer.Serialize(await store.ReadLocalEntryAsync(last.OwnerGuid, last.Epoch, token)));
        await CheckUnlocked(fixture, token);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, """
            DELETE FROM local_character_receipts WHERE character_id=65535;
            DELETE FROM local_entry_characters WHERE id=65535
            """, token);
        var cold = await new MySqlStateStore(lease).ReadLocalEntryAsync(last.OwnerGuid, last.Epoch, token);
        await Check.ThrowsAsync<LocalEntryCapacityException>(async () =>
        {
            using var exhausted = await store.PrepareCreateAsync(cold, "Unwritten", Template, 105, token);
        });
        Check.Equal(65535L, await Number(fixture, "SELECT high_water FROM local_character_id_sequence", token));
        Check.Equal(2L, await Number(fixture, "SELECT COUNT(*) FROM local_entry_characters", token));
        Check.Equal(2L, await Number(fixture, "SELECT COUNT(*) FROM local_character_receipts", token));
        Check.True(await store.IsLocalNameAvailableAsync(cold, "Unwritten", token));
        await CheckUnlocked(fixture, token);
        var replacement = MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(Guid.NewGuid(), token));
        Check.Equal(cold.Epoch + 1, replacement.Epoch);
    }

    private static async Task CompetingOwners()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        Guid abandonedOwner = Guid.NewGuid(), owner = Guid.NewGuid();
        await using var observer = await fixture.Factory.OpenAsync(token, dedicated: true);
        await fixture.Factory.ClearPoolAsync();
        var beforeLogin = await ReadConnectionIds(observer, token);
        using var abandoned = await store.PrepareLoginAsync(abandonedOwner, token);
        ulong loginHolder = await PreparedConnectionId(observer, beforeLogin, token);
        Check.Equal(1L, abandoned.Proposed.Epoch);
        var waiting = Login(owner);
        try
        {
            Check.Equal(0L, await Number(fixture, "SELECT epoch FROM local_entry_accounts", token));
            Check.Equal(1L, await Number(fixture, "SELECT COUNT(*) FROM local_entry_accounts WHERE owner IS NULL", token));
            await WaitForAccountLock(observer, loginHolder, waiting, token);
            Check.True(!waiting.IsCompleted, "A competing login must wait for the prepared account owner");
        }
        finally { abandoned.Dispose(); await waiting; }
        var current = await waiting;
        Check.Equal((owner, 1L), (current.OwnerGuid, current.Epoch));
        current = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(current,
            current with { Phase = LocalEntryPhase.CharacterList }, false, token));
        await fixture.Factory.ClearPoolAsync();
        var beforeCreate = await ReadConnectionIds(observer, token);
        using var first = await store.PrepareCreateAsync(current, "RaceName", Template, 100, token);
        ulong createHolder = await PreparedConnectionId(observer, beforeCreate, token);
        var contender = CompetingCreate(current);
        try
        {
            Check.Equal(0L, await Number(fixture, "SELECT COUNT(*) FROM local_entry_characters", token));
            await WaitForAccountLock(observer, createHolder, contender, token);
            Check.True(!contender.IsCompleted, "A competing create must wait for the same account transaction");
            first.Commit();
        }
        finally { first.Dispose(); await contender; }
        Check.True(!await contender, "ASCII-equivalent competing names must have one winner");
        var cold = await new MySqlStateStore(lease).ReadLocalEntryAsync(current.OwnerGuid, current.Epoch, token);
        Check.Equal((ushort)1, cold.Characters.Single().Id);
        Check.Equal("RaceName", cold.Characters.Single().Name);
        Check.Equal(1L, await Number(fixture, "SELECT high_water FROM local_character_id_sequence", token));
        Check.Equal(1L, await Number(fixture, "SELECT COUNT(*) FROM local_character_receipts", token));
        await CheckUnlocked(fixture, token);
        var replacement = await Login(Guid.NewGuid());
        Check.Equal(cold.Epoch + 1, replacement.Epoch);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var stale = await store.PrepareCreateAsync(cold, "StaleName", Template, 102, token);
        });
        await Check.ThrowsAsync<LocalEntryLeaseException>(() => store.IsLocalNameAvailableAsync(cold, "StaleName", token));
        await store.ReleaseOwnerAsync(owner, token);
        var afterRelease = await store.ReadLocalEntryAsync(replacement.OwnerGuid, replacement.Epoch, token);
        Check.Equal(replacement.OwnerGuid, afterRelease.OwnerGuid);
        Check.Equal(replacement.Epoch, afterRelease.Epoch);
        Check.Equal(1L, await Number(fixture, "SELECT high_water FROM local_character_id_sequence", token));
        Check.Equal(1L, await Number(fixture, "SELECT COUNT(*) FROM local_character_receipts", token));
        await CheckUnlocked(fixture, token);

        async Task<LocalAccountSnapshot> Login(Guid nextOwner) =>
            MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(nextOwner, token));
        async Task<bool> CompetingCreate(LocalAccountSnapshot expected)
        {
            try
            {
                _ = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(expected, "RACENAME", Template, 101, token));
                return true;
            }
            catch (LocalEntryNameTakenException) { return false; }
        }
    }

    private static async Task<HashSet<ulong>> ReadConnectionIds(MySqlConnection observer, CancellationToken token)
    {
        using var command = observer.CreateCommand();
        command.CommandText = "SHOW FULL PROCESSLIST";
        await using var rows = await command.ExecuteReaderAsync(token);
        var ids = new HashSet<ulong>();
        while (await rows.ReadAsync(token))
            if (!rows.IsDBNull(3) && rows.GetString(3) == observer.Database)
                ids.Add(rows.GetUInt64(0));
        return ids;
    }

    private static async Task<ulong> PreparedConnectionId(MySqlConnection observer, HashSet<ulong> before, CancellationToken token)
    {
        // Clearing this fixture's idle pool makes the prepared business connection the only new session.
        var added = (await ReadConnectionIds(observer, token)).Except(before).ToArray();
        Check.Equal(1, added.Length);
        return added.Single();
    }

    private static async Task WaitForAccountLock(MySqlConnection observer, ulong preparedConnection, Task pending,
        CancellationToken token)
    {
        while (true)
        {
            Check.True(!pending.IsCompleted, "The competing operation completed before its account-row wait was observed");
            using var command = observer.CreateCommand();
            command.CommandText = "SHOW FULL PROCESSLIST";
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                while (await rows.ReadAsync(token))
                {
                    ulong id = rows.GetUInt64(0);
                    if (id != preparedConnection && id != (ulong)observer.ServerThread &&
                        !rows.IsDBNull(3) && rows.GetString(3) == observer.Database && !rows.IsDBNull(7) &&
                        rows.GetString(7).Contains("FROM local_entry_accounts WHERE account='local' FOR UPDATE", StringComparison.Ordinal))
                    {
                        Check.True(!pending.IsCompleted);
                        return;
                    }
                }
            }
            await Task.Delay(10, token);
        }
    }

    private static async Task<long> Number(MySqlTestDatabase fixture, string sql, CancellationToken token)
    {
        await using var db = await fixture.Factory.OpenAsync(token, dedicated: true);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(token));
    }

    private static async Task CheckUnlocked(MySqlTestDatabase fixture, CancellationToken token)
    {
        await using var db = await fixture.Factory.OpenAsync(token, dedicated: true);
        await using var transaction = await db.BeginTransactionAsync(token);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        foreach (string sql in new[]
        {
            "SELECT account FROM local_entry_accounts WHERE account='local' FOR UPDATE NOWAIT",
            "SELECT high_water FROM local_character_id_sequence WHERE account='local' FOR UPDATE NOWAIT",
            "SELECT singleton FROM s9a1_storage_state WHERE singleton=1 FOR UPDATE NOWAIT"
        })
        {
            command.CommandText = sql;
            Check.True(await command.ExecuteScalarAsync(token) is not null);
        }
        await transaction.RollbackAsync(token);
    }
}

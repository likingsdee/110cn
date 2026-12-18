using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task GuildExtensionPersistence()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture);
        var storage = new MySqlStateStore(lease);
        var roster = await Roster(storage, Guid.NewGuid());
        roster = Commit(await storage.PrepareCreateAsync(roster, "雪山", Template, 100, default));
        var actor = roster.Characters.Single();
        var selected = Commit(await storage.PrepareSaveAsync(roster,
            roster with { Phase = LocalEntryPhase.Selected, Selected = actor }, false, default));

        string folder = Path.Combine(Path.GetTempPath(), "serve100-guild-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "guild110-state.json");
        try
        {
            File.WriteAllText(file, "{\"Version\":1,\"Guilds\":null}");
            Check.Throws<InvalidDataException>(() => _ = new Client110GuildStateStore(file, storage));

            File.WriteAllText(file, """
                {"Version":1,"Guilds":{"1":{"GuildId":1,"CachedName":"旧公会","PublicFunds":37,
                "Members":{"1":{"CharacterId":1,"CharacterName":"雪山","GuildCoin":50}}}}}
                """);
            byte[] original = File.ReadAllBytes(file);
            var guild = new Client110GuildStateStore(file, storage);
            Check.Equal(37u, guild.Read(1, DateTimeOffset.UtcNow, row => row.PublicFunds));
            Check.Equal(50u, Balance(guild));
            guild.Mutate(1, DateTimeOffset.UtcNow, row => row.CachedMasterName = "已更新");
            var reopened = new Client110GuildStateStore(file, new MySqlStateStore(lease));
            Check.Equal("已更新", reopened.Read(1, DateTimeOffset.UtcNow, row => row.CachedMasterName));
            Check.Throws<InvalidOperationException>(() => guild.Mutate(1, DateTimeOffset.UtcNow, row =>
            {
                row.Members[actor.Id].GuildCoin++;
                return Balance(reopened);
            }));
            Check.Equal(50u, Balance(reopened));
            reopened.Mutate(1, DateTimeOffset.UtcNow, row => ++row.Members[actor.Id].GuildCoin);
            Check.Equal(51u, Balance(guild));

            await using var db = await fixture.Factory.OpenAsync(default);
            using var sql = db.CreateCommand();
            sql.Parameters.AddWithValue("@id", actor.Id);
            sql.CommandText = """
                INSERT INTO local_guilds(id,name,name_key,master_id,mark,created) VALUES(1,'guild',X'6775696c64',@id,1,0);
                INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@id,1,1)
                """;
            await sql.ExecuteNonQueryAsync();

            using (var rollback = await BeginClaim())
            {
                Check.True(await storage.TryAwardClient110GuildCoinAsync(rollback, selected, 500, DateTimeOffset.UtcNow, default));
                Check.Equal(51u, Balance(reopened));
            }
            Check.Equal(51u, Balance(guild));

            using (var claim = await BeginClaim())
            {
                // C1758 performs other reads before this call and therefore has an
                // established repeatable-read snapshot. The balance read must still lock.
                reopened.Mutate(1, DateTimeOffset.UtcNow, row => ++row.Members[actor.Id].GuildCoin);
                Check.True(await storage.TryAwardClient110GuildCoinAsync(claim, selected, 500, DateTimeOffset.UtcNow, default));
                var concurrent = Task.Run(() => reopened.Mutate(1, DateTimeOffset.UtcNow, row => ++row.Members[actor.Id].GuildCoin));
                var first = await Task.WhenAny(concurrent, Task.Delay(100));
                Check.True(first != concurrent);
                claim.Commit();
                Check.Equal(553u, await concurrent.WaitAsync(TimeSpan.FromSeconds(5)));
            }

            reopened.Mutate(1, DateTimeOffset.UtcNow, row => row.Members[actor.Id].GuildCoin = 9600u);
            using (var capped = await BeginClaim())
                Check.True(!await storage.TryAwardClient110GuildCoinAsync(capped, selected, 500, DateTimeOffset.UtcNow, default));
            Check.Equal(9600u, Balance(guild));
            Check.Bytes(original, File.ReadAllBytes(file));

            uint Balance(Client110GuildStateStore store) => store.Read(1, DateTimeOffset.UtcNow, row => row.Members[actor.Id].GuildCoin);

            async Task<MySqlWriteTransaction> BeginClaim()
            {
                var write = await lease.BeginWriteAsync(default, System.Data.IsolationLevel.RepeatableRead);
                try
                {
                    using var locks = write.Connection.CreateCommand();
                    locks.Transaction = write.Transaction;
                    locks.CommandText = """
                        SELECT 1 FROM local_entry_accounts WHERE account='local' FOR UPDATE;
                        SELECT 1 FROM local_entry_characters WHERE id=@id FOR UPDATE;
                        SELECT phase FROM local_entry_accounts WHERE account='local';
                        """;
                    locks.Parameters.AddWithValue("@id", actor.Id);
                    await using var results = await locks.ExecuteReaderAsync();
                    while (await results.NextResultAsync()) await results.ReadAsync();
                    return write;
                }
                catch
                {
                    write.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(folder);
        }
    }
}

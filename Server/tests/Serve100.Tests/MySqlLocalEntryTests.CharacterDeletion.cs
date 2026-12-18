using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task DeleteCharacter()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture, 40);
        ILocalEntryStore store = new MySqlStateStore(lease);
        var roster = await Roster(store, Guid.NewGuid());
        roster = Commit(await store.PrepareCreateAsync(roster, "雪山", Template, 100, default));
        roster = Commit(await store.PrepareCreateAsync(roster, "白河", Template, 101, default));
        var target = roster.Characters[1];
        var sibling = roster.Characters[0];

        var selected = Commit(await store.PrepareSaveAsync(roster,
            roster with { Phase = LocalEntryPhase.Selected, Selected = target }, false, default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var invalid = await store.PrepareDeleteCharacterAsync(selected, target, default);
        });
        roster = Commit(await store.PrepareSaveAsync(selected,
            selected with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, default));

        var other = Commit(await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:2", default));
        other = Commit(await store.PrepareSaveAsync(other, other with { Phase = LocalEntryPhase.CharacterList }, false, default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var foreign = await store.PrepareDeleteCharacterAsync(other, target, default);
        });

        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        sql.Parameters.AddWithValue("@id", target.Id);
        sql.Parameters.AddWithValue("@sibling", sibling.Id);
        sql.CommandText = """
            INSERT INTO local_guilds(id,name,name_key,master_id,mark,created) VALUES(1,'guild',X'6775696c64',@sibling,1,0);
            INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(@id,1,X'7b7d')
            """;
        await sql.ExecuteNonQueryAsync();
        await using (var approval = await db.BeginTransactionAsync())
        {
            sql.Transaction = approval;
            sql.CommandText = "INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@id,1,1)";
            await sql.ExecuteNonQueryAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var deleting = store.PrepareDeleteCharacterAsync(roster, target, deadline.Token).AsTask();
            try
            {
                await Task.Delay(100);
                Check.True(!deleting.IsCompleted, "Deletion passed a competing FK holder before guild approval committed");
                await approval.CommitAsync();
                await Check.ThrowsAsync<LocalCharacterDeleteBlockedException>(async () =>
                {
                    using var blocked = await deleting;
                });
            }
            finally
            {
                deadline.Cancel();
                sql.Transaction = null;
            }
        }
        sql.CommandText = """
            DELETE FROM local_guild_members WHERE character_id=@id;
            DELETE FROM local_guilds WHERE id=1;
            CREATE TRIGGER fail_character_delete BEFORE DELETE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic character delete failure'
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
        {
            using var failed = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            SELECT (SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=@id)
                 + (SELECT COUNT(*) FROM local_character_receipts WHERE character_id=@id)
                 + (SELECT COUNT(*) FROM local_name_reservations WHERE character_id=@id)
            """;
        Check.Equal(2L, Convert.ToInt64(await sql.ExecuteScalarAsync()));
        var unchanged = await store.ReadLocalEntryAsync(roster.OwnerGuid, roster.Epoch, default);
        Check.True(unchanged.Characters.Select(character => character.Id).SequenceEqual(new[] { sibling.Id, target.Id }));

        sql.CommandText = """
            DROP TRIGGER fail_character_delete;
            INSERT INTO local_raid_attempts(
                raid_id,character_id,account,raid_type,source_identity,admission_manifest,admission_receipt,runtime_lease,
                retry_policy_json,policy_json,admitted_day_start,admitted_week_start,day_start,week_start,state,credited)
            VALUES(REPEAT('a',32),@id,'local',3,REPEAT('b',64),REPEAT('c',64),'{}',REPEAT('d',32),'{}','{}',100,0,100,0,0,0)
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalCharacterDeleteBlockedException>(async () =>
        {
            using var active = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            UPDATE local_raid_attempts SET state=2,credited=1 WHERE character_id=@id;
            INSERT INTO local_raid_reward_entitlements(raid_id,character_id,account,pending,entitlement_json)
            VALUES(REPEAT('a',32),@id,'local',1,'{}')
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalCharacterDeleteBlockedException>(async () =>
        {
            using var pending = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            UPDATE local_raid_reward_entitlements SET pending=0 WHERE character_id=@id;
            INSERT INTO local_raid_bidding_auctions(raid_id,revision,phase,creation_json,auction_json)
            VALUES(REPEAT('a',32),0,1,JSON_OBJECT('Members',JSON_ARRAY(JSON_OBJECT('Uid',@id))),'{}')
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalCharacterDeleteBlockedException>(async () =>
        {
            using var bidding = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            UPDATE local_raid_bidding_auctions SET phase=3;
            INSERT INTO local_raid_bidding_credits(credit_key,raid_id,character_id,account,kind,gold,claimed,credit_json)
            VALUES('synthetic-credit',REPEAT('a',32),@id,'local',2,5000,0,'{}')
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalCharacterDeleteBlockedException>(async () =>
        {
            using var unclaimed = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            UPDATE local_raid_bidding_credits SET claimed=1 WHERE character_id=@id;
            INSERT INTO local_raid_phase_reward_credits(character_id,raid_type,stage_index,day_start,raid_id)
            VALUES(@id,3,4,100,REPEAT('a',32));
            INSERT INTO local_raid_shared_currency_credits(
                raid_id,stage_index,character_id,account,item_id,week_start,requested,granted,policy_identity,clip_json)
            VALUES(REPEAT('a',32),4,@id,'local',10308807,0,25,24,REPEAT('e',64),'{}')
            """;
        await sql.ExecuteNonQueryAsync();
        using (var abandoned = await store.PrepareDeleteCharacterAsync(roster, target, default))
            Check.Equal(sibling.Id, abandoned.Proposed.Characters.Single().Id);
        var deleted = Commit(await store.PrepareDeleteCharacterAsync(roster, target, default));
        Check.Equal(sibling.Id, deleted.Characters.Single().Id);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var duplicate = await store.PrepareDeleteCharacterAsync(roster, target, default);
        });
        sql.CommandText = """
            INSERT INTO local_guilds(id,name,name_key,master_id,mark,created) VALUES(1,'guild',X'6775696c64',@sibling,1,0);
            """;
        await sql.ExecuteNonQueryAsync();
        sql.CommandText = "INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@id,1,1)";
        await Check.ThrowsAsync<MySqlException>(async () => await sql.ExecuteNonQueryAsync());
        var relogged = await Roster(store, Guid.NewGuid());
        Check.Equal(sibling.Id, relogged.Characters.Single().Id);
        Check.True(!await store.IsLocalNameAvailableAsync(relogged, target.Name, default));
        sql.CommandText = "UPDATE local_character_id_sequence SET high_water=@sibling WHERE account='local'";
        await sql.ExecuteNonQueryAsync();
        var added = Commit(await store.PrepareCreateAsync(relogged, "长风", Template, 102, default));
        var replacement = added.Characters.Single(character => character.Id != sibling.Id);
        Check.Equal(target.StorageSlot, replacement.StorageSlot);
        Check.True(replacement.Id > target.Id);
        sql.CommandText = """
            SELECT (SELECT COUNT(DISTINCT character_id) FROM local_raid_attempts
                    WHERE account='local' AND raid_type=3 AND admitted_day_start=100),
                   (SELECT SUM(granted) FROM local_raid_shared_currency_credits
                    WHERE account='local' AND week_start=0 AND item_id=10308807),
                   (SELECT SUM(gold) FROM local_raid_bidding_credits WHERE raid_id=REPEAT('a',32)),
                   (SELECT COUNT(*) FROM local_raid_reward_entitlements WHERE character_id=@id AND pending=0),
                   (SELECT COUNT(*) FROM local_raid_phase_reward_credits WHERE character_id=@id)
            """;
        await using var history = await sql.ExecuteReaderAsync();
        Check.True(await history.ReadAsync());
        Check.Equal(1L, history.GetInt64(0));
        Check.Equal(24L, history.GetInt64(1));
        Check.Equal(5000L, history.GetInt64(2));
        Check.Equal(1L, history.GetInt64(3));
        Check.Equal(1L, history.GetInt64(4));
    }
}

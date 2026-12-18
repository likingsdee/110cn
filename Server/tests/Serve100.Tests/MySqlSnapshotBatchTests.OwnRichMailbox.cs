using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    private static async Task OwnRichMailboxTownScene()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty), new string('A', 64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "RichMailbox", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "RichSibling", template, 101, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters[0] }, false, token));
        ushort id = account.Selected!.Id;
        await using var db = await fixture.Factory.OpenAsync(token);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id;
            INSERT INTO local_character_mail_rows VALUES(@id,0,X'',0,REPLACE(UUID(),'-',''));
            INSERT INTO local_character_mail_rows
            SELECT @id,1,CAST(j.pos AS CHAR),j.pos-1,j.letter
            FROM JSON_TABLE(@letters,'$[*]' COLUMNS(pos FOR ORDINALITY,letter JSON PATH '$')) j
            """;
        cmd.Parameters.AddWithValue("@id", id);
        var profile = JsonSerializer.SerializeToNode(account.Selected.Gameplay)!.AsObject();
        profile["Mailbox"]!.AsObject()["RowsVersion"] = 1;
        profile["Padding"] = new string('P', 220000);
        cmd.Parameters.AddWithValue("@profile", profile.ToJsonString());
        var item = new LocalItemTemplate(101, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, 1, new string('B',64));
        var letters = Enumerable.Range(1, 436).Select(i => new LocalMail(i, $"mail-{i}", $"fp-{i}",
            "sender", "history", new string('M', 1800), 0, (uint)i,
            [new LocalMailAttachment(i, new LocalItemAsset(Guid.NewGuid(), item, 1, 0, 65, new(0, 0), [], []), true)],
            true, false, true)).ToArray();
        cmd.Parameters.AddWithValue("@letters", JsonSerializer.Serialize(letters));
        await cmd.ExecuteNonQueryAsync(token);
        account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        List<double> timings = [];
        List<int> identities = [];
        for (int step = 0; step < 12; step++)
        {
            var next = Move(account);
            var selected = next.Selected!;
            var (saved, commands) = await TraceSnapshot(async () =>
            {
                long start = Stopwatch.GetTimestamp();
                using var write = await store.PrepareSaveAsync(account, next, false, token);
                timings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                write.Commit();
                return write.Proposed;
            });
            identities.Add(commands.Count(sql => sql.Contains("WITH related AS", StringComparison.Ordinal)));
            Check.Equal(selected.Revision, saved.Selected!.Revision);
            Check.Equal(selected.Town, saved.Selected.Town);
            Check.Equal(436, saved.Selected.Gameplay.Mailbox.Mails.Length);
            Check.True(ReferenceEquals(account.Selected!.Gameplay.Mailbox, saved.Selected.Gameplay.Mailbox));
            Check.Equal(account.Characters[1].Revision, saved.Characters[1].Revision);
            account = saved;
        }
        Console.WriteLine($"OWN_MAIL_TOWN prepare_ms={string.Join(',', timings.Select(t => t.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))} identity_queries={string.Join(',', identities)}");
        Check.True(identities.All(count => count == 1), "Scene position saves should audit identity once per transaction.");

        cmd.CommandText = """
            UPDATE local_character_mail_rows SET payload=@changed WHERE character_id=@id AND kind=1 AND entry_key='1';
            UPDATE local_character_mail_rows SET payload=REPLACE(UUID(),'-','') WHERE character_id=@id AND kind=0;
            """;
        cmd.Parameters.AddWithValue("@changed", JsonSerializer.Serialize(letters[0] with { Body = "New body" }));
        await cmd.ExecuteNonQueryAsync(token);
        var offeredMailbox = account.Selected!.Gameplay.Mailbox;
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account, Move(account), false, token));
        Check.True(!ReferenceEquals(offeredMailbox, account.Selected!.Gameplay.Mailbox));
        Check.Equal("New body", account.Selected.Gameplay.Mailbox.Mails[0].Body);
        Check.Equal(436, account.Selected.Gameplay.Mailbox.Mails.Length);

        // Both receipts retire the same UID. The audit rejects the save and
        // the position UPDATE preceding the audit is rolled back.
        cmd.CommandText = """
            INSERT INTO local_character_mail_rows VALUES (@id,4,'1',0,@first),(@id,4,'2',0,@second);
            UPDATE local_character_mail_rows SET payload=REPLACE(UUID(),'-','') WHERE character_id=@id AND kind=0;
            """;
        var expired = new LocalMailExpiredDiscardReceipt(1, letters[0].Attachments[0].Asset, 10);
        cmd.Parameters.AddWithValue("@first", JsonSerializer.Serialize(expired));
        cmd.Parameters.AddWithValue("@second", JsonSerializer.Serialize(expired with { ClaimId = 2 }));
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var unexpected = await store.PrepareSaveAsync(account, Move(account), false, token);
        });
        cmd.CommandText = "SELECT revision FROM local_entry_characters WHERE id=@id";
        Check.Equal(account.Selected.Revision, Convert.ToInt64(await cmd.ExecuteScalarAsync(token)));

        static LocalAccountSnapshot Move(LocalAccountSnapshot before)
        {
            var previous = before.Selected!;
            var moved = previous with { Town = (ushort)(previous.Town == 38 ? 37 : 38), Area = 1,
                Revision = previous.Revision + 1 };
            return before with { Selected = moved, Characters = before.Characters.Replace(previous, moved) };
        }
    }

    private static async Task RowMailboxPreservesPetClockDoublePrecisionOnRoomSelection()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty), new string('A', 64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "PetDoubleSel", template, 100, token));
        ushort id = account.Characters[0].Id;

        const double exactBaseline = 63.445750000000004d;
        var petTemplate = new LocalSpecialTemplate(1000001, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, new string('A', 64));
        var petClock = new LocalPetSatietyClock(account.OwnerGuid, account.Epoch, 1_795_765_727_025L, exactBaseline,
            LocalPetClockMode.Recovering, 60, 360, 100, new string('B', 64));
        var petDetail = new LocalPetDetail(Guid.NewGuid(), 1, "Pet", 1, 0, 63, 0, 0, 0, 0, 0) { SatietyClock = petClock };
        var petAsset = new LocalSpecialAsset(Guid.NewGuid(), petTemplate, 3, 26, new LocalItemAttributes(1, 0),
            ImmutableArray.Create(new byte[153]), Pet: petDetail);
        var seededGameplay = account.Characters[0].Gameplay with
        {
            Initialized = true,
            SpecialAssets = new LocalSpecialAssetsState([petAsset])
        };
        var profileNode = JsonSerializer.SerializeToNode(seededGameplay)!.AsObject();
        profileNode["Mailbox"]!.AsObject()["RowsVersion"] = 1;

        var item = new LocalItemTemplate(101, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new string('C', 64));
        var letter = new LocalMail(1001, "mail-1001", new string('D', 64), "GM", "Title", "Body", 0, 1000,
            [new LocalMailAttachment(2001, new LocalItemAsset(Guid.NewGuid(), item, 1, 0, 65, new(0, 0), ImmutableArray.Create(new byte[119]), []), false)],
            false, false, false);

        await using (var db = await fixture.Factory.OpenAsync(token))
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE local_entry_characters
                SET town=78, area=0, x=658, y=395, direction=5, state=0,
                    return_town=137, return_area=0, return_x=518, return_y=145, return_direction=5,
                    gameplay_json=@profile
                WHERE id=@id;
                INSERT INTO local_character_mail_rows VALUES(@id,0,X'',0,REPLACE(UUID(),'-',''));
                INSERT INTO local_character_mail_rows VALUES(@id,1,'1001',0,@letter);
                """;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@profile", profileNode.ToJsonString());
            cmd.Parameters.AddWithValue("@letter", JsonSerializer.Serialize(letter));
            await cmd.ExecuteNonQueryAsync(token);
        }

        // 1. 模拟 C8 列表读档（建立 roster 邮箱版本缓存）
        var before = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        Check.Equal(exactBaseline, before.Characters[0].Gameplay.SpecialAssets.Items[0].Pet!.SatietyClock!.Baseline);
        Check.Equal(1, before.Characters[0].Gameplay.Mailbox.Mails.Length);

        // 2. 模拟 C4 城外选角：先冷读 ReadLocalEntryAsync，再 PrepareSaveAsync（命中 offeredRoster）并触发 IsRoomSelection
        var current = await store.ReadLocalEntryAsync(before.OwnerGuid, before.Epoch, token);
        var outdoor = current.Characters[0];
        var roomSelected = outdoor with
        {
            Town = 38, Area = 1, X = 561, Y = 234, Direction = 5, State = 0,
            RoomReturnPoint = new LocalTownPoint(78, 0, 658, 395, 5),
            Revision = outdoor.Revision + 1
        };
        var next = current with
        {
            Phase = LocalEntryPhase.Selected,
            Selected = roomSelected,
            Characters = current.Characters.Select(c => c.Id == roomSelected.Id ? roomSelected : c).ToImmutableArray()
        };
        var saved = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(before, next, false, token));
        Check.Equal(LocalEntryPhase.Selected, saved.Phase);
        Check.Equal((ushort)38, saved.Selected!.Town);
        Check.Equal((ushort)1, saved.Selected.Area);
        Check.Equal(exactBaseline, saved.Selected.Gameplay.SpecialAssets.Items[0].Pet!.SatietyClock!.Baseline);
        Check.Equal(1, saved.Selected.Gameplay.Mailbox.Mails.Length);
    }
}

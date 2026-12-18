using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private static async Task ContainerMoveScopedFences()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        var account = await CostCharacter(store, token);
        await MySqlCounterTests.ExecuteAsync(database.Factory, """
            UPDATE local_entry_accounts SET cargo_capacity=40 WHERE account='local';
            UPDATE local_entry_characters SET level=100,bag_expansion=24,personal_capacity_100=152,
                stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',100000)
            WHERE account='local';
            INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',22,4102444800)
            """, token);
        account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        var before = await store.ReadAssetsAsync(account, token);

        // Seed row-backed mailbox + large profile payload + assets across bag/cargo/worn/medal/shared.
        var mail = new LocalMail(1, "scoped:mail:1", "fp1", "System", "Scoped", "Body", 0, 1770000000, []);
        var mailbox = new LocalMailboxState([mail],
            ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty.Add(mail.DeliveryKey, new(mail.Fingerprint, mail.MailId)));
        var withMailbox = account.Selected!.Gameplay with
        {
            Initialized = true,
            Progression = account.Selected.Gameplay.Progression with { Hp = 500 },
            Mailbox = mailbox,
            Quests = account.Selected.Gameplay.Quests with
            {
                Cleared = account.Selected.Gameplay.Quests.Cleared.Add(LocalOculusLobbyRules.RequiredQuestId, 1)
            }
        };
        var stack = new LocalItemTemplate(101, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, new string('A', 64));
        var shared = new LocalItemTemplate(3033, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, uint.MaxValue, 0, 1, ushort.MaxValue, new string('B', 64));
        var weapon = new LocalItemTemplate(120, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 1, 1, new string('C', 64))
            { WeaponQualification = LocalWeaponQualification.None };
        var armor = new LocalItemTemplate(500, LocalItemKind.Equipment, 9, 64, 14, 1, 45, 1, 1, new string('D', 64))
            { WornSlotIsNative = true };
        var medal = new LocalItemTemplate(100380058, LocalItemKind.Equipment, 9, 64, 32, 1, 45, 1, 1, new string('E', 64))
            { WornSlotIsNative = true };
        var grantPlan = LocalAssetsRules.PlanChange(account, before, [],
            [new(stack, 5, new(0, 0)), new(shared, 7, new(0, 0)), new(weapon, 1, new(123, 45)),
             new(armor, 1, new(124, 45)), new(medal, 1, new(125, 45))],
            new(), new("scoped-move-seed", "in", "out"), preferQuickSlots: false);
        using (var seed = await store.PrepareGameplayChangeAsync(account, before, account.Selected! with { Gameplay = withMailbox }, grantPlan, token))
        {
            seed.Commit();
            account = seed.ProposedAccount;
            before = seed.ProposedAssets;
        }
        // Confirm mailbox migrated to row-backed storage before testing SHA2+mh.payload fast path.
        await using (var db = await database.Factory.OpenAsync(token))
        using (var checkMail = db.CreateCommand())
        {
            checkMail.CommandText = "SELECT COUNT(*) FROM local_character_mail_rows WHERE character_id=@id AND kind=0";
            checkMail.Parameters.AddWithValue("@id", account.Selected!.Id);
            Check.Equal(1L, Convert.ToInt64(await checkMail.ExecuteScalarAsync(token)));
        }

        static LocalAssetMove Move(LocalItemAsset row, byte destList, ushort destSlot, uint count = 0, ushort seq = 1)
            => new(seq, row.Location, row.Slot, row.Template.TemplateId, count, destList, destSlot, 0, 0, uint.MaxValue, 0, 0);

        async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, string[] Queries)> RunMove(
            LocalAssetMove request, LocalChannelTownScene? scene = null)
        {
            var queries = new ConcurrentQueue<string>();
            using var scope = new Activity("ScopedMoveTrace").SetIdFormat(ActivityIdFormat.W3C).Start();
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == "MySqlConnector",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    if (a.TraceId != scope.TraceId || a.OperationName != "Execute") return;
                    if ((a.GetTagItem("db.query.text") ?? a.GetTagItem("db.statement")) is string sql
                        && sql.Contains("FROM local_entry_accounts a", StringComparison.Ordinal))
                        queries.Enqueue(sql);
                }
            };
            ActivitySource.AddActivityListener(listener);
            var planned = LocalAssetsRules.PlanContainerMove(account, before, request).Next;
            using var write = scene is null
                ? await store.PrepareAssetsAsync(account, before, planned, token)
                : await store.PrepareInventoryChangeAsync(account, before, account.Selected!, planned, LocalInventoryAction.Move, scene, token);
            write.Commit();
            return (write.ProposedAccount, write.ProposedAssets, queries.ToArray());
        }

        static void AssertScopedDigestSql(string[] queries, string label)
        {
            Check.Equal(2, queries.Length);
            foreach (string sql in queries)
            {
                Check.True(sql.Contains("SHA2(c.gameplay_json,256)=@expectedGameplaySha", StringComparison.Ordinal),
                    $"{label}: expected SHA2 digest fast path.");
                Check.True(sql.Contains("mh.payload=@expectedMailVersion", StringComparison.Ordinal),
                    $"{label}: expected row-backed mailbox version check.");
                Check.True(!sql.Contains("UNION ALL", StringComparison.OrdinalIgnoreCase),
                    $"{label}: scoped read must not use UNION ALL.");
                Check.True(!sql.Contains("ORDER BY location,slot", StringComparison.OrdinalIgnoreCase),
                    $"{label}: scoped read must not trigger BLOB filesort.");
            }
        }

        // 1. 0 -> 0 (bag internal move)
        var stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        var step = await RunMove(Move(stackRow, 0, 70, stackRow.Count, 1));
        AssertScopedDigestSql(step.Queries, "0->0");
        account = step.Account; before = step.Assets;

        // 2. 0 -> 2 -> 2 -> 0 (personal cargo)
        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 2, 0, stackRow.Count, 2));
        AssertScopedDigestSql(step.Queries, "0->2");
        account = step.Account; before = step.Assets;

        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 2, 5, stackRow.Count, 3));
        AssertScopedDigestSql(step.Queries, "2->2");
        account = step.Account; before = step.Assets;

        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 0, 66, stackRow.Count, 4));
        AssertScopedDigestSql(step.Queries, "2->0");
        account = step.Account; before = step.Assets;

        // 3. 0 -> 12 -> 12 -> 0 (account cargo; bumps AssetRevision)
        long revBeforeShared = account.AssetRevision;
        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 12, 0, stackRow.Count, 5));
        AssertScopedDigestSql(step.Queries, "0->12");
        account = step.Account; before = step.Assets;
        Check.Equal(revBeforeShared + 1, account.AssetRevision);

        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 12, 3, stackRow.Count, 6));
        AssertScopedDigestSql(step.Queries, "12->12");
        account = step.Account; before = step.Assets;

        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 0, 67, stackRow.Count, 7));
        AssertScopedDigestSql(step.Queries, "12->0");
        account = step.Account; before = step.Assets;

        // 4. 0 -> 3 -> 0 (weapon & armor wear/unequip, verifies premium & worn rebuild)
        var weaponRow = LocalItemRules.FromWeapon(before.Weapons.Single());
        step = await RunMove(Move(weaponRow, 3, 12, 0, 8));
        AssertScopedDigestSql(step.Queries, "0->3 weapon");
        account = step.Account; before = step.Assets;
        Check.Equal(weaponRow.InstanceId, account.Selected!.Weapon!.InstanceId);

        var armorRow = before.Items.Single(x => x.Template.TemplateId == 500);
        step = await RunMove(Move(armorRow, 3, 14, 0, 9));
        AssertScopedDigestSql(step.Queries, "0->3 armor");
        account = step.Account; before = step.Assets;
        Check.Equal(2, account.Selected!.Worn.Length);

        armorRow = before.Items.Single(x => x.Template.TemplateId == 500);
        step = await RunMove(Move(armorRow, 0, 10, 0, 10));
        AssertScopedDigestSql(step.Queries, "3->0 armor");
        account = step.Account; before = step.Assets;
        Check.Equal(1, account.Selected!.Worn.Length);

        // 5. 38 -> 3 -> 38 (medal equip/unequip)
        var medalRow = before.Items.Single(x => x.Template.TemplateId == 100380058);
        step = await RunMove(Move(medalRow, 3, 32, 0, 11));
        AssertScopedDigestSql(step.Queries, "38->3 medal");
        account = step.Account; before = step.Assets;
        Check.True(account.Selected!.Worn.Any(x => x.Slot == 32));

        medalRow = before.Items.Single(x => x.Template.TemplateId == 100380058);
        step = await RunMove(Move(medalRow, 38, 1, 0, 12));
        AssertScopedDigestSql(step.Queries, "3->38 medal");
        account = step.Account; before = step.Assets;
        Check.True(account.Selected!.Worn.All(x => x.Slot != 32));

        // 6. Special channel townScene (Oculus lobby: TownReady, channel 63, town 81, area 0)
        var oculusScene = new LocalChannelTownScene(account.OwnerGuid, account.Epoch, account.Selected!.Id, new(81, 0, 100, 100, 0))
            { Kind = LocalChannelKind.Oculus, ChannelId = 63 };
        stackRow = before.Items.Single(x => x.Template.TemplateId == 101);
        step = await RunMove(Move(stackRow, 0, 68, stackRow.Count, 13), oculusScene);
        AssertScopedDigestSql(step.Queries, "townScene 0->0");
        account = step.Account; before = step.Assets;

        // 7. Cross-account worn item on location=3 must be rejected during scoped wear while digest still hits.
        var toWear = LocalAssetsRules.PlanContainerMove(account, before, Move(before.Items.Single(x => x.Template.TemplateId == 500), 3, 14, 0, 16)).Next;
        var foreign = await LocalGuildMembershipMySqlTests.Create(store, Guid.NewGuid(), "cloud:9", "跨号穿戴", token);
        var foreignArmor = new LocalItemTemplate(501, LocalItemKind.Equipment, 9, 64, 15, 1, 45, 1, 1, new string('F', 64))
            { WornSlotIsNative = true };
        var foreignGranted = LocalAssetsRules.PlanGrant(foreign.Account, foreign.Assets!, new LocalAssetGrant(foreignArmor, 1, new(126, 45)));
        LocalAccountSnapshot foreignAccount; LocalAssetsSnapshot foreignAssets;
        using (var fw = await store.PrepareGameplayChangeAsync(foreign.Account, foreign.Assets!, foreign.Account.Selected!, foreignGranted, token))
        {
            fw.Commit(); foreignAccount = fw.ProposedAccount; foreignAssets = fw.ProposedAssets;
        }
        var foreignRow = foreignAssets.Items.Single();
        using (var fw = await store.PrepareAssetsAsync(foreignAccount, foreignAssets,
            LocalAssetsRules.PlanContainerMove(foreignAccount, foreignAssets, Move(foreignRow, 3, 15, 0, 1)).Next, token))
        {
            fw.Commit(); foreignAccount = fw.ProposedAccount; foreignAssets = fw.ProposedAssets;
        }
        await MySqlCounterTests.ExecuteAsync(database.Factory,
            $"UPDATE local_item_assets SET character_id={account.Selected!.Id} WHERE instance_id='{foreignRow.InstanceId:N}'", token);
        try
        {
            await Check.ThrowsAsync<InvalidDataException>(async () =>
            {
                using var rejected = await store.PrepareAssetsAsync(account, before, toWear, token);
            });
        }
        finally
        {
            await MySqlCounterTests.ExecuteAsync(database.Factory,
                $"UPDATE local_item_assets SET character_id={foreignAccount.Selected!.Id} WHERE instance_id='{foreignRow.InstanceId:N}'", token);
        }

        // 8. Negative security fences: tampering any scoped or profile-backed fact must reject.
        var toPersonal = LocalAssetsRules.PlanContainerMove(account, before, Move(before.Items.Single(x => x.Template.TemplateId == 101), 2, 0, 5, 14)).Next;
        var toAccountCargo = LocalAssetsRules.PlanContainerMove(account, before, Move(before.Items.Single(x => x.Template.TemplateId == 101), 12, 0, 5, 15)).Next;
        var toBag = LocalAssetsRules.PlanContainerMove(account, before, Move(before.Items.Single(x => x.Template.TemplateId == 101), 0, 69, 5, 17)).Next;

        async Task AssertTamperRejected(string tamperSql, string restoreSql, Func<ValueTask<IPreparedLocalAssetsWrite>> prepare)
        {
            await MySqlCounterTests.ExecuteAsync(database.Factory, tamperSql, token);
            try
            {
                await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
                {
                    using var rejected = await prepare();
                });
            }
            finally
            {
                await MySqlCounterTests.ExecuteAsync(database.Factory, restoreSql, token);
            }
        }

        await AssertTamperRejected(
            "UPDATE local_entry_characters SET personal_capacity_100=144 WHERE account='local'",
            "UPDATE local_entry_characters SET personal_capacity_100=152 WHERE account='local'",
            () => store.PrepareAssetsAsync(account, before, toPersonal, token));
        await AssertTamperRejected(
            "UPDATE local_entry_accounts SET cargo_capacity=32 WHERE account='local'",
            "UPDATE local_entry_accounts SET cargo_capacity=40 WHERE account='local'",
            () => store.PrepareAssetsAsync(account, before, toAccountCargo, token));
        await AssertTamperRejected(
            "UPDATE local_account_premium SET expires_at=4102444801 WHERE account='local' AND premium_type=22",
            "UPDATE local_account_premium SET expires_at=4102444800 WHERE account='local' AND premium_type=22",
            () => store.PrepareAssetsAsync(account, before, toWear, token));
        await AssertTamperRejected(
            "UPDATE local_entry_characters SET town=town+1 WHERE account='local'",
            "UPDATE local_entry_characters SET town=town-1 WHERE account='local'",
            () => store.PrepareInventoryChangeAsync(account, before, account.Selected!, toBag, LocalInventoryAction.Move, oculusScene, token));
        byte[] originalMailHeader;
        await using (var db = await database.Factory.OpenAsync(token))
        using (var readHdr = db.CreateCommand())
        {
            readHdr.CommandText = "SELECT payload FROM local_character_mail_rows WHERE character_id=@id AND kind=0";
            readHdr.Parameters.AddWithValue("@id", account.Selected!.Id);
            originalMailHeader = (byte[])(await readHdr.ExecuteScalarAsync(token))!;
        }
        await AssertTamperRejected(
            "UPDATE local_character_mail_rows SET payload=JSON_SET(CONVERT(payload USING utf8mb4),'$.Gold',99) WHERE kind=1",
            "UPDATE local_character_mail_rows SET payload=JSON_SET(CONVERT(payload USING utf8mb4),'$.Gold',0) WHERE kind=1",
            async () =>
            {
                // Bump header token to a different valid 32-hex GUID so the scoped mh.payload check triggers digest fallback -> full mail verification.
                await MySqlCounterTests.ExecuteAsync(database.Factory,
                    "UPDATE local_character_mail_rows SET payload=_binary'" + new string('a', 32) + "' WHERE kind=0", token);
                try { return await store.PrepareAssetsAsync(account, before, toPersonal, token); }
                finally
                {
                    await using var db = await database.Factory.OpenAsync(token);
                    using var restoreHdr = db.CreateCommand();
                    restoreHdr.CommandText = "UPDATE local_character_mail_rows SET payload=@p WHERE character_id=@id AND kind=0";
                    restoreHdr.Parameters.AddWithValue("@p", originalMailHeader);
                    restoreHdr.Parameters.AddWithValue("@id", account.Selected!.Id);
                    await restoreHdr.ExecuteNonQueryAsync(token);
                }
            });
        await AssertTamperRejected(
            "UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Hp',499) WHERE account='local'",
            "UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Hp',500) WHERE account='local'",
            () => store.PrepareAssetsAsync(account, before, toPersonal, token));
        await AssertTamperRejected(
            "UPDATE local_entry_characters SET stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',999) WHERE account='local'",
            "UPDATE local_entry_characters SET stats_json=JSON_SET(CONVERT(stats_json USING utf8mb4),'$.Values.inventory_limit',100000) WHERE account='local'",
            () => store.PrepareAssetsAsync(account, before, toPersonal, token));

        // 9. Rollback (Dispose without Commit) + cold read verify full integrity.
        using (var abandoned = await store.PrepareAssetsAsync(account, before, toPersonal, token))
        {
            Check.Equal((byte)2, abandoned.ProposedAssets.Items.Single(x => x.Template.TemplateId == 101).Location);
        }
        var cold = new MySqlStateStore(lease);
        var coldAccount = await cold.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        var coldAssets = await cold.ReadAssetsAsync(coldAccount, token);
        Check.True(LocalAssetsRules.SameAccountFacts(account, coldAccount));
        Check.True(LocalItemRules.SameAssets(before, coldAssets));
    }
}

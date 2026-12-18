using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlAssetConcurrencyTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL player mail native1205 and1213 roll back both roles before the same frozen intent retries", NativeMailFailures);
        yield return ("MySQL player mail concurrent sender and recipient revision changes reject without replacing the owner", BothRoleRevisions);
        yield return ("MySQL public pet grants serialize frozen contenders and retry with exact global serials and receipts", PetAllocation);
        yield return ("MySQL public account cargo contenders preserve exact winning UID then replan into the next free slot", CargoAllocation);
        yield return ("MySQL native UID uniqueness blocks a competing insert while the normal store commits a complete legal winner", NativeUidCollision);
        yield return ("MySQL public NPC account and character limits serialize payments and retry only the remaining legal quantity", NpcQuotaAllocation);
    }

    private static LocalPlayerMailPlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot assets, PlayerMailTests.Policy policy)
        => LocalPlayerMailRules.Plan(account, assets,
            new(17, "MailReceiver", 500, [new(0, 121, 110, 4), new(0, 9, 120, 1)], "Concurrent mail"),
            policy, 1770000000, Guid.NewGuid());

    private static async Task NativeMailFailures()
    {
        foreach (int nativeCode in new[] { 1205, 1213 })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            await using var database = await MySqlTestDatabase.CreateAsync(token);
            await using var lease = await MySqlLocalEntryTests.Activate(database);
            var f = await PlayerMailTests.New(lease);
            var plan = Plan(f.Account, f.Assets, f.Policy);
            string original = await Facts(database, token);
            await using var actor = await database.Factory.OpenAsync(token, dedicated: true);
            await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
            Check.True(actor.ServerThread != observer.ServerThread);
            await using (var held = await actor.BeginTransactionAsync(token))
            {
                if (nativeCode == 1213)
                {
                    Check.Equal(1L, Convert.ToInt64(await Scalar(observer, "SELECT @@global.innodb_deadlock_detect", token)));
                    // InnoDB chooses the smaller transaction by changed-row count. These private
                    // fixture rows make the ordinary, still-unmodified mail transaction the victim.
                    // Everything inserted here is rolled back; no extra schema or global setting.
                    for (int i = 1; i <= 16; i++)
                        await Execute(actor, $"INSERT INTO foundation_key_buckets(key_hash) VALUES (UNHEX('{i:X64}'))", token, held);
                }
                Check.Equal(2L, Convert.ToInt64(await Scalar(actor,
                    "SELECT id FROM local_entry_characters WHERE id=2 FOR UPDATE", token, held)));
                var pending = f.Store.PreparePlayerMailAsync(f.Account, f.Assets, plan, token).AsTask();
                try
                {
                    ulong waiter = await WaitingConnection(observer, (ulong)actor.ServerThread, pending,
                        "FROM local_entry_characters WHERE id=2 FOR UPDATE", token);
                    Console.WriteLine($"M04 mail native{nativeCode}: holder={actor.ServerThread}, waiter={waiter}, observer={observer.ServerThread}");
                    if (nativeCode == 1213)
                    {
                        // Mail holds the account and waits for receiver2. The second physical
                        // transaction holds receiver2 and now requests that same account: a real cycle.
                        Check.Equal("local", System.Text.Encoding.ASCII.GetString((byte[])(await Scalar(actor,
                            "SELECT account FROM local_entry_accounts WHERE account='local' FOR UPDATE", token, held))!));
                    }
                    var error = await Failed<LocalEntryPersistenceException>(pending);
                    Check.True(error.InnerException is MySqlException, "The native MySQL error must remain in the original exception chain");
                    Check.Equal(nativeCode, ((MySqlException)error.InnerException!).Number);
                }
                finally
                {
                    await held.RollbackAsync(CancellationToken.None);
                    await Drain(pending);
                }
            }
            Check.Equal(original, await Facts(database, token));
            await Unchanged(lease, f.Policy, f.Account, f.Assets);
            await AssertReleased(observer, token);
            // Only a proved prepare rollback authorizes retry of the exact same frozen operation.
            await RetryAndReadCold(database, lease, f.Store, f.Policy, f.Account, f.Assets, plan, token);
        }
    }

    private static async Task BothRoleRevisions()
    {
        foreach (ushort changedRole in new ushort[] { 1, 2 })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var token = deadline.Token;
            await using var database = await MySqlTestDatabase.CreateAsync(token);
            await using var lease = await MySqlLocalEntryTests.Activate(database);
            var f = await PlayerMailTests.New(lease);
            var plan = Plan(f.Account, f.Assets, f.Policy);
            string original = await Facts(database, token, ignoreCharacterRevision: true);
            await using var actor = await database.Factory.OpenAsync(token, dedicated: true);
            await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
            await using (var held = await actor.BeginTransactionAsync(token))
            {
                _ = await Scalar(actor, "SELECT account FROM local_entry_accounts WHERE account='local' FOR UPDATE", token, held);
                await Execute(actor, $"UPDATE local_entry_characters SET revision=revision+1 WHERE id={changedRole}", token, held);
                var pending = f.Store.PreparePlayerMailAsync(f.Account, f.Assets, plan, token).AsTask();
                try
                {
                    ulong waiter = await WaitingConnection(observer, (ulong)actor.ServerThread, pending,
                        "FROM local_entry_accounts WHERE account='local' FOR UPDATE", token);
                    Console.WriteLine($"M04 mail revision role{changedRole}: holder={actor.ServerThread}, waiter={waiter}, observer={observer.ServerThread}");
                    await held.CommitAsync(token);
                    _ = await Failed<LocalEntryLeaseException>(pending);
                }
                finally { await Drain(pending); }
            }
            // The concurrent writer's sole committed revision survives; no mail, wallet, raw JSON,
            // registry, receipt or other role fact is changed by the rejected frozen transaction.
            Check.Equal(original, await Facts(database, token, ignoreCharacterRevision: true));
            var revised = f.Account with
            {
                Characters = f.Account.Characters.Select(c => c.Id == changedRole ? c with { Revision = c.Revision + 1 } : c).ToImmutableArray(),
                Selected = changedRole == f.Account.Selected!.Id ? f.Account.Selected with { Revision = f.Account.Selected.Revision + 1 } : f.Account.Selected
            };
            var revisedAssets = f.Assets with { Revision = revised.Selected!.Revision };
            await Unchanged(lease, f.Policy, revised, revisedAssets);
            await AssertReleased(observer, token);
        }
    }

    private static async Task Unchanged(MySqlWriteLease lease, PlayerMailTests.Policy policy,
        LocalAccountSnapshot expected, LocalAssetsSnapshot assets)
    {
        var cold = new MySqlStateStore(lease);
        cold.BindAssetCarryPolicy(policy);
        var account = await cold.ReadLocalEntryAsync(expected.OwnerGuid, expected.Epoch, default);
        Check.Equal(expected.OwnerGuid, account.OwnerGuid);
        Check.Equal(expected.Epoch, account.Epoch);
        Check.Equal(expected.AssetRevision, account.AssetRevision);
        Check.True(LocalAssetsRules.SameAccountFacts(expected with { LastSceneTransition = account.LastSceneTransition }, account));
        Check.True(LocalItemRules.SameAssets(assets, await cold.ReadAssetsAsync(account, default)));
        Check.Equal(0, account.Characters[1].Gameplay.Mailbox.Mails.Length);
        Check.Equal(0, account.Characters[1].Gameplay.Mailbox.DeliveryReceipts.Count);
        Check.Equal(0L, account.Selected!.Gameplay.MailSendQuota.SentGold);
    }

    private static async Task RetryAndReadCold(MySqlTestDatabase database, MySqlWriteLease lease, MySqlStateStore store,
        PlayerMailTests.Policy policy, LocalAccountSnapshot beforeAccount, LocalAssetsSnapshot beforeAssets,
        LocalPlayerMailPlan plan, CancellationToken token)
    {
        LocalAccountSnapshot committed;
        LocalAssetsSnapshot assets;
        using (var prepared = await store.PreparePlayerMailAsync(beforeAccount, beforeAssets, plan, token))
        {
            committed = prepared.ProposedAccount;
            assets = prepared.ProposedAssets;
            prepared.Commit();
        }
        var cold = new MySqlStateStore(lease);
        cold.BindAssetCarryPolicy(policy);
        var account = await cold.ReadLocalEntryAsync(committed.OwnerGuid, committed.Epoch, token);
        var loaded = await cold.ReadAssetsAsync(account, token);
        Check.True(LocalAssetsRules.SameAccountFacts(committed with { LastSceneTransition = account.LastSceneTransition }, account));
        Check.True(LocalItemRules.SameAssets(assets, loaded));
        Check.Equal(beforeAccount.OwnerGuid, account.OwnerGuid);
        Check.Equal(beforeAccount.Epoch, account.Epoch);
        Check.Equal(beforeAccount.AssetRevision, account.AssetRevision);
        Check.Equal(beforeAccount.Selected!.Revision + 1, account.Selected!.Revision);
        Check.Equal(beforeAccount.Characters[1].Revision + 1, account.Characters[1].Revision);
        Check.Equal(beforeAssets.Gold - plan.Request.Gold - plan.Fee, loaded.Gold);
        Check.Equal(beforeAssets.Cera, loaded.Cera);
        Check.Equal(beforeAssets.Coin, loaded.Coin);
        Check.Equal(beforeAssets.AccountCargoGold, loaded.AccountCargoGold);
        var source = beforeAssets.Items.Single();
        var remaining = loaded.Items.Single();
        Check.Equal(source.InstanceId, remaining.InstanceId);
        Check.Equal(6u, remaining.Count);
        Check.Bytes(source.Raw119.ToArray(), remaining.Raw119.ToArray());
        Check.True(loaded.Weapons.IsEmpty);
        var mail = account.Characters[1].Gameplay.Mailbox.Mails.Single();
        Check.Equal(plan.MailId, mail.MailId);
        Check.Equal("player:" + plan.Operation.ToString("N"), mail.DeliveryKey);
        Check.Equal(plan.Request.Gold, mail.Gold);
        Check.Equal(2, mail.Attachments.Length);
        Check.Equal(4u, mail.Attachments[0].Asset.Count);
        Check.True(mail.Attachments[0].Asset.InstanceId != Guid.Empty && mail.Attachments[0].Asset.InstanceId != source.InstanceId);
        Check.Equal(beforeAssets.Weapons.Single().Weapon.InstanceId, mail.Attachments[1].Asset.InstanceId);
        Check.Equal(1u, mail.Attachments[1].Asset.Count);
        Check.Equal(500L, account.Selected.Gameplay.MailSendQuota.SentGold);
        Check.Equal(plan.Recipient.Gameplay.Mailbox.DeliveryReceipts.Count, account.Characters[1].Gameplay.Mailbox.DeliveryReceipts.Count);
        Check.Equal(beforeAssets.Receipts.Count, loaded.Receipts.Count);
        var frozenMail = plan.Recipient.Gameplay.Mailbox.Mails.Single();
        Check.Equal(frozenMail.Fingerprint, mail.Fingerprint);
        foreach (var attachment in mail.Attachments)
        {
            var frozen = frozenMail.Attachments.Single(a => a.ClaimId == attachment.ClaimId);
            Check.True(LocalItemRules.Same(frozen.Asset with { InstanceId = attachment.Asset.InstanceId }, attachment.Asset));
        }
        await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
        Check.Equal(3L, Convert.ToInt64(await Scalar(observer, "SELECT COUNT(*) FROM local_asset_uid_registry", token)));
        Check.Equal(0L, Convert.ToInt64(await Scalar(observer, "SELECT COUNT(*) FROM local_item_assets WHERE location=255", token)));
        Check.Equal(0L, Convert.ToInt64(await Scalar(observer, "SELECT COUNT(*) FROM local_weapon_assets WHERE location=255", token)));
        var uids = LocalItemRules.All(loaded).Select(a => a.InstanceId).Concat(mail.Attachments.Select(a => a.Asset.InstanceId)).ToArray();
        Check.Equal(3, uids.Distinct().Count());
        foreach (Guid uid in uids)
            Check.Equal(1L, Convert.ToInt64(await Scalar(observer,
                $"SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=UNHEX('{uid:N}')", token)));
        string once = await Facts(database, token);
        _ = await Failed<LocalEntryLeaseException>(store.PreparePlayerMailAsync(beforeAccount, beforeAssets, plan, token).AsTask());
        Check.Equal(once, await Facts(database, token));
        await AssertReleased(observer, token);
    }

    private static async Task<string> Facts(MySqlTestDatabase database, CancellationToken token, bool ignoreCharacterRevision = false)
    {
        await using var db = await database.Factory.OpenAsync(token, dedicated: true);
        var tables = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in MySqlSchemaDefinition.ForModule("foundation").Concat(MySqlSchemaDefinition.ForModule("local-entry")))
        {
            using var command = db.CreateCommand();
            command.CommandText = $"SELECT * FROM `{definition.Name}`";
            await using var reader = await command.ExecuteReaderAsync(token);
            var rows = new List<string>();
            while (await reader.ReadAsync(token))
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                if (ignoreCharacterRevision && definition.Name == "local_entry_characters")
                    values[reader.GetOrdinal("revision")] = 0L;
                // byte[] retains every original JSON/detail byte; sorting whole encoded rows avoids
                // relying on MySQL's limited sort prefix for long blobs or a synthetic object equality.
                rows.Add(JsonSerializer.Serialize(values));
            }
            rows.Sort(StringComparer.Ordinal);
            tables.Add(definition.Name, JsonSerializer.Serialize(rows));
        }
        return JsonSerializer.Serialize(tables);
    }

    private static async Task<ulong> WaitingConnection(MySqlConnection observer, ulong holder, Task pending,
        string statement, CancellationToken token)
    {
        while (true)
        {
            Check.True(!pending.IsCompleted, "The competing operation finished before its held-row wait was observed");
            using var command = observer.CreateCommand();
            command.CommandText = "SHOW FULL PROCESSLIST";
            await using (var rows = await command.ExecuteReaderAsync(token))
                while (await rows.ReadAsync(token))
                    if (rows.GetUInt64(0) != holder && rows.GetUInt64(0) != (ulong)observer.ServerThread
                        && !rows.IsDBNull(3) && rows.GetString(3) == observer.Database
                        && !rows.IsDBNull(7) && rows.GetString(7).Contains(statement, StringComparison.Ordinal))
                    {
                        Check.True(!pending.IsCompleted);
                        return rows.GetUInt64(0);
                    }
            await Task.Delay(10, token);
        }
    }

    private static async Task AssertReleased(MySqlConnection observer, CancellationToken token)
    {
        await using var transaction = await observer.BeginTransactionAsync(token);
        Check.Equal("local", System.Text.Encoding.ASCII.GetString((byte[])(await Scalar(observer,
            "SELECT account FROM local_entry_accounts WHERE account='local' FOR UPDATE NOWAIT", token, transaction))!));
        foreach (int id in new[] { 1, 2 })
            Check.Equal((long)id, Convert.ToInt64(await Scalar(observer,
                $"SELECT id FROM local_entry_characters WHERE account='local' AND id={id} FOR UPDATE NOWAIT", token, transaction)));
        await transaction.RollbackAsync(token);
    }

    private static async Task<T> Failed<T>(Task<IPreparedLocalAssetsWrite> pending) where T : Exception
    {
        try { using var unexpected = await pending; }
        catch (T error) { Check.True(true); return error; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static async Task Drain(Task<IPreparedLocalAssetsWrite> pending)
    {
        try { using var unexpected = await pending; }
        catch (Exception) when (pending.IsFaulted || pending.IsCanceled) { }
    }

    private static async Task<object?> Scalar(MySqlConnection db, string sql, CancellationToken token, MySqlTransaction? transaction = null)
    {
        using var command = new MySqlCommand(sql, db, transaction);
        return await command.ExecuteScalarAsync(token);
    }

    private static async Task Execute(MySqlConnection db, string sql, CancellationToken token, MySqlTransaction? transaction = null)
    {
        using var command = new MySqlCommand(sql, db, transaction);
        await command.ExecuteNonQueryAsync(token);
    }
}

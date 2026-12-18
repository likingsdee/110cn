using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private static async Task WornOwnership()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        var selected = await CostCharacter(store, token);
        var before = await store.ReadAssetsAsync(selected, token);
        var other = await LocalGuildMembershipMySqlTests.Create(store, Guid.NewGuid(), "cloud:2", "穿戴归属", token);
        var owner = other.Account;
        var inventory = other.Assets!;
        var grant = LocalAssetsRules.PlanGrant(owner, inventory,
            new(EquipmentRepairTests.Template(20), 1, new(99, 45)),
            new(EquipmentRepairTests.Template(30), 1, new(123, 50)));
        using (var write = await store.PrepareGameplayChangeAsync(owner, inventory, owner.Selected!, grant, token))
        {
            write.Commit();
            owner = write.ProposedAccount;
            inventory = write.ProposedAssets;
        }
        var worn = LocalItemRules.WithItems(inventory, LocalItemRules.All(inventory)
            .Select(row => row with { Location = 3, Slot = row.Template.WornSlot }));
        using (var write = await store.PrepareAssetsAsync(owner, inventory, worn, token))
        {
            write.Commit();
            owner = write.ProposedAccount;
            inventory = write.ProposedAssets;
        }
        var wearer = owner.Selected!;
        var target = selected.Selected!;
        Check.Equal(2, wearer.Worn.Length);
        Check.Equal(0, target.Worn.Length);

        var receipt = new LocalRewardReceipt("worn-ownership", "input", "result");
        var reward = LocalAssetsRules.PlanChange(selected, before, [], [], new(Gold: 17), receipt);
        await using var db = await database.Factory.OpenAsync(token);
        using var change = db.CreateCommand();
        change.Parameters.AddWithValue("@account", owner.Account);
        var from = change.Parameters.AddWithValue("@from", wearer.Id);
        var to = change.Parameters.AddWithValue("@to", target.Id);
        var weapon = inventory.Weapons.Single().Weapon.InstanceId;
        var equipment = inventory.Items.Single().InstanceId;
        foreach (var (table, instanceId) in new[] { ("local_weapon_assets", weapon), ("local_item_assets", equipment) })
        {
            // Both foreign keys remain valid individually. The selected character's
            // published inventory is empty, so filtering out this row would hide the damage.
            change.CommandText = $"""
                UPDATE {table} SET character_id=@to
                WHERE account=@account AND character_id=@from AND location=3
                """;
            from.Value = wearer.Id;
            to.Value = target.Id;
            Check.Equal(1, await change.ExecuteNonQueryAsync(token));
            await AssertMismatch(instanceId, () => store.ReadAssetsAsync(selected, before, token));
            await AssertMismatch(instanceId, () =>
                new MySqlStateStore(lease).ReadLocalEntryAsync(selected.OwnerGuid, selected.Epoch, token));
            await AssertMismatch(instanceId, async () =>
            {
                using var rejected = await store.PrepareGameplayChangeAsync(selected, before, target, reward, token);
            });

            from.Value = target.Id;
            to.Value = wearer.Id;
            Check.Equal(1, await change.ExecuteNonQueryAsync(token));
            await AssertBothAccountsRestored();
        }

        // The pre-write snapshot is healthy. Only the character UPDATE introduces
        // a foreign worn row, after the reward receipt has already been appended.
        await MySqlCounterTests.ExecuteAsync(database.Factory, $"""
            CREATE TRIGGER misassign_worn AFTER UPDATE ON local_entry_characters FOR EACH ROW
            UPDATE local_item_assets SET character_id=NEW.id
            WHERE NEW.id={target.Id} AND character_id={wearer.Id} AND location=3
            """, token);
        await AssertMismatch(equipment, async () =>
        {
            using var rejected = await store.PrepareGameplayChangeAsync(selected, before, target, reward, token);
        });
        await AssertBothAccountsRestored();
        await MySqlCounterTests.ExecuteAsync(database.Factory, "DROP TRIGGER misassign_worn", token);

        using (var retry = await store.PrepareGameplayChangeAsync(selected, before, target, reward, token))
            retry.Commit();
        var cold = new MySqlStateStore(lease);
        var saved = await cold.ReadLocalEntryAsync(selected.OwnerGuid, selected.Epoch, token);
        var savedAssets = await cold.ReadAssetsAsync(saved, token);
        Check.Equal(before.Gold + 17, savedAssets.Gold);
        Check.Equal(before.Revision + 1, saved.Selected!.Revision);
        Check.True(savedAssets.Receipts.ContainsKey(receipt.Key));

        static async Task AssertMismatch(Guid instanceId, Func<Task> readOrPrepare)
        {
            try { await readOrPrepare(); }
            catch (InvalidDataException error)
            {
                Check.True(error.Message.Contains(instanceId.ToString("N"), StringComparison.OrdinalIgnoreCase),
                    "The ownership error must identify the mismatched asset.");
                return;
            }
            throw new InvalidOperationException("Expected an error for the mismatched worn asset.");
        }

        async Task AssertBothAccountsRestored()
        {
            var restoredStore = new MySqlStateStore(lease);
            var restored = await restoredStore.ReadLocalEntryAsync(selected.OwnerGuid, selected.Epoch, token);
            Check.True(LocalAssetsRules.SameAccountFacts(selected, restored));
            Check.True(LocalItemRules.SameAssets(before, await restoredStore.ReadAssetsAsync(restored, token)));
            var restoredOwner = await restoredStore.ReadLocalEntryAsync(owner.OwnerGuid, owner.Epoch, token);
            Check.True(LocalAssetsRules.SameAccountFacts(owner, restoredOwner));
            Check.True(LocalItemRules.SameAssets(inventory, await restoredStore.ReadAssetsAsync(restoredOwner, token)));
        }
    }
}

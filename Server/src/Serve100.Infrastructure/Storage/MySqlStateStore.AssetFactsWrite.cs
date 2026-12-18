using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static async Task SavePremium(MySqlConnection db, MySqlTransaction transaction,
        LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token, string accountName)
    {
        if (before.Premium == next.Premium)
            return;

        if (before.Premium.CharacterSlotExpansion != next.Premium.CharacterSlotExpansion)
        {
            _ = LocalCharacterSlots.Capacity(next.Premium);
            using var slots = db.CreateCommand();
            slots.Transaction = transaction;
            slots.Parameters.AddWithValue("@account", accountName);
            slots.CommandText = """
                UPDATE local_entry_accounts SET character_slot_expansion=@next
                WHERE account=@account AND character_slot_expansion=@before
                """;
            slots.Parameters.AddWithValue("@next", next.Premium.CharacterSlotExpansion);
            slots.Parameters.AddWithValue("@before", before.Premium.CharacterSlotExpansion);
            await RequireLocalWriteAsync(slots, token);
        }

        for (byte slot = 0; slot < 8; slot++)
        {
            long previous = before.Premium.Services.Get(slot), expiry = next.Premium.Services.Get(slot);
            if (previous != expiry)
                await SavePremiumDeadline(db, transaction, "local_account_character_services", "slot", slot, previous, expiry, token, accountName);
        }

        if (before.Premium.BattlePass != next.Premium.BattlePass)
        {
            LocalBattlePassRules.Validate(next.Premium.BattlePass);
            using var pass = db.CreateCommand();
            pass.Transaction = transaction;
            pass.Parameters.AddWithValue("@account", accountName);
            pass.CommandText = """
                INSERT INTO local_account_battle_pass(account,state_json) VALUES(@account,@state)
                ON DUPLICATE KEY UPDATE state_json=@state
                """;
            pass.Parameters.AddWithValue("@state", JsonSerializer.SerializeToUtf8Bytes(next.Premium.BattlePass));
            // The account row is already locked. This upsert has only the account PK
            // and MySQL reports two affected rows for a changed duplicate.
            if (await pass.ExecuteNonQueryAsync(token) is not (1 or 2))
                throw new LocalEntryLeaseException();
        }

        foreach (byte type in new[] { LocalPremiumRules.Conqueror, LocalPremiumRules.SkillMaster, LocalPremiumRules.BlackDiamond, LocalPremiumRules.Growth, LocalPremiumRules.Crystal })
        {
            long previous = LocalPremiumRules.Deadline(before.Premium, type), expiry = LocalPremiumRules.Deadline(next.Premium, type);
            if (previous != expiry)
                await SavePremiumDeadline(db, transaction, "local_account_premium", "premium_type", type, previous, expiry, token, accountName);
        }
    }

    private static async Task SavePremiumDeadline(MySqlConnection db, MySqlTransaction transaction,
        string table, string keyColumn, byte key, long previous, long expiry, CancellationToken token, string accountName)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", accountName);
        // Zero represents an absent deadline. Use separate INSERT/DELETE/UPDATE to preserve
        // the expected-deadline CAS and respect CHECK (expires_at >= 1).
        command.CommandText = previous == 0
            ? $"INSERT INTO {table}(account,{keyColumn},expires_at) VALUES(@account,@key,@expiry)"
            : expiry == 0
                ? $"DELETE FROM {table} WHERE account=@account AND {keyColumn}=@key AND expires_at=@before"
                : $"UPDATE {table} SET expires_at=@expiry WHERE account=@account AND {keyColumn}=@key AND expires_at=@before";
        command.Parameters.AddWithValue("@key", key);
        if (expiry != 0)
            command.Parameters.AddWithValue("@expiry", expiry);
        if (previous != 0)
            command.Parameters.AddWithValue("@before", previous);
        await RequireLocalWriteAsync(command, token);
    }

    private static async Task AppendFateExchange(MySqlConnection db, MySqlTransaction transaction,
        LocalAssetsSnapshot before, LocalAssetsSnapshot planned, LocalAssetsSnapshot actual, CancellationToken token, string accountName)
    {
        if (LocalFateExchangeRules.Same(before.Exchange, actual.Exchange))
            return;
        if (planned.PendingExchange is not { } input || actual.Exchange.Total != checked(before.Exchange.Total + 1)
            || actual.AccountRevision != checked(before.AccountRevision + 1))
            throw new InvalidDataException("Account exchange must append one purchase with one shared revision");

        var purchase = actual.Exchange.Latest.Single(row => row.Product == input.Request.Template);
        if (purchase.AccountRevision != actual.AccountRevision || purchase.Buyer != actual.CharacterId
            || purchase.Receipt.Revision != actual.Revision || !LocalFateExchangeRules.MatchesMaterialization(before, planned, actual))
            throw new InvalidDataException("Account exchange receipt differs from its frozen purchase and actual grant");

        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", accountName);
        command.CommandText = """
            INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
            VALUES(@account,4171,@product,@period,@periodKey,1,@buyer,@accountRevision,@characterRevision,@receiptKey,@input,@result,@grants)
            """;
        command.Parameters.AddWithValue("@product", purchase.Product);
        command.Parameters.AddWithValue("@period", purchase.Period);
        command.Parameters.AddWithValue("@periodKey", StrictUtf8.GetBytes(purchase.PeriodKey));
        command.Parameters.AddWithValue("@buyer", purchase.Buyer);
        command.Parameters.AddWithValue("@accountRevision", purchase.AccountRevision);
        command.Parameters.AddWithValue("@characterRevision", purchase.Receipt.Revision);
        command.Parameters.AddWithValue("@receiptKey", StrictUtf8.GetBytes(purchase.Receipt.Key));
        command.Parameters.AddWithValue("@input", StrictUtf8.GetBytes(purchase.Receipt.Input));
        command.Parameters.AddWithValue("@result", StrictUtf8.GetBytes(purchase.Receipt.Result));
        command.Parameters.AddWithValue("@grants", JsonSerializer.SerializeToUtf8Bytes(purchase.Receipt.Grants));
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("Account exchange did not append exactly one purchase");
    }

    private void RevalidatePlayerMail(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalPlayerMailPlan plan)
    {
        LocalPlayerMailValidation.ValidatePlan(account, before, plan);
        if (Volatile.Read(ref _assetCarryPolicy) is not ILocalPlayerMailPolicy policy)
            throw new InvalidDataException("Player mail requires the existing preheated asset carry and attachment policy");
        var verified = LocalPlayerMailRules.Plan(account, before, plan.Request, policy, plan.PlannedAt, plan.Operation);
        if (!LocalItemRules.SameAssets(verified.Assets, plan.Assets)
            || !LocalItemRules.SameProfile(verified.Sender.Gameplay, plan.Sender.Gameplay)
            || !LocalItemRules.SameProfile(verified.Recipient.Gameplay, plan.Recipient.Gameplay)
            || verified.MailId != plan.MailId || verified.Fee != plan.Fee)
            throw new InvalidDataException("Player mail qualification changed before the shared commit");
    }

    private async Task SavePlayerMailRecipient(MySqlConnection db, MySqlTransaction transaction,
        LocalAccountSnapshot expected, long previousRevision, LocalCharacter recipient, CancellationToken token)
    {
        using var update = db.CreateCommand();
        update.Transaction = transaction;
        var previous=expected.Characters.Single(c=>c.Id==recipient.Id);
        var profile=await PrepareProfileDocuments(db,transaction,recipient.Id,previous.Gameplay,recipient.Gameplay,token);
        update.CommandText = $"""
            UPDATE local_entry_characters SET revision=@nextRevision{(profile is null?"":",gameplay_json=@gameplay")}
            WHERE account=@account AND id=@recipient AND revision=@revision
            AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch
                AND phase=@phase AND selected_id=@sender AND asset_revision=@assetRevision AND cera=@oldCera)
            """;
        update.Parameters.AddWithValue("@nextRevision", recipient.Revision);
        if(profile is not null)update.Parameters.AddWithValue("@gameplay",profile);
        update.Parameters.AddWithValue("@recipient", recipient.Id);
        update.Parameters.AddWithValue("@revision", previousRevision);
        update.Parameters.AddWithValue("@sender", expected.Selected!.Id);
        update.Parameters.AddWithValue("@assetRevision", expected.AssetRevision);
        update.Parameters.AddWithValue("@oldCera", expected.Cera);
        AddLocalExpected(update, expected);
        await RequireLocalWriteAsync(update, token);
    }
}

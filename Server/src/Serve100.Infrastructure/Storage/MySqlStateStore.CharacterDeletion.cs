using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public ValueTask<IPreparedLocalEntryWrite> PrepareDeleteCharacterAsync(LocalAccountSnapshot expected,
        LocalCharacter target, CancellationToken token)
    {
        return PrepareLocalWriteAsync(async write =>
        {
            using var characterLock = LocalCommand(write, """
                SELECT revision FROM local_entry_characters WHERE account=@account AND id=@id FOR UPDATE
                """);
            characterLock.Parameters.AddWithValue("@account", expected.Account);
            characterLock.Parameters.AddWithValue("@id", target.Id);
            if (!Equals(await characterLock.ExecuteScalarAsync(token), target.Revision))
                throw new LocalEntryLeaseException();

            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account);
            Fence(current, expected);
            if (current.Phase != LocalEntryPhase.CharacterList || current.Selected is not null)
                throw new LocalEntryLeaseException();
            var persisted = current.Characters.SingleOrDefault(character => character.Id == target.Id);
            if (persisted is null || persisted.Revision != target.Revision || persisted.Name != target.Name)
                throw new LocalEntryLeaseException();

            // Preserve cross-module obligations. Guild membership can be ended
            // through the guild owner. Raid rows include account quota history.
            if (persisted.Gameplay.Guild is not null ||
                current.Adventure.Representatives.Values.Contains(persisted.Id) ||
                persisted.Gameplay.Auction.Listings.Any(listing => listing.Status == LocalAuctionStatus.Active) ||
                persisted.Gameplay.Mailbox.Mails.Any(mail => !mail.Deleted && !mail.FullyClaimed))
                throw new LocalCharacterDeleteBlockedException();

            using var obligations = LocalCommand(write, """
                SELECT EXISTS(SELECT 1 FROM local_guild_members WHERE character_id=@id)
                    OR EXISTS(SELECT 1 FROM local_guilds WHERE master_id=@id)
                    OR EXISTS(SELECT 1 FROM local_auction_active_index WHERE character_id=@id)
                    OR EXISTS(SELECT 1 FROM local_raid_attempts WHERE character_id=@id AND state=0)
                    OR EXISTS(SELECT 1 FROM local_raid_reward_entitlements WHERE character_id=@id AND pending=1)
                    OR EXISTS(SELECT 1 FROM local_raid_attempts a
                        JOIN local_raid_bidding_auctions b ON b.raid_id=a.raid_id
                        WHERE a.character_id=@id AND b.phase<>3)
                    OR EXISTS(SELECT 1 FROM local_raid_bidding_credits WHERE character_id=@id AND claimed=0)
                """);
            obligations.Parameters.AddWithValue("@id", target.Id);
            if (Convert.ToInt64(await obligations.ExecuteScalarAsync(token)) != 0)
                throw new LocalCharacterDeleteBlockedException();

            await PreserveClient110AchievementLevelsAsync(write, current, token);
            await ReserveOldCharacterNameAsync(write, persisted, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), token);

            // Character-owned relational assets and append receipts are the
            // non-cascading children. Remove mail explicitly so its identity
            // trigger runs. Account-owned assets have NULL character_id.
            using var children = LocalCommand(write, """
                DELETE FROM local_item_assets WHERE character_id=@id AND account=@account;
                DELETE FROM local_weapon_assets WHERE character_id=@id AND account=@account;
                DELETE FROM local_character_mail_rows WHERE character_id=@id;
                DELETE FROM local_character_receipt_appends WHERE character_id=@id;
                DELETE FROM local_character_receipts WHERE character_id=@id
                """);
            children.Parameters.AddWithValue("@account", expected.Account);
            children.Parameters.AddWithValue("@id", target.Id);
            await children.ExecuteNonQueryAsync(token);

            using var delete = LocalCommand(write, """
                DELETE FROM local_entry_characters
                WHERE id=@id AND account=@account AND revision=@revision
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                        AND epoch=@epoch AND phase=@phase AND selected_id IS NULL)
                """);
            AddLocalExpected(delete, expected);
            delete.Parameters.AddWithValue("@id", target.Id);
            delete.Parameters.AddWithValue("@revision", target.Revision);
            await RequireLocalWriteAsync(delete, token);

            var remaining = expected.Characters.Where(character => character.Id != target.Id).ToImmutableArray();
            var next = LocalRosterLayoutRules.Align(
                await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account), remaining);
            Fence(next, expected);
            return next;
        }, token, expected.Account);
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalCharacterRenameStore
{
    public ValueTask<IPreparedLocalEntryWrite> PrepareCharacterRenameAsync(LocalAccountSnapshot expected,
        LocalCharacterRenameCommand request, long now, CancellationToken token)
    {
        var planned = LocalCharacterRenameRules.Complete(expected, request, now);
        return PrepareLocalWriteAsync(async write =>
        {
            var current = LocalRosterLayoutRules.Align(await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account),expected.Characters);
            Fence(current, expected);
            if (!LocalAssetsRules.SameAccountFacts(current with
                {
                    EmptyRosterProbe = expected.EmptyRosterProbe,
                    LastSceneTransition = expected.LastSceneTransition
                }, expected))
                throw new LocalEntryLeaseException();
            var changed = LocalCharacterRenameRules.Complete(current, request, now);
            if (JsonSerializer.Serialize(changed) != JsonSerializer.Serialize(planned))
                throw new LocalEntryLeaseException();
            if (await NameUnavailableAsync(write.Connection, write.Transaction, changed.Name, now, token))
                throw new LocalEntryNameTakenException();

            var old = current.Characters[request.DisplayIndex];
            if (LocalCharacterRenameRules.State(old).PendingSource == LocalCharacterRenameRules.PurchaseSource)
                await ReserveOldCharacterNameAsync(write, old, now, token);
            using var update = LocalCommand(write, """
                UPDATE local_entry_characters SET name=@name,name_key=@key,gameplay_json=@gameplay,revision=@next
                WHERE account=@account AND id=@id AND revision=@revision AND name=@old
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                        AND epoch=@epoch AND phase=@phase AND selected_id IS NULL)
                """);
            update.Parameters.AddWithValue("@name", changed.Name);
            update.Parameters.AddWithValue("@key", StrictUtf8.GetBytes(LocalEntryRules.NameKey(changed.Name)));
            update.Parameters.AddWithValue("@gameplay",
                await SerializeGameplayAsync(write.Connection, write.Transaction, changed.Id, changed.Gameplay, token));
            update.Parameters.AddWithValue("@next", changed.Revision);
            update.Parameters.AddWithValue("@id", old.Id);
            update.Parameters.AddWithValue("@revision", old.Revision);
            update.Parameters.AddWithValue("@old", old.Name);
            AddLocalExpected(update, current);
            await RequireLocalWriteAsync(update, token);

            var next = LocalRosterLayoutRules.Align(await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account),expected.Characters);
            var proposed = current with
            {
                Characters = current.Characters.Select(c => c.Id == changed.Id ? changed : c).ToImmutableArray()
            };
            if (!LocalAssetsRules.SameAccountFacts(next, proposed))
                throw new InvalidDataException("Character rename durable readback differs from its exact plan.");
            return next;
        }, token, expected.Account);
    }

    private static async Task ReserveOldCharacterNameAsync(MySqlWriteTransaction write, LocalCharacter old,
        long now, CancellationToken token)
    {
        using var command = LocalCommand(write, "SELECT expires_at FROM local_name_reservations WHERE name_key=@key FOR UPDATE");
        command.Parameters.AddWithValue("@key", StrictUtf8.GetBytes(LocalEntryRules.NameKey(old.Name)));
        object? existing = await command.ExecuteScalarAsync(token);
        if (existing is not null && Convert.ToInt64(existing) > now)
            throw new InvalidDataException("Old character name has a conflicting active reservation.");
        command.CommandText = existing is null
            ? "INSERT INTO local_name_reservations(name_key,character_id,expires_at) VALUES(@key,@id,@until)"
            : "UPDATE local_name_reservations SET character_id=@id,expires_at=@until WHERE name_key=@key AND expires_at<=@now";
        command.Parameters.AddWithValue("@id", old.Id);
        command.Parameters.AddWithValue("@until", checked(now + LocalCharacterRenameRules.ReservationSeconds));
        command.Parameters.AddWithValue("@now", now);
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("Old character name reservation changed before the rename.");
    }
}

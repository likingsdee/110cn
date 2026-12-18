using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static bool IsPureMotion(LocalAccountSnapshot expected, LocalAccountSnapshot next)
    {
        if (expected.Phase != LocalEntryPhase.TownReady || expected.Selected is not { } previous ||
            next.Selected is not { } moved || previous.Revision == long.MaxValue || moved.Revision != previous.Revision + 1 ||
            (moved with { X = previous.X, Y = previous.Y, WireTail = previous.WireTail, Revision = previous.Revision }) != previous ||
            (next with { Selected = previous, Characters = expected.Characters }) != expected ||
            next.Characters.Length != expected.Characters.Length)
            return false;
        return expected.Characters.Zip(next.Characters).All(pair =>
            pair.Second == (pair.First.Id == previous.Id ? moved : pair.First));
    }

    private static bool IsTownScenePositionOnly(LocalAccountSnapshot expected, LocalAccountSnapshot next)
    {
        if (expected.Phase != LocalEntryPhase.TownReady || expected.Selected is not { } previous ||
            next.Selected is not { } moved || previous.Revision == long.MaxValue || moved.Revision != previous.Revision + 1 ||
            (moved.Town == previous.Town && moved.Area == previous.Area) ||
            (next with { Selected = previous, Characters = expected.Characters }) != expected ||
            next.Characters.Length != expected.Characters.Length)
            return false;

        var previousPosition = moved with
        {
            Town = previous.Town, Area = previous.Area, X = previous.X, Y = previous.Y,
            Direction = previous.Direction, State = previous.State, RoomReturnPoint = previous.RoomReturnPoint,
            Revision = previous.Revision
        };
        return previousPosition == previous && expected.Characters.Zip(next.Characters).All(pair =>
            pair.Second == (pair.First.Id == previous.Id ? moved : pair.First));
    }

    private ValueTask<IPreparedLocalEntryWrite> PrepareMotionAsync(LocalAccountSnapshot expected,
        LocalCharacter moved, CancellationToken token) => PrepareLocalWriteAsync(async write =>
    {
        // A position cannot create, move or retire an asset UID.
        // Under _fastRuntimePath, verify the committed snapshot version via indexed SQL
        // instead of re-reading every character's full gameplay_json twice per step.
        var current = await TryReuseLockedMotionSnapshotAsync(write.Connection, write.Transaction, expected, token)
            ?? await ReadLocalSnapshot(write.Connection, write.Transaction, token,
                expected.Account, validateGlobalAssets: false, mailboxCandidates:expected.Characters);
        Fence(current, expected);
        var persisted = current.Selected ?? throw new LocalEntryLeaseException();
        var previous = expected.Selected!;
        if (moved.Direction > 7 || persisted.Revision != previous.Revision || persisted.Town != previous.Town || persisted.Area != previous.Area ||
            persisted.X != previous.X || persisted.Y != previous.Y || persisted.WireTail != previous.WireTail ||
            persisted.Direction != previous.Direction || persisted.State != previous.State ||
            persisted.RoomReturnPoint != previous.RoomReturnPoint)
            throw new LocalEntryLeaseException();
        LocalCharacterRenameRules.RequireUnchanged(persisted, moved);
        if (moved.Name != persisted.Name)
            throw new InvalidDataException("Entry save cannot change a character name.");
        var character = persisted with { X = moved.X, Y = moved.Y, WireTail = moved.WireTail, Revision = moved.Revision };
        var planned = current with
        {
            Selected = character,
            Characters = current.Characters.Select(c => c.Id == character.Id ? character : c).ToImmutableArray()
        };
        using var command = LocalCommand(write, """
            UPDATE local_entry_characters SET x=@x,y=@y,wire_tail=@tail,revision=@nextRevision
            WHERE account=@account AND id=@id AND revision=@revision
                AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                    AND epoch=@epoch AND phase=@phase AND selected_id=@id)
            """);
        AddLocalExpected(command, expected);
        command.Parameters.AddWithValue("@id", character.Id);
        command.Parameters.AddWithValue("@revision", previous.Revision);
        command.Parameters.AddWithValue("@nextRevision", character.Revision);
        command.Parameters.AddWithValue("@x", character.X);
        command.Parameters.AddWithValue("@y", character.Y);
        command.Parameters.AddWithValue("@tail", character.WireTail);
        await RequireLocalWriteAsync(command, token);
        if (_fastRuntimePath)
            return planned;
        var saved = await ReadLocalSnapshot(write.Connection, write.Transaction, token,
            expected.Account, validateGlobalAssets: false, mailboxCandidates:current.Characters);
        if (!LocalAssetsRules.SameAccountFacts(planned, saved))
            throw new InvalidDataException("Saved town motion differs from its authorized position-only change.");
        return saved;
    }, token, expected.Account, onCommitted: _fastRuntimePath ? RememberCommittedMotion : null);
}

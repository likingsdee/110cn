using System.Collections.Immutable;
using System.Data;
using System.Net.Sockets;
using System.Security.Authentication;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public enum CharacterDirectoryStatus
{
    Ready,
    Unavailable,
    NotActivated,
    IdentityMismatch,
    LocalEntryDisabled
}

public sealed record LocalCharacterDirectoryEntry(ushort CharacterId, string Account, string Name, byte Level, byte Job);

public sealed record CharacterDirectorySnapshot(
    CharacterDirectoryStatus Status, ImmutableArray<LocalCharacterDirectoryEntry> Characters);

internal sealed class MySqlCharacterDirectory
{
    private readonly MySqlConnectionFactory _factory;
    private readonly Guid _expectedDatabaseId;

    public MySqlCharacterDirectory(MySqlConnectionFactory factory, Guid expectedDatabaseId)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (expectedDatabaseId == Guid.Empty)
            throw new ArgumentException("An expected character directory database identity is required.", nameof(expectedDatabaseId));
        _factory = factory;
        _expectedDatabaseId = expectedDatabaseId;
    }

    public async Task<CharacterDirectorySnapshot> ReadAsync(CancellationToken token, ushort? characterId = null)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var transaction = await db.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            MySqlStorageState? state;
            try
            {
                state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, "", token);
            }
            catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                token.ThrowIfCancellationRequested();
                return new(CharacterDirectoryStatus.NotActivated, []);
            }
            if (state is null)
                return new(CharacterDirectoryStatus.NotActivated, []);
            if (state.DatabaseId != _expectedDatabaseId)
                return new(CharacterDirectoryStatus.IdentityMismatch, []);
            if (state.Phase != MySqlStoragePhase.Active || !state.WriteAdmissionOpened)
                return new(CharacterDirectoryStatus.NotActivated, []);
            switch (state.Modules)
            {
                case "foundation" or "foundation,counter" or "foundation,counter,adjustment":
                    return new(CharacterDirectoryStatus.LocalEntryDisabled, []);
                case "foundation,local-entry" or "foundation,counter,local-entry" or "foundation,counter,adjustment,local-entry"
                    or "foundation,local-entry,cloud-auth" or "foundation,counter,local-entry,cloud-auth"
                    or "foundation,counter,adjustment,local-entry,cloud-auth":
                    break;
                default:
                    return new(CharacterDirectoryStatus.Unavailable, []);
            }

            var characters = ImmutableArray.CreateBuilder<LocalCharacterDirectoryEntry>();
            using (var command = db.CreateCommand())
            {
                command.Transaction = transaction;
                // Preserve the empty local roster while returning every cloud character
                // with its actual account. Empty cloud accounts add no directory rows.
                command.CommandText = """
                    SELECT c.id,c.name,c.level,c.job,a.account
                    FROM local_entry_accounts a
                    LEFT JOIN local_entry_characters c ON c.account=a.account AND (@characterId IS NULL OR c.id=@characterId)
                    WHERE a.account='local' OR c.id IS NOT NULL
                    ORDER BY c.id LIMIT 65536
                    """;
                command.Parameters.Add("@characterId", MySqlDbType.Int64).Value = (object?)characterId ?? DBNull.Value;
                await using var rows = await command.ExecuteReaderAsync(token);
                if (!await rows.ReadAsync(token))
                    return new(CharacterDirectoryStatus.Unavailable, []);
                do
                {
                    if (rows.IsDBNull(0))
                        continue;
                    ushort id = checked((ushort)rows.GetInt64(0));
                    byte level = checked((byte)rows.GetInt64(2));
                    byte job = checked((byte)rows.GetInt64(3));
                    if (id == 0 || level == 0 || job > 16)
                        return new(CharacterDirectoryStatus.Unavailable, []);
                    string accountName = System.Text.Encoding.UTF8.GetString(rows.GetFieldValue<byte[]>(4));
                    if (!LocalAccountIdentity.IsValid(accountName))
                        return new(CharacterDirectoryStatus.Unavailable, []);
                    characters.Add(new(id, accountName, rows.GetString(1), level, job));
                } while (await rows.ReadAsync(token));
            }

            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return new(CharacterDirectoryStatus.Ready, characters.ToImmutable());
        }
        catch (Exception error) when (error is MySqlException or InvalidOperationException or InvalidDataException or
            InvalidCastException or OverflowException or ArgumentException or IOException or TimeoutException or
            SocketException or AuthenticationException)
        {
            token.ThrowIfCancellationRequested();
            return new(CharacterDirectoryStatus.Unavailable, []);
        }
    }
}

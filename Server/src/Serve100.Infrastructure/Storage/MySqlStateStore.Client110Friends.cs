using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalClient110FriendDirectory
{
    public async Task<IReadOnlyList<LocalSocialCharacter>> ReadClient110FriendTargetsAsync(
        IReadOnlyList<ushort> characters, CancellationToken token)
    {
        if (characters.Count > LocalClient110FriendExecutor.Capacity)
            throw new InvalidDataException("Too many friend identities for one directory read");
        if (characters.Count == 0)
            return [];

        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var rows = new List<(string Account, ushort Character)>(characters.Count);
            using (var query = db.CreateCommand())
            {
                query.Transaction = tx;
                var parameters = Enumerable.Range(0, characters.Count).Select(index => $"@id{index}").ToArray();
                query.CommandText = $"SELECT account,id FROM local_entry_characters WHERE id IN ({string.Join(",", parameters)})";
                for (int index = 0; index < parameters.Length; index++)
                    query.Parameters.AddWithValue(parameters[index], characters[index]);
                await using var reader = await query.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                    rows.Add((ReadLocalUtf8(reader, 0), checked((ushort)reader.GetInt64(1))));
            }

            var result = new List<LocalSocialCharacter>(rows.Count);
            foreach (var accountRows in rows.GroupBy(row => row.Account, StringComparer.Ordinal))
            {
                var account = await ReadLocalSnapshot(db, tx, token, accountRows.Key, validateGlobalAssets: false);
                foreach (var row in accountRows)
                {
                    var character = account.Characters.SingleOrDefault(candidate => candidate.Id == row.Character)
                        ?? throw new InvalidDataException("Friend directory changed within its read snapshot");
                    result.Add(new(account, character));
                }
            }
            await tx.CommitAsync(token);
            return result;
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("FriendDirectory", error);
        }
    }
}

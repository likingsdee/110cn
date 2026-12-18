using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            var result=ImmutableArray.CreateBuilder<LocalAbaddonHistory>(current.Characters.Length);
            foreach(var character in current.Characters)
                result.Add(new(character.Id,character.Name,ReadReceiptJson(db,transaction,character.Id,token).Values
                    .Where(row=>row.Key.StartsWith("abaddon-",StringComparison.Ordinal)||row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                        ||row.Key.StartsWith("dungeon-settlement:",StringComparison.Ordinal))
                    .ToImmutableDictionary()));
            token.ThrowIfCancellationRequested();transaction.Commit();return result.MoveToImmutable();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AbaddonHistory",error);}
    }
}

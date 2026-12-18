using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110DungeonAndLifeStore
{
    private const string Client110DungeonAndLifePrefix = "client110-dnl:v1:account:";
    private static string DungeonAndLifeAccountKey(string account) => Client110DungeonAndLifePrefix + account;

    async Task<Client110DungeonAndLifeState> IClient110DungeonAndLifeStore.ReadAsync(string account, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var state = await ReadReturnValueAsync<Client110DungeonAndLifeState>(db, tx, DungeonAndLifeAccountKey(account), token);
            await tx.CommitAsync(token);
            return state ?? Client110DungeonAndLifeState.Empty;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110DungeonAndLifeRead", error);
        }
    }

    async Task<Client110DungeonAndLifeState> IClient110DungeonAndLifeStore.MutateAsync(
        string account,
        Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            var previous = await ReadReturnValueAsync<Client110DungeonAndLifeState>(
                write.Connection, write.Transaction, DungeonAndLifeAccountKey(account), token)
                ?? Client110DungeonAndLifeState.Empty;
            var next = mutate(previous);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, DungeonAndLifeAccountKey(account), next, token);
            write.Commit();
            write.Dispose();
            write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110DungeonAndLifeWrite", error);
            throw;
        }
    }
}

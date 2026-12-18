using System.Data;
using System.Text;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110AccountFriendStore
{
    private const string Client110AccountFriendsPrefix = "client110-acct-friends:v1:account:";
    private static string AccountFriendsKey(string account) => Client110AccountFriendsPrefix + account;

    async Task<Client110AccountFriendState> IClient110AccountFriendStore.ReadAsync(string account, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var state = await ReadReturnValueAsync<Client110AccountFriendState>(db, tx, AccountFriendsKey(account), token);
            await tx.CommitAsync(token);
            return state ?? Client110AccountFriendState.Empty;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110AccountFriendsRead", error);
        }
    }

    async Task<(string Account, string AdventureName)?> IClient110AccountFriendStore.FindByAdventureNameAsync(
        string adventureName, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(adventureName))
            return null;
        try
        {
            await using var db = await _factory.OpenAsync(token);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT account, state_json FROM local_account_adventure WHERE name_key=@key LIMIT 1";
            cmd.Parameters.AddWithValue("@key", Encoding.UTF8.GetBytes(LocalEntryRules.NameKey(adventureName.Trim())));
            await using var reader = await cmd.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token))
                return null;
            string account = reader.GetString(0);
            byte[] raw = (byte[])reader[1];
            string realName = adventureName.Trim();
            try
            {
                var adv = ReadAdventureState(raw);
                if (!string.IsNullOrWhiteSpace(adv.Name))
                    realName = adv.Name;
            }
            catch (InvalidDataException)
            {
                // Preserve matched name_key text if legacy state_json fails strict deserialization.
            }
            return (account, realName);
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110AccountFriendsLookup", error);
        }
    }

    async Task<Client110AccountFriendState> IClient110AccountFriendStore.MutateSingleAsync(
        string account,
        Func<Client110AccountFriendState, Client110AccountFriendState> mutate,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            var previous = await ReadReturnValueAsync<Client110AccountFriendState>(
                write.Connection, write.Transaction, AccountFriendsKey(account), token)
                ?? Client110AccountFriendState.Empty;
            var next = mutate(previous);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, AccountFriendsKey(account), next, token);
            write.Commit();
            write.Dispose();
            write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AccountFriendsWrite", error);
            throw;
        }
    }

    async Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> IClient110AccountFriendStore.MutatePairAsync(
        string accountA,
        string accountB,
        Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate,
        CancellationToken token)
    {
        if (string.Equals(accountA, accountB, StringComparison.Ordinal))
        {
            var single = await ((IClient110AccountFriendStore)this).MutateSingleAsync(
                accountA, s => mutate(s, s).Item1, token);
            return (single, single);
        }

        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            // Lock accounts in deterministic lexicographical order to guarantee deadlock freedom.
            bool aFirst = StringComparer.Ordinal.Compare(accountA, accountB) < 0;
            await LockLocalAccountAsync(write, aFirst ? accountA : accountB, token);
            await LockLocalAccountAsync(write, aFirst ? accountB : accountA, token);

            var prevA = await ReadReturnValueAsync<Client110AccountFriendState>(
                write.Connection, write.Transaction, AccountFriendsKey(accountA), token)
                ?? Client110AccountFriendState.Empty;
            var prevB = await ReadReturnValueAsync<Client110AccountFriendState>(
                write.Connection, write.Transaction, AccountFriendsKey(accountB), token)
                ?? Client110AccountFriendState.Empty;
            var (nextA, nextB) = mutate(prevA, prevB);

            if (!ReferenceEquals(nextA, prevA))
                await SaveReturnValueAsync(write, AccountFriendsKey(accountA), nextA, token);
            if (!ReferenceEquals(nextB, prevB))
                await SaveReturnValueAsync(write, AccountFriendsKey(accountB), nextB, token);

            write.Commit();
            write.Dispose();
            write = null;
            return (nextA, nextB);
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AccountFriendsPairWrite", error);
            throw;
        }
    }
}

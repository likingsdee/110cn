using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110AdvancedDungeonStore
{
    private const string Client110AdvWeeklyPrefix = "client110-adv-weekly:v1:account:";
    private const string Client110NoblessePrefix = "client110-noblesse:v1:account:";
    private const string Client110ElvenmerePrefix = "client110-elvenmere:v1:account:";

    private static string AdvWeeklyKey(string account) => Client110AdvWeeklyPrefix + account;
    private static string NoblesseKey(string account) => Client110NoblessePrefix + account;
    private static string ElvenmereKey(string account) => Client110ElvenmerePrefix + account;

    async Task<Client110AdvancedDungeonWeeklyState> IClient110AdvancedDungeonStore.ReadWeeklyAsync(string account, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var state = await ReadReturnValueAsync<Client110AdvancedDungeonWeeklyState>(db, tx, AdvWeeklyKey(account), token);
            await tx.CommitAsync(token);
            return state ?? Client110AdvancedDungeonWeeklyState.Empty;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110AdvWeeklyRead", error);
        }
    }

    async Task<Client110AdvancedDungeonWeeklyState> IClient110AdvancedDungeonStore.MutateWeeklyAsync(
        string account,
        Func<Client110AdvancedDungeonWeeklyState, Client110AdvancedDungeonWeeklyState> mutate,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            var previous = await ReadReturnValueAsync<Client110AdvancedDungeonWeeklyState>(
                write.Connection, write.Transaction, AdvWeeklyKey(account), token)
                ?? Client110AdvancedDungeonWeeklyState.Empty;
            var next = mutate(previous);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, AdvWeeklyKey(account), next, token);
            write.Commit();
            write.Dispose();
            write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AdvWeeklyWrite", error);
            throw;
        }
    }

    async Task<Client110NoblessePersistedState> IClient110AdvancedDungeonStore.ReadNoblesseAsync(string account, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var state = await ReadReturnValueAsync<Client110NoblessePersistedState>(db, tx, NoblesseKey(account), token);
            await tx.CommitAsync(token);
            return state ?? Client110NoblessePersistedState.Empty;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110NoblesseRead", error);
        }
    }

    async Task<Client110NoblessePersistedState> IClient110AdvancedDungeonStore.MutateNoblesseAsync(
        string account,
        Func<Client110NoblessePersistedState, Client110NoblessePersistedState> mutate,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            var previous = await ReadReturnValueAsync<Client110NoblessePersistedState>(
                write.Connection, write.Transaction, NoblesseKey(account), token)
                ?? Client110NoblessePersistedState.Empty;
            var next = mutate(previous);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, NoblesseKey(account), next, token);
            write.Commit();
            write.Dispose();
            write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110NoblesseWrite", error);
            throw;
        }
    }

    async Task<Client110ElvenmerePersistedState> IClient110AdvancedDungeonStore.ReadElvenmereAsync(string account, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var state = await ReadReturnValueAsync<Client110ElvenmerePersistedState>(db, tx, ElvenmereKey(account), token);
            await tx.CommitAsync(token);
            return state ?? Client110ElvenmerePersistedState.Empty;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110ElvenmereRead", error);
        }
    }

    async Task<Client110ElvenmerePersistedState> IClient110AdvancedDungeonStore.MutateElvenmereAsync(
        string account,
        Func<Client110ElvenmerePersistedState, Client110ElvenmerePersistedState> mutate,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            var previous = await ReadReturnValueAsync<Client110ElvenmerePersistedState>(
                write.Connection, write.Transaction, ElvenmereKey(account), token)
                ?? Client110ElvenmerePersistedState.Empty;
            var next = mutate(previous);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, ElvenmereKey(account), next, token);
            write.Commit();
            write.Dispose();
            write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110ElvenmereWrite", error);
            throw;
        }
    }

    async Task<LocalAssetsSnapshot?> IClient110AdvancedDungeonStore.ReadAccountCharacterAssetsAsync(
        string account,
        ushort characterId,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(account) || characterId == 0)
            return null;
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var snapshot = await ReadLocalSnapshot(db, tx, token, account, validateGlobalAssets: false);
            var target = snapshot.Characters.FirstOrDefault(c => c.Id == characterId);
            if (target is null)
            {
                await tx.CommitAsync(token);
                return null;
            }
            var scoped = snapshot with { Selected = target };
            var assets = await ReadAssets(db, tx, scoped, token);
            await tx.CommitAsync(token);
            return assets;
        }
        catch (MySqlException error)
        {
            throw new LocalEntryPersistenceException("Client110AdvCharacterAssetsRead", error);
        }
    }

    async Task<bool> IClient110AdvancedDungeonStore.DeliverSystemMailToAccountCharacterAsync(
        string account,
        ushort targetCharacterId,
        string deliveryKey,
        LocalSystemMailDraft draft,
        uint createdUnix,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(account) || targetCharacterId == 0)
            return false;
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account, token);
            await LockAssetCharactersAsync(write, targetCharacterId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, account, validateGlobalAssets: false);
            var target = current.Characters.FirstOrDefault(c => c.Id == targetCharacterId);
            if (target is null)
            {
                write.Dispose();
                write = null;
                return false;
            }

            var targetAccount = current with { Selected = target };
            var beforeAssets = await ReadAssets(write.Connection, write.Transaction, targetAccount, token);
            var delivery = LocalMailboxRules.Deliver(target.Id, target.Gameplay.Mailbox, deliveryKey, draft, createdUnix);
            if (ReferenceEquals(delivery.Next, target.Gameplay.Mailbox))
            {
                // 幂等重放：该 deliveryKey 已投递过
                write.Commit();
                write.Dispose();
                write = null;
                return true;
            }

            var updatedChar = target with
            {
                Revision = checked(target.Revision + 1),
                Gameplay = target.Gameplay with { Mailbox = delivery.Next }
            };
            var updatedAccount = targetAccount with
            {
                Selected = updatedChar,
                Characters = targetAccount.Characters.Select(c => c.Id == updatedChar.Id ? updatedChar : c).ToImmutableArray()
            };
            var updatedAssets = BindCarrySnapshot(updatedAccount, beforeAssets with { Revision = updatedChar.Revision });
            await SaveSocialCharacter(write, targetAccount, updatedChar, updatedAssets, token);
            write.Commit();
            write.Dispose();
            write = null;
            return true;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AdvAccountMailDeliver", error);
            throw;
        }
    }
}

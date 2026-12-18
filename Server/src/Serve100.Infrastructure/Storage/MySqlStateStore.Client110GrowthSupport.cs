using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110GrowthSupportStore
{
    private const string Client110GrowthSupportPrefix = "client110-growth-support:v1:account:";

    public async Task<Client110GrowthSupportState?> ReadClient110GrowthSupportAsync(
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadGrowthSupportValueAsync(db, null, GrowthSupportAccountKey(account.Account), token);
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthSupportAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110GrowthSupportPlan plan,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? prepared = null;
        bool coreStarted = false;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);

            if (expected.Selected is null)
            {
                if (plan.AssetsChanged || plan.MailDelivered)
                    throw new InvalidDataException("Account-level growth support operation cannot mutate character assets or mail");

                // 选角界面轻量校验账号租约（owner/epoch/phase），避免重跑 5 表全量 ReadLocalSnapshot。
                using (var fence = LocalCommand(write, """
                    SELECT 1 FROM local_entry_accounts
                    WHERE account=@account AND owner=@owner AND epoch=@epoch AND phase=@phase AND selected_id IS NULL
                    """))
                {
                    fence.Parameters.AddWithValue("@account", expected.Account);
                    fence.Parameters.AddWithValue("@owner", OwnerBytes(expected.OwnerGuid));
                    fence.Parameters.AddWithValue("@epoch", expected.Epoch);
                    fence.Parameters.AddWithValue("@phase", (int)expected.Phase);
                    if (expected.OwnerGuid == Guid.Empty || await fence.ExecuteScalarAsync(token) is null)
                        throw new LocalEntryLeaseException();
                }

                string accountKey = GrowthSupportAccountKey(expected.Account);
                var actualAccountState = (await ReadGrowthSupportValueAsync(write.Connection, write.Transaction, accountKey, token)
                    ?? Client110GrowthSupportState.Empty).Normalize();
                if (!Client110GrowthSupportRules.SameState(actualAccountState, plan.Previous))
                    throw new LocalEntryLeaseException();

                await SaveGrowthSupportValueAsync(write, accountKey, plan.Next, token);
                coreStarted = true;
                prepared = new AssetsWrite(
                    write,
                    expected,
                    new LocalAssetsSnapshot(expected.OwnerGuid, expected.Epoch, 0, 0, []));
                return prepared;
            }

            ushort charId = expected.Selected.Id;
            await LockAssetCharactersAsync(write, charId, null, token);

            string key = GrowthSupportAccountKey(expected.Account);
            var actual = (await ReadGrowthSupportValueAsync(write.Connection, write.Transaction, key, token)
                ?? Client110GrowthSupportState.Empty).Normalize();
            if (!Client110GrowthSupportRules.SameState(actual, plan.Previous))
                throw new LocalEntryLeaseException();

            var activeBefore = before ?? throw new LocalEntryLeaseException();
            var activeChar = plan.Character ?? throw new LocalEntryLeaseException();
            var activeAssets = plan.Assets ?? throw new LocalEntryLeaseException();

            coreStarted = true;
            prepared = await PrepareGameplayChangeCore(
                expected,
                activeBefore,
                activeChar,
                activeAssets,
                null,
                token,
                sharedWrite: write,
                deathScope: DeathReadScope.Full);
            await SaveGrowthSupportValueAsync(write, key, plan.Next, token);
            return prepared;
        }
        catch (Exception ex)
        {
            if (prepared is not null) prepared.Dispose();
            else if (write is not null && !coreStarted) DisposeFailedLocalWrite(write, ex);
            if (ex is MySqlException sql)
            {
                var wrapped = new LocalEntryPersistenceException("GrowthSupportPrepare", sql);
                wrapped.Data["MySqlErrorNumber"] = sql.Number;
                throw wrapped;
            }
            throw;
        }
    }

    private static string GrowthSupportAccountKey(string account) => Client110GrowthSupportPrefix + account;

    private static async Task<Client110GrowthSupportState?> ReadGrowthSupportValueAsync(
        MySqlConnection db,
        MySqlTransaction? tx,
        string key,
        CancellationToken token)
    {
        byte[] bytes = StrictUtf8.GetBytes(key);
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT `value` FROM foundation_state WHERE key_hash=@hash AND `key`=@key LIMIT 2";
        query.Parameters.Add("@hash", MySqlDbType.Binary).Value = SHA256.HashData(bytes);
        query.Parameters.Add("@key", MySqlDbType.LongBlob).Value = bytes;
        await using var reader = await query.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        var value = JsonSerializer.Deserialize<Client110GrowthSupportState>(reader.GetFieldValue<byte[]>(0))
            ?? throw new InvalidDataException("Growth support storage contains a null state");
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Duplicate growth support storage rows detected");
        return value.Normalize();
    }

    private static Task SaveGrowthSupportValueAsync(
        MySqlWriteTransaction write,
        string key,
        Client110GrowthSupportState value,
        CancellationToken token)
    {
        byte[] bytes = StrictUtf8.GetBytes(key);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        return WriteFoundationBucketAsync(
            write,
            hash,
            [new(hash, bytes, JsonSerializer.SerializeToUtf8Bytes(value.Normalize()))],
            token);
    }
}

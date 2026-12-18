using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110CardLotteryStore
{
    private const string Client110CardLotteryStorePrefix = "client110-card-lottery:20230921:account:";
    private Client110CardLotteryCatalog? _cardLotteryCatalog;

    internal void SetClient110CardLotteryCatalog(Client110CardLotteryCatalog? catalog)
        => _cardLotteryCatalog = catalog;

    public async Task<Client110CardLotteryState?> ReadClient110CardLotteryAsync(
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadCardLotteryValueAsync(db, null, CardLotteryAccountKey(account.Account), token);
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareClient110CardLotteryAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        Client110CardLotteryPlan plan,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? prepared = null;
        bool coreStarted = false;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            string key = CardLotteryAccountKey(expected.Account);
            var actual = await ReadCardLotteryValueAsync(write.Connection, write.Transaction, key, token);
            if (_cardLotteryCatalog is not { } catalog)
                throw new InvalidDataException("Card lottery catalog is unavailable");
            Client110CardLotteryRules.ValidatePlan(expected, before, actual, plan, catalog);

            coreStarted = true;
            prepared = await PrepareGameplayChangeCore(
                expected,
                before,
                plan.Character,
                plan.Assets,
                null,
                token,
                sharedWrite: write,
                deathScope: DeathReadScope.Full);
            await SaveCardLotteryValueAsync(write, key, plan.Next, token);
            return prepared;
        }
        catch (Exception ex)
        {
            if (prepared is not null) prepared.Dispose();
            else if (write is not null && !coreStarted) DisposeFailedLocalWrite(write, ex);
            if (ex is MySqlException sql)
            {
                var wrapped = new LocalEntryPersistenceException("CardLotteryPrepare", sql);
                wrapped.Data["MySqlErrorNumber"] = sql.Number;
                throw wrapped;
            }
            throw;
        }
    }

    private static string CardLotteryAccountKey(string account) => Client110CardLotteryStorePrefix + account;

    private static async Task<Client110CardLotteryState?> ReadCardLotteryValueAsync(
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
        var value = JsonSerializer.Deserialize<Client110CardLotteryState>(reader.GetFieldValue<byte[]>(0))
            ?? throw new InvalidDataException("Card lottery storage contains a null state");
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Card lottery storage contains a duplicate key");
        return value.Normalize();
    }

    private static Task SaveCardLotteryValueAsync(
        MySqlWriteTransaction write,
        string key,
        Client110CardLotteryState value,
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

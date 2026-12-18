using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110AttendanceEventsStore
{
    private const string Client110AttendanceEventsPrefix = "client110-attendance-events:v1:account:";

    public async Task<Client110AttendanceEventsState?> ReadClient110AttendanceEventsAsync(
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadAttendanceEventsValueAsync(db, null, AttendanceEventsAccountKey(account.Account), token);
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareClient110AttendanceEventsAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        Client110AttendanceEventsPlan plan,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? prepared = null;
        try
        {
            write = await BeginLocalAccountWriteAsync(token, expected.Account);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);

            string key = AttendanceEventsAccountKey(expected.Account);
            var actual = (await ReadAttendanceEventsValueAsync(write.Connection, write.Transaction, key, token)
                ?? Client110AttendanceEventsState.Empty).Normalize();
            if (!Client110AttendanceEventsRules.SameState(actual, plan.Previous))
                throw new LocalEntryLeaseException();

            prepared = await PrepareGameplayChangeCore(
                expected,
                before,
                plan.Character,
                plan.Assets,
                null,
                token,
                sharedWrite: write,
                deathScope: DeathReadScope.Full,
                allowAccountCargoUpgrade: plan.AccountCargoUpgraded,
                allowBattlePassUpdate: plan.BattlePassChanged);
            await SaveAttendanceEventsValueAsync(write, key, plan.Next, token);
            return prepared;
        }
        catch (Exception ex)
        {
            if (prepared is not null) prepared.Dispose();
            else if (write is not null) DisposeFailedLocalWrite(write, ex);
            if (ex is MySqlException sql)
            {
                var wrapped = new LocalEntryPersistenceException("AttendanceEventsPrepare", sql);
                wrapped.Data["MySqlErrorNumber"] = sql.Number;
                throw wrapped;
            }
            throw;
        }
    }

    private static string AttendanceEventsAccountKey(string account) => Client110AttendanceEventsPrefix + account;

    private static async Task<Client110AttendanceEventsState?> ReadAttendanceEventsValueAsync(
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
        var value = JsonSerializer.Deserialize<Client110AttendanceEventsState>(reader.GetFieldValue<byte[]>(0))
            ?? throw new InvalidDataException("Attendance events storage contains a null state");
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Attendance events storage contains a duplicate key");
        return value.Normalize();
    }

    private static Task SaveAttendanceEventsValueAsync(
        MySqlWriteTransaction write,
        string key,
        Client110AttendanceEventsState value,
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

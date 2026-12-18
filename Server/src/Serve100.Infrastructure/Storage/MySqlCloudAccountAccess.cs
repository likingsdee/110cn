using System.Security.Cryptography;
using System.Text;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static class MySqlCloudAccountAccess
{
    internal static async Task<MySqlStorageState> ValidateAsync(MySqlConnection db, CancellationToken token)
    {
        await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
        var state = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
        RequireAdmission(state, null);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state!.Modules, token,
            validateFateExchangeGuards: false);
        return state!;
    }

    internal static async Task RequireWriteAsync(MySqlConnection db, MySqlTransaction transaction,
        Guid expectedDatabaseId, CancellationToken token)
    {
        var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, " FOR SHARE", token);
        RequireAdmission(state, expectedDatabaseId);
        string lockName = "s9a1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(db.Database)))[..59];
        using var ownership = new MySqlCommand("SELECT IS_USED_LOCK(@name)", db, transaction);
        ownership.Parameters.AddWithValue("@name", lockName);
        object? holder = await ownership.ExecuteScalarAsync(token);
        if (holder is null or DBNull || state!.WriterConnection is not ulong writer || Convert.ToUInt64(holder) != writer)
            throw new InvalidOperationException("MySQL credential writes require the active game Host writer lease.");
    }

    private static void RequireAdmission(MySqlStorageState? state, Guid? expectedDatabaseId)
    {
        if (state is not { Phase: MySqlStoragePhase.Active, WriteAdmissionOpened: true } ||
            !state.Modules.Split(',').Contains(CloudAccountSchema.Module, StringComparer.Ordinal) ||
            expectedDatabaseId is Guid id && state.DatabaseId != id)
            throw new InvalidOperationException("The unified MySQL database has not admitted cloud authentication.");
    }
}

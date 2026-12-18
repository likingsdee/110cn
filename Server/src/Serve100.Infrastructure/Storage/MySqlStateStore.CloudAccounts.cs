using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static async Task EnsureCloudAccountAsync(MySqlWriteTransaction write, string accountName,
        CancellationToken token)
    {
        using var command = LocalCommand(write, """
            INSERT INTO local_entry_accounts(account,phase,cera)
            VALUES(@account,@phase,@cera)
            ON DUPLICATE KEY UPDATE account=local_entry_accounts.account
            """);
        command.Parameters.AddWithValue("@account", accountName);
        command.Parameters.AddWithValue("@phase", (int)LocalEntryPhase.Exited);
        command.Parameters.AddWithValue("@cera", MySqlReleaseInitialization.InitialAccountCera);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<string?> FindOwnerAccountAsync(MySqlConnection db, MySqlTransaction transaction,
        Guid owner, CancellationToken token)
    {
        if (owner == Guid.Empty)
            return null;
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT account FROM local_entry_accounts WHERE owner=@owner LIMIT 2";
        command.Parameters.AddWithValue("@owner", OwnerBytes(owner));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        string account = ReadLocalUtf8(reader, 0);
        if (!LocalAccountIdentity.IsValid(account) || await reader.ReadAsync(token))
            throw new InvalidDataException("An owner must bind exactly one valid account.");
        return account;
    }

    private static async Task<string> ResolveOwnerAccountAsync(MySqlConnection db, MySqlTransaction transaction,
        Guid owner, CancellationToken token) =>
        await FindOwnerAccountAsync(db, transaction, owner, token) ?? throw new LocalEntryLeaseException();
}

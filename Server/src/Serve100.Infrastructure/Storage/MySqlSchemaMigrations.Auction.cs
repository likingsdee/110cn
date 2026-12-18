using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeAuctionIndexesAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] prior,
        MySqlStoragePhase phase,bool maintenance,CancellationToken token)
    {
        using var version=db.CreateCommand();version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(phase==MySqlStoragePhase.Active&&marked<8&&!maintenance)
            throw new InvalidDataException("Auction index format 8 requires explicit stopped database maintenance");
        if(marked<8&&phase!=MySqlStoragePhase.Preparing)
            foreach(var table in prior)await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        foreach(var table in MySqlSchemaDefinition.AuctionIndexTables)
        {
            if(!present.ContainsKey(table.Name))
            {
                if(phase==MySqlStoragePhase.Preparing)continue;
                if(marked>=8)throw new InvalidDataException("The recorded auction index table is missing");
                await ExecuteAsync(db,table.CreateSql,token);
            }
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
    }
    private static async Task PublishAuctionFormatAsync(MySqlConnection db,CancellationToken token)
    {
        using var version=db.CreateCommand();version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        if(Convert.ToInt32(await version.ExecuteScalarAsync(token))>=8)
        {await MySqlAuctionIndex.VerifyAsync(db,null,token);return;}
        // DDL prefixes are harmless derived tables. The old ledger is never
        // changed; rebuilding and publishing format8 share one atomic commit.
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);
        await MySqlAuctionIndex.RebuildAsync(db,tx,token);
        using var publish=new MySqlCommand("UPDATE s9a1_storage_state SET format_version=8 WHERE singleton=1 AND format_version IN (1,2,3,4,5,6,7)",db,tx);
        if(await publish.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Auction index upgrade version changed");
        token.ThrowIfCancellationRequested();await tx.CommitAsync(CancellationToken.None);
    }
}

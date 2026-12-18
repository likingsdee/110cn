using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private static async Task<LocalFateExchangeState> ReadFateExchange(SqliteConnection db,SqliteTransaction transaction,
        long accountRevision,CancellationToken token)
    {
        long total;
        using(var count=db.CreateCommand())
        {
            count.Transaction=transaction;count.CommandText="SELECT COUNT(*) FROM local_fate_exchange_purchases WHERE account='local'";
            total=Convert.ToInt64(await count.ExecuteScalarAsync(token));
        }
        var latest=ImmutableArray.CreateBuilder<LocalFateExchangePurchase>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT p.product_id,p.period,p.period_key,p.buyer_character_id,p.account_revision,p.character_revision,
                    p.receipt_key,p.receipt_input_json,p.receipt_result_json,p.receipt_grants_json
                FROM local_fate_exchange_purchases p
                WHERE p.account='local' AND p.account_revision=(SELECT MAX(h.account_revision)
                    FROM local_fate_exchange_purchases h WHERE h.account=p.account AND h.product_id=p.product_id)
                ORDER BY p.product_id;
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var grants=JsonSerializer.Deserialize<ImmutableArray<LocalAssetGrantResult>>(reader.GetString(9));
                var receipt=new LocalRewardReceipt(reader.GetString(6),reader.GetString(7),reader.GetString(8),reader.GetInt64(5)) {Grants=grants};
                latest.Add(new(checked((uint)reader.GetInt64(0)),checked((byte)reader.GetInt32(1)),reader.GetString(2),
                    checked((ushort)reader.GetInt32(3)),reader.GetInt64(4),receipt));
            }
        }
        var state=new LocalFateExchangeState(total,latest.ToImmutable());LocalFateExchangeRules.ValidateState(state,accountRevision);return state;
    }
    private static async Task AppendFateExchange(SqliteConnection db,SqliteTransaction transaction,
        LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual,CancellationToken token)
    {
        if(LocalFateExchangeRules.Same(before.Exchange,actual.Exchange))return;
        if(planned.PendingExchange is not {} input || actual.Exchange.Total!=checked(before.Exchange.Total+1)
            || actual.AccountRevision!=checked(before.AccountRevision+1))
            throw new InvalidDataException("Account exchange must append one purchase with one shared revision");
        var purchase=actual.Exchange.Latest.Single(row=>row.Product==input.Request.Template);
        if(purchase.AccountRevision!=actual.AccountRevision || purchase.Buyer!=actual.CharacterId || purchase.Receipt.Revision!=actual.Revision
            || !LocalFateExchangeRules.MatchesMaterialization(before,planned,actual))
            throw new InvalidDataException("Account exchange receipt differs from its frozen purchase and actual grant");
        using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText="""
            INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
            VALUES('local',4171,$product,$period,$periodKey,1,$buyer,$accountRevision,$characterRevision,$receiptKey,$input,$result,$grants);
            """;
        command.Parameters.AddWithValue("$product",(long)purchase.Product);command.Parameters.AddWithValue("$period",purchase.Period);
        command.Parameters.AddWithValue("$periodKey",purchase.PeriodKey);command.Parameters.AddWithValue("$buyer",purchase.Buyer);
        command.Parameters.AddWithValue("$accountRevision",purchase.AccountRevision);command.Parameters.AddWithValue("$characterRevision",purchase.Receipt.Revision);
        command.Parameters.AddWithValue("$receiptKey",purchase.Receipt.Key);command.Parameters.AddWithValue("$input",purchase.Receipt.Input);
        command.Parameters.AddWithValue("$result",purchase.Receipt.Result);command.Parameters.AddWithValue("$grants",JsonSerializer.Serialize(purchase.Receipt.Grants));
        if(await command.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Account exchange did not append exactly one purchase");
    }
    private static bool SameSharedAccount(LocalAccountSnapshot left,LocalAccountSnapshot right)=>left.Cera==right.Cera && left.AccountCargoGold==right.AccountCargoGold && left.Premium==right.Premium
        && left.AssetRevision==right.AssetRevision && LocalFateExchangeRules.Same(left.Exchange,right.Exchange);
}

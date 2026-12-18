using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAuctionMarketStore
{
    public async Task<LocalAuctionMarketSnapshot> ReadAuctionMarketAsync(uint itemId,byte subtype,CancellationToken token)
    {
        if(itemId is 0 or >int.MaxValue||subtype>1)throw new InvalidDataException("Auction market query fields are invalid");
        try
        {
            await using var db=await _factory.OpenAsync(token);
            using var command=db.CreateCommand();
            command.CommandText="""
                SELECT id,JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction.Market')
                FROM local_entry_characters
                WHERE JSON_CONTAINS(JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.Auction.Market.Sales[*].ItemId'),CAST(@item AS JSON))
                ORDER BY id
                """;
            command.Parameters.AddWithValue("@item",itemId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var sales=ImmutableArray.CreateBuilder<LocalAuctionSale>();var days=ImmutableArray.CreateBuilder<LocalAuctionDailyPrice>();
            await using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                ushort seller=checked((ushort)reader.GetInt64(0));
                var market=JsonSerializer.Deserialize<LocalAuctionMarketState>(reader.GetString(1))
                    ??throw new InvalidDataException("Auction market profile is absent");
                LocalAuctionMarketRules.Validate(market,seller);
                sales.AddRange(market.Sales.Where(s=>s.ItemId==itemId&&s.Subtype==subtype));
                days.AddRange(market.Daily.Where(d=>d.ItemId==itemId&&d.Subtype==subtype));
            }
            return new(sales.ToImmutable(),days.ToImmutable());
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("AuctionMarketQuery",error);}
    }
}

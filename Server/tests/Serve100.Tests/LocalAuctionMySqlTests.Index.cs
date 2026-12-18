using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalAuctionMySqlTests
{
    private static async Task IndexUpgrade(int oldVersion)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        foreach(bool prefix in new[]{false,true})
        {
            await using var database=await MySqlTestDatabase.CreateAsync(token);
            var lease=await MySqlLocalEntryTests.Activate(database);Guid databaseId;
            var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new SearchCatalog());
            var seller=await Create(store,"cloud:81","OldIndexSeller",1234,567,null,token);ushort id=seller.Account.Selected!.Id;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var listing=SearchListing(id,2,now);
            var sale=new LocalAuctionSale(listing.Id,0,checked((ushort)(id+1)),listing.ItemId,0,1,77,0,now-1,listing.Item!.Attributes);
            await SeedSearchAuction(database,id,new(1000,[listing,SearchListing(id,3,now) with {Status=LocalAuctionStatus.Sold}]){Market=new([sale],[])},token);
            await using var db=await database.Factory.OpenAsync(token);
            using(var decorate=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.FutureRoot',17) WHERE id=@id",db))
            {decorate.Parameters.AddWithValue("@id",id);await decorate.ExecuteNonQueryAsync(token);}
            byte[] before=await IndexSource(db,id,token);
            databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!.DatabaseId;
            await lease.DisposeAsync();
            using(var old=new MySqlCommand($"DROP TABLE local_auction_sale_index;"+(prefix?"":" DROP TABLE local_auction_active_index;")
                +(oldVersion<7?" DROP TABLE local_character_mail_rows;":"")
                +$" UPDATE s9a1_storage_state SET format_version={oldVersion},writer_generation=31 WHERE singleton=1",db))
                await old.ExecuteNonQueryAsync(token);
            var modules=new[]{"foundation","local-entry"};
            await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,databaseId));
            var upgraded=await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,databaseId,activeCloudOnly:true);
            Check.Equal(31L,upgraded.WriterGeneration);Check.Equal(databaseId,upgraded.DatabaseId);Check.Bytes(before,await IndexSource(db,id,token));
            await MySqlAuctionIndex.VerifyAsync(db,null,token);
            using(var version=new MySqlCommand("SELECT format_version FROM s9a1_storage_state",db))Check.Equal((long)MySqlSchemaMigrations.FormatVersion,Convert.ToInt64(await version.ExecuteScalarAsync(token)));
            var page=await store.ReadAuctionPageAsync(LocalAuctionQueryRules.Prepare(new(0,0),new SearchCatalog()),now,token);
            Check.Equal(1,page.Total);Check.Equal(listing.Id,page.Listings.Single().Listing.Id);Check.Equal(77,LocalAuctionMarketRules.RecentAverage(page.Sales,now));
            Check.Equal(upgraded,await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,databaseId,activeCloudOnly:true));
            using(var missing=new MySqlCommand("DROP TABLE local_auction_active_index",db))await missing.ExecuteNonQueryAsync(token);
            await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,databaseId,activeCloudOnly:true));
            Check.Bytes(before,await IndexSource(db,id,token));
        }
    }

    private static async Task IndexUpgradeFailure()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new SearchCatalog());
        var seller=await Create(store,"cloud:81","IndexRecovery",100,200,null,token);ushort id=seller.Account.Selected!.Id;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();await SeedSearchAuction(database,id,new(1000,[SearchListing(id,2,now)]),token);
        await using var db=await database.Factory.OpenAsync(token);byte[] original=await IndexSource(db,id,token);
        var state=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;await lease.DisposeAsync();
        using(var breakSource=new MySqlCommand("""
            DROP TABLE local_auction_active_index,local_auction_sale_index;
            UPDATE s9a1_storage_state SET format_version=6 WHERE singleton=1;
            UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Auction.NextId',0)
            """,db))await breakSource.ExecuteNonQueryAsync(token);
        var modules=new[]{"foundation","local-entry"};
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,state.DatabaseId,activeCloudOnly:true));
        using(var inspect=new MySqlCommand("SELECT format_version,(SELECT COUNT(*) FROM local_auction_active_index),(SELECT COUNT(*) FROM local_auction_sale_index) FROM s9a1_storage_state",db))
        {
            await using var reader=await inspect.ExecuteReaderAsync(token);Check.True(await reader.ReadAsync(token));
            Check.Equal(6,reader.GetInt32(0));Check.Equal(0L,reader.GetInt64(1));Check.Equal(0L,reader.GetInt64(2));
        }
        using(var restore=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id",db))
        {restore.Parameters.AddWithValue("@json",original);restore.Parameters.AddWithValue("@id",id);await restore.ExecuteNonQueryAsync(token);}
        await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,token,state.DatabaseId,activeCloudOnly:true);
        Check.Bytes(original,await IndexSource(db,id,token));await MySqlAuctionIndex.VerifyAsync(db,null,token);
    }

    private static async Task IndexWrites()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var policy=new LocalAuctionTests.Policy();store.BindAssetCarryPolicy(policy);store.BindAuctionPolicy(policy);
        var seller=await Create(store,"cloud:81","IndexWriter",20000,0,new(LocalPlayerTradeTests.Stack,5,new(0,0)),token);
        var buyer=await Create(store,"cloud:82","IndexBuyer",1000,0,null,token);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan=LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,0,121,110,2,50),policy,now);
        await using var db=await database.Factory.OpenAsync(token);string before=await Facts();
        using(var pending=await store.PrepareAuctionAsync(seller.Account,seller.Assets!,plan,policy,token)){}
        Check.Equal(before,await Facts());await MySqlAuctionIndex.VerifyAsync(db,null,token);
        await Sql("CREATE TRIGGER wrong_active_index BEFORE INSERT ON local_auction_active_index FOR EACH ROW SET NEW.unit_price=NEW.unit_price+1");
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareAuctionAsync(seller.Account,seller.Assets!,plan,policy,token);});
        Check.Equal(before,await Facts());await MySqlAuctionIndex.VerifyAsync(db,null,token);await Sql("DROP TRIGGER wrong_active_index");
        using(var write=await store.PrepareAuctionAsync(seller.Account,seller.Assets!,plan,policy,token))
        {write.Commit();seller=new(write.ProposedAccount,write.ProposedAssets);}
        await MySqlAuctionIndex.VerifyAsync(db,null,token);
        var purchase=LocalAuctionRules.Purchase(buyer,seller,seller.Account.Selected!.Id,plan.ListingId,1,50,110,0,policy,now);
        before=await Facts();await Sql("CREATE TRIGGER wrong_sale_index BEFORE INSERT ON local_auction_sale_index FOR EACH ROW SET NEW.payload=CONCAT(NEW.payload,0x20)");
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareSocialTransferAsync(purchase,token);});
        Check.Equal(before,await Facts());await MySqlAuctionIndex.VerifyAsync(db,null,token);await Sql("DROP TRIGGER wrong_sale_index");
        using(var write=await store.PrepareSocialTransferAsync(purchase,token)){write.Commit();seller=write.ProposedRecipient;buyer=write.ProposedSender;}
        await MySqlAuctionIndex.VerifyAsync(db,null,token);
        await Sql("DELETE FROM local_auction_active_index");
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlAuctionIndex.VerifyAsync(db,null,token));
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,"foundation,local-entry",token));
        await MySqlAuctionIndex.RebuildAsync(db,null,token);await MySqlAuctionIndex.VerifyAsync(db,null,token);
        Check.Equal(1U,seller.Account.Selected!.Gameplay.Auction.Listings.Single().Quantity);
        async Task<string> Facts()=>JsonSerializer.Serialize(new{Seller=await store.ReadSocialParticipantAsync(seller.Account,token),Buyer=await store.ReadSocialParticipantAsync(buyer.Account,token)});
        async Task Sql(string sql){using var command=new MySqlCommand(sql,db);await command.ExecuteNonQueryAsync(token);}
    }

    private static async Task<byte[]> IndexSource(MySqlConnection db,ushort id,CancellationToken token)
    {using var query=new MySqlCommand("SELECT gameplay_json FROM local_entry_characters WHERE id=@id",db);query.Parameters.AddWithValue("@id",id);return(byte[])(await query.ExecuteScalarAsync(token))!;}
}

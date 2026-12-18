using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalAuctionMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Auction MySQL escrow purchase rollback offline account CAS cold mail and expiry preserve assets",Transactions);
        yield return("Auction MySQL shared crystal sale cancel and expiry conserve both account stacks and revisions",SharedCrystals);
        yield return("Auction MySQL expiry pages select only due active IDs across seller and cursor boundaries",ExpiryPages);
        yield return("Auction MySQL fixed pages match all legacy filters and bound returned price samples",SearchPages);
        yield return("Auction MySQL count page and price samples retain one snapshot during a concurrent sale",SearchSnapshot);
        foreach(int version in new[]{5,6,7})
            yield return($"Auction index format{version} maintenance backfill and interrupted DDL preserve original ledgers",()=>IndexUpgrade(version));
        yield return("Auction index scalar payload faults and abandoned writes roll back both participant ledgers",IndexWrites);
        yield return("Auction index malformed source rollback leaves the old version and resumes the exact DDL prefix",IndexUpgradeFailure);
    }
    private static async Task ExpiryPages()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new LocalAuctionTests.Policy());
        var first=await Create(store,"cloud:81","FirstSeller",0,0,null,token);
        var second=await Create(store,"cloud:82","SecondSeller",0,0,null,token);
        ushort firstId=first.Account.Selected!.Id,secondId=second.Account.Selected!.Id;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await Seed(firstId,37);await Seed(secondId,6);
        var due=Enumerable.Range(5,33).Select(i=>Candidate(firstId,i))
            .Concat(Enumerable.Range(5,2).Select(i=>Candidate(secondId,i))).ToArray();
        var page=await store.ReadDueAuctionListingsAsync(now,0,token);
        Check.True(page.SequenceEqual(due.Take(32)));
        var tail=await store.ReadDueAuctionListingsAsync(now,page[^1].ListingId,token);
        Check.True(tail.SequenceEqual(due.Skip(32)));
        Check.True((await store.ReadDueAuctionListingsAsync(now,tail[^1].ListingId,token)).IsEmpty);
        Check.True((await store.ReadDueAuctionListingsAsync(now-1,0,token)).IsEmpty);
        Check.Equal(Candidate(firstId,4),(await store.ReadDueAuctionListingsAsync(now+1,0,token))[0]);

        // Older character profiles can have no Auction member at all.
        await using var db=await database.Factory.OpenAsync(token);
        using var remove=db.CreateCommand();
        remove.CommandText="UPDATE local_entry_characters SET gameplay_json=JSON_REMOVE(CONVERT(gameplay_json USING utf8mb4),'$.Auction') WHERE id=@id";
        remove.Parameters.AddWithValue("@id",firstId);
        Check.Equal(1,await remove.ExecuteNonQueryAsync(token));
        await MySqlAuctionIndex.RebuildAsync(db,null,token);
        Check.True((await store.ReadDueAuctionListingsAsync(now,0,token)).SequenceEqual(due.Where(c=>c.CharacterId==secondId)));

        static LocalAuctionExpiryCandidate Candidate(ushort characterId,int sequence)=>new(characterId,((long)characterId<<32)|(uint)sequence);
        async Task Seed(ushort characterId,int count)
        {
            var listings=Enumerable.Range(1,count).Reverse().Select(i=>new LocalAuctionListing(
                Candidate(characterId,i).ListingId,1,null,2681725,1,10,1_000_000,now-10,i==4?now+1:now,
                i switch{1=>LocalAuctionStatus.Sold,2=>LocalAuctionStatus.Cancelled,3=>LocalAuctionStatus.Expired,_=>LocalAuctionStatus.Active}));
            var auction=new LocalAuctionState((uint)count+1,listings.ToImmutableArray());
            // A missing Status deserializes to Active in existing ledgers. Keep that entry due.
            await using var db=await database.Factory.OpenAsync(token);
            using var command=db.CreateCommand();command.CommandText="""
                UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Auction',
                    JSON_REMOVE(CAST(@auction AS JSON),'$.Listings[0].Status')) WHERE id=@id
                """;
            command.Parameters.AddWithValue("@auction",JsonSerializer.Serialize(auction));
            command.Parameters.AddWithValue("@id",characterId);
            Check.Equal(1,await command.ExecuteNonQueryAsync(token));
            await MySqlAuctionIndex.RebuildAsync(db,null,token);
        }
    }
    private static async Task SharedCrystals()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var policy=new LocalAuctionTests.Policy();store.BindAssetCarryPolicy(policy);store.BindAuctionPolicy(policy);
        var crystal=LocalPlayerTradeTests.Stack with {TemplateId=3037};
        var seller=await Create(store,"cloud:81","CrystalSeller",100000,0,new(crystal,12,new(0,0)),token);
        var buyer=await Create(store,"cloud:82","CrystalBuyer",100000,0,new(crystal,3,new(0,0)),token);
        var sellerRow=seller.Assets!.Items.Single();var buyerRow=buyer.Assets!.Items.Single();
        Check.Equal((ushort)367,sellerRow.Slot);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var first=LocalAuctionRules.List(seller.Account,seller.Assets,new(0,0,367,3037,8,100),policy,now);
        using(var abandoned=await store.PrepareAuctionAsync(seller.Account,seller.Assets,first,policy,token)){}
        Check.True(LocalItemRules.SameAssets(seller.Assets,await store.ReadAssetsAsync(seller.Account,token)));
        long revision=seller.Account.AssetRevision;
        seller=await WriteAuction(seller,first);
        Check.Equal(revision+1,seller.Account.AssetRevision);
        Check.True(LocalItemRules.Same(sellerRow with {Count=4},seller.Assets!.Items.Single()));
        ushort sellerId=seller.Account.Selected!.Id;
        var purchase=LocalAuctionRules.Purchase(buyer,seller,sellerId,first.ListingId,3,300,3037,0,policy,now);
        using(var write=await store.PrepareSocialTransferAsync(purchase,token))
        {write.Commit();buyer=write.ProposedSender;seller=write.ProposedRecipient;}
        buyer=await ClaimItem(buyer);
        Check.True(LocalItemRules.Same(buyerRow with {Count=6},(await store.ReadAssetsAsync(buyer.Account,token)).Items.Single()));
        seller=await WriteAuction(seller,LocalAuctionRules.Close(seller.Account,seller.Assets!,first.ListingId,false,policy,now));
        seller=await ClaimItem(seller);
        Check.True(LocalItemRules.Same(sellerRow with {Count=9},seller.Assets!.Items.Single()));
        var full=LocalAuctionRules.List(seller.Account,seller.Assets,new(0,0,367,3037,9,100),policy,now);
        seller=await WriteAuction(seller,full);Check.True(seller.Assets!.Items.IsEmpty);
        using(var expiry=await store.PrepareAuctionExpiryAsync(seller,sellerId,full.ListingId,policy,now+LocalAuctionRules.LifetimeSeconds,token))
        {expiry.Commit();seller=expiry.Proposed;}
        seller=await ClaimItem(seller);
        Check.True(LocalItemRules.Same(sellerRow with {Count=9},(await store.ReadAssetsAsync(seller.Account,token)).Items.Single()));

        async Task<LocalSocialParticipant> WriteAuction(LocalSocialParticipant owner,LocalAuctionPlan plan)
        {
            using var write=await store.PrepareAuctionAsync(owner.Account,owner.Assets!,plan,policy,token);
            write.Commit();return new(write.ProposedAccount,write.ProposedAssets);
        }
        async Task<LocalSocialParticipant> ClaimItem(LocalSocialParticipant owner)
        {
            long original=owner.Account.AssetRevision;
            var character=owner.Account.Selected!;
            var attachment=character.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Single(a=>!a.Claimed);
            var claim=LocalMailboxRules.ClaimIntoInventory(owner.Account,owner.Assets!,[attachment.ClaimId]);
            character=character with {Gameplay=character.Gameplay with {Mailbox=claim.Claim.Mailbox}};
            using var write=await store.PrepareGameplayChangeAsync(owner.Account,owner.Assets!,character,claim.Assets,token);
            write.Commit();Check.Equal(original+1,write.ProposedAccount.AssetRevision);
            return new(write.ProposedAccount,write.ProposedAssets);
        }
    }
    private static async Task Transactions()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);var policy=new LocalAuctionTests.Policy();store.BindAssetCarryPolicy(policy);store.BindAuctionPolicy(policy);
        var seller=await Create(store,"cloud:81","AuctionSeller",4000000,0,new(LocalPlayerTradeTests.Stack,10,new(0,0)),token);
        var buyer=await Create(store,"cloud:82","AuctionBuyer",100000,500,null,token);
        long sellerWalletRevision=seller.Account.AssetRevision;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Guid source=seller.Assets!.Items.Single().InstanceId;
        var list=LocalAuctionRules.List(seller.Account,seller.Assets,new(0,0,121,110,4,101),policy,now);
        using(var write=await store.PrepareAuctionAsync(seller.Account,seller.Assets,list,policy,token))
        {write.Commit();seller=new(write.ProposedAccount,write.ProposedAssets);}
        var catalog=await store.ReadAuctionListingsAsync(token);Check.Equal(1,catalog.Length);
        var escrow=seller.Account.Selected!.Gameplay.Auction.Listings.Single().Item!;
        Check.True(escrow.InstanceId!=source&&escrow.InstanceId!=Guid.Empty);
        Check.Equal(6U,seller.Assets!.Items.Single().Count);
        var purchase=LocalAuctionRules.Purchase(buyer,seller,seller.Account.Selected.Id,list.ListingId,3,303,110,0,policy,now);
        string baseline=await Facts();
        using(var abandoned=await store.PrepareSocialTransferAsync(purchase,token)){}
        Check.Equal(baseline,await Facts());
        Check.True((await store.ReadAuctionMarketAsync(110,0,token)).Sales.IsEmpty);
        await Sql("CREATE TRIGGER reject_auction_mail BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.account='cloud:81' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='auction mail rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareSocialTransferAsync(purchase,token);});
            Check.Equal(baseline,await Facts());
            Check.True((await store.ReadAuctionMarketAsync(110,0,token)).Sales.IsEmpty);
        }
        finally{await Sql("DROP TRIGGER reject_auction_mail");}
        using(var write=await store.PrepareSocialTransferAsync(purchase,token))
        {write.Commit();buyer=write.ProposedSender;seller=write.ProposedRecipient;}
        Check.Equal(99697L,buyer.Assets!.Gold);Check.Equal(288U,seller.Account.Selected!.Gameplay.Mailbox.Mails.Single().Gold);
        var received=buyer.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.True(received.InstanceId!=Guid.Empty&&received.InstanceId!=escrow.InstanceId);
        var committedHistory=await store.ReadAuctionMarketAsync(110,0,token);
        Check.Equal(1,committedHistory.Sales.Length);Check.Equal(3U,committedHistory.Sales.Single().Quantity);
        Check.Equal(101,LocalAuctionMarketRules.Average(committedHistory.Sales,110,0,now));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareSocialTransferAsync(purchase,token);});
        var goldList=LocalAuctionRules.List(seller.Account,seller.Assets!,new(1,0,0,2681725,2,50),policy,now);
        using(var write=await store.PrepareAuctionAsync(seller.Account,seller.Assets!,goldList,policy,token))
        {write.Commit();seller=new(write.ProposedAccount,write.ProposedAssets);}
        var secondGold=LocalAuctionRules.List(seller.Account,seller.Assets!,new(1,0,0,2681725,1,50),policy,now);
        using(var write=await store.PrepareAuctionAsync(seller.Account,seller.Assets!,secondGold,policy,token))
        {write.Commit();seller=new(write.ProposedAccount,write.ProposedAssets);}
        ushort sellerId=seller.Account.Selected!.Id;await store.ReleaseOwnerAsync(seller.Account.OwnerGuid,token);
        var found=await store.FindAuctionSellerAsync(sellerId,token);seller=await store.ReadSocialParticipantAsync(found!.Account,token);
        Check.True(seller.Assets is null&&seller.Account.OwnerGuid==Guid.Empty);
        var goldBuy=LocalAuctionRules.Purchase(buyer,seller,sellerId,goldList.ListingId,2,100,2681725,1,policy,now);
        baseline=await Facts();
        await Sql("CREATE TRIGGER reject_auction_cera BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF OLD.account='cloud:81' AND NEW.cera<>OLD.cera THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='auction account rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareSocialTransferAsync(goldBuy,token);});
            Check.Equal(baseline,await Facts());
        }
        finally{await Sql("DROP TRIGGER reject_auction_cera");}
        using(var write=await store.PrepareSocialTransferAsync(goldBuy,token))
        {write.Commit();buyer=write.ProposedSender;seller=write.ProposedRecipient;}
        Check.Equal(400L,buyer.Account.Cera);Check.Equal(95L,seller.Account.Cera);Check.Equal(sellerWalletRevision+1,seller.Account.AssetRevision);
        Check.True(seller.Assets is null);Check.Equal(2000000U,buyer.Account.Selected!.Gameplay.Mailbox.Mails.Last().Gold);
        Check.Equal(0U,seller.Account.Characters.Single(c=>c.Id==sellerId).Gameplay.Mailbox.Mails.Last().Gold);
        var beforeExpiry=seller;
        using(var expire=await store.PrepareAuctionExpiryAsync(seller,sellerId,list.ListingId,policy,now+LocalAuctionRules.LifetimeSeconds,token))
        {expire.Commit();seller=expire.Proposed;}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareAuctionExpiryAsync(
            beforeExpiry,sellerId,list.ListingId,policy,now+LocalAuctionRules.LifetimeSeconds,token);});
        var returned=seller.Account.Characters.Single(c=>c.Id==sellerId).Gameplay.Mailbox.Mails.Last().Attachments.Single().Asset;
        Check.Equal(escrow.InstanceId,returned.InstanceId);Check.Equal(1U,returned.Count);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),"cloud:81",token))
        {login.Commit();Check.Equal(95L,login.Proposed.Cera);Check.Equal(3,login.Proposed.Characters.Single().Gameplay.Mailbox.Mails.Length);seller=new(login.Proposed,null);}
        Check.Equal(1,(await store.ReadAuctionMarketAsync(110,0,token)).Sales.Length);
        Check.Equal(50,LocalAuctionMarketRules.Average((await store.ReadAuctionMarketAsync(2681725,1,token)).Sales,2681725,1,now));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareSocialTransferAsync(goldBuy,token);});
        using(var roster=await store.PrepareSaveAsync(seller.Account,seller.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,token))
        {roster.Commit();seller=new(roster.Proposed,null);}
        using(var create=await store.PrepareCreateAsync(seller.Account,"AuctionOther",new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),new string('A',64)),1,token))
        {create.Commit();seller=new(create.Proposed,null);}
        using(var select=await store.PrepareSaveAsync(seller.Account,seller.Account with {Phase=LocalEntryPhase.TownReady,Selected=seller.Account.Characters.Last()},false,token))
        {select.Commit();seller=new(select.Proposed,await store.ReadAssetsAsync(select.Proposed,token));}
        long unrelatedRevision=seller.Assets!.Revision;ushort unrelatedId=seller.Account.Selected!.Id;
        var otherBuy=LocalAuctionRules.Purchase(buyer,seller,sellerId,secondGold.ListingId,1,50,2681725,1,policy,now);
        using(var write=await store.PrepareSocialTransferAsync(otherBuy,token))
        {write.Commit();buyer=write.ProposedSender;seller=write.ProposedRecipient;}
        Check.Equal(unrelatedId,seller.Account.Selected!.Id);Check.Equal(unrelatedRevision,seller.Assets!.Revision);
        Check.Equal(143L,seller.Account.Cera);Check.Equal(143L,seller.Assets.Cera);Check.Equal(sellerWalletRevision+2,seller.Account.AssetRevision);
        Check.Equal(4,seller.Account.Characters.Single(c=>c.Id==sellerId).Gameplay.Mailbox.Mails.Length);
        Check.True(seller.Account.Selected.Gameplay.Mailbox.Mails.IsEmpty);

        async Task<string> Facts()=>JsonSerializer.Serialize(new {Buyer=await store.ReadSocialParticipantAsync(buyer.Account,token),Seller=await store.ReadSocialParticipantAsync(seller.Account,token)});
        async Task Sql(string sql)
        {await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);}
    }
    private static async Task<LocalSocialParticipant> Create(MySqlStateStore store,string identity,string name,long gold,long cera,LocalAssetGrant? seedItem,CancellationToken token)
    {
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),identity,token)){login.Commit();account=login.Proposed;}
            using(var roster=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){roster.Commit();account=roster.Proposed;}
            using(var create=await store.PrepareCreateAsync(account,name,new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),new string('A',64)),1,token)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);
            var next=LocalAssetsRules.PlanChange(account,assets,[],seedItem is null?[]:[seedItem],new(Gold:gold-assets.Gold,Cera:cera-assets.Cera));
            using var seed=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=10},next,token);
            seed.Commit();return new(seed.ProposedAccount,seed.ProposedAssets);
    }
}

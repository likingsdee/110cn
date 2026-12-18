using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalAuctionMySqlTests
{
    private sealed class SearchCatalog:ILocalAuctionCatalog
    {
        public bool Expanded;
        public void Prepare(IEnumerable<uint> ids){}
        public LocalAuctionSearchItem? ItemInfo(uint id)=>id switch
        {110 or 112=>new(2,10,13006),111=>new(3,20,13005),113=>new(2,30,32001),_=>null};
        public IEnumerable<KeyValuePair<uint,LocalAuctionSearchItem>> SearchItems()
            =>new uint[]{110,111,112,113}.Select(id=>new KeyValuePair<uint,LocalAuctionSearchItem>(id,ItemInfo(id)!))
                .Concat(Expanded?Enumerable.Range(100000,30000).Select(id=>new KeyValuePair<uint,LocalAuctionSearchItem>((uint)id,new(2,10,13006))):[]);
        public ImmutableHashSet<byte>? OptionIds(ushort key)=>key switch
        {1=>ImmutableHashSet.Create<byte>(5),2=>ImmutableHashSet.Create<byte>(9),3=>ImmutableHashSet.Create<byte>(5,8),_=>null};
        public long GoldAmount(uint id)=>id==2681725?1_000_000:0;
        public long GoldCarryLimit(byte level)=>int.MaxValue;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,new string('A',64),LocalMailAttachmentRule.Free);
    }

    private static async Task SearchPages()
    {
        var statements=new List<string>();
        using var observer=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
            ActivityStopped=activity=>
            {
                if(activity.OperationName=="Execute"&&(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) is string sql)
                    statements.Add(sql);
            }
        };
        ActivitySource.AddActivityListener(observer);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        store.BindAssetCarryPolicy(new SearchCatalog());var catalog=new SearchCatalog();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        for(int seller=0;seller<3;seller++)
        {
            var account=await Create(store,"cloud:"+(81+seller),"PageSeller"+seller,0,0,null,token);
            ushort id=account.Account.Selected!.Id;
            var listings=Enumerable.Range(1,70).Select(i=>SearchListing(id,i,now)).ToImmutableArray();
            var groups=listings.Where(l=>l.ItemId is 110 or 111 or 112).GroupBy(LocalAuctionPriceKey.From).Take(8).Select(g=>g.First())
                .Append(listings.Single(l=>l.Subtype==1)).ToArray();
            var sales=groups.SelectMany((listing,group)=>Enumerable.Range(1,20).Select(i=>new LocalAuctionSale(
                ((long)id<<32)|(uint)(100+group),i,checked((ushort)(id+10)),listing.ItemId,listing.Subtype,(uint)(1+i%3),
                50+i+id,0,i==1?now+1:now-i,listing.Item?.Attributes??new(0,0)))).ToImmutableArray();
            var history=Enumerable.Range(1001,100).Select(i=>SearchListing(id,i,now) with {Status=LocalAuctionStatus.Sold});
            await SeedSearchAuction(database,id,new(2000,listings.AddRange(history)){Market=new(sales,[])},token);
        }
        var all=await store.ReadAuctionBookAsync(null,token);
        Check.Equal(510,all.Listings.Length);
        Check.Equal(198,LocalAuctionQueryRules.Search(all.Listings,new(0,0),catalog.ItemInfo,now).Total);
        var queries=new LocalAuctionQuery[]
        {
            new(0,0),new(0,60),new(0,120),new(0,180),new(0,10000),new(0,int.MaxValue),
            new(0,0){ItemIds=[110]},new(0,0){ItemIds=[110,112,110]},new(0,60){ItemIds=[110,112]},
            new(0,0,13000),new(0,0,13006,2,10,10),new(0,0,32000),new(0,0,9999),
            new(0,0,MinimumUpgrade:1,MaximumUpgrade:1,MinimumForge:1,MaximumForge:1),
            new(0,0){OptionKeys=[1]},new(0,0){OptionKeys=[2]},new(0,0){OptionKeys=[1,2]},new(0,0){OptionKeys=[3]},
            new(0,0){OptionKeys=[0,30000]},new(0,0){ItemIds=[114]},
            new(1,0),new(1,0){ItemIds=[2681725]},new(1,0,9999,7,255,255,31,31,31,31)
        };
        foreach(var query in queries)
        {
            var expected=LocalAuctionQueryRules.Search(all.Listings,query,catalog.ItemInfo,now,catalog.OptionIds);
            var actual=await store.ReadAuctionPageAsync(LocalAuctionQueryRules.Prepare(query,catalog),now,token);
            Check.True(statements.Any(sql=>sql.Contains("FROM local_auction_active_index",StringComparison.Ordinal)),
                "Native page queries must read the persisted auction index instead of expanding every character JSON ledger");
            Check.Equal(expected.Total,actual.Total);
            Check.Equal(JsonSerializer.Serialize(expected.Listings),JsonSerializer.Serialize(actual.Listings));
            Check.True(actual.Listings.Length<=60);
            var keys=actual.Listings.Select(v=>LocalAuctionPriceKey.From(v.Listing)).Distinct().ToHashSet();
            Check.True(actual.Sales.All(s=>keys.Contains(LocalAuctionPriceKey.From(s))&&s.OccurredAt<=now));
            Check.True(actual.Sales.Length<=keys.Count*20);
            foreach(var key in keys)
                Check.Equal(LocalAuctionMarketRules.RecentAverage(all.Sales.Where(s=>LocalAuctionPriceKey.From(s)==key),now),
                    LocalAuctionMarketRules.RecentAverage(actual.Sales.Where(s=>LocalAuctionPriceKey.From(s)==key),now));
        }
        catalog.Expanded=true;
        var expanded=await store.ReadAuctionPageAsync(LocalAuctionQueryRules.Prepare(new(0,0,13006),catalog),now,token);
        Check.Equal(99,expanded.Total);Check.Equal(60,expanded.Listings.Length);catalog.Expanded=false;
        await using(var explainDb=await database.Factory.OpenAsync(token))
        {
            var first=LocalAuctionQueryRules.Search(all.Listings,new(0,0),catalog.ItemInfo,now,catalog.OptionIds);
            var parameters=new Dictionary<string,object>
            {
                ["@templates"]=JsonSerializer.Serialize(new uint[]{110,111,112,113}),["@template0"]=110,
                ["@subtype"]=0,["@now"]=now,["@minUpgrade"]=0,["@maxUpgrade"]=31,["@minForge"]=0,["@maxForge"]=31,
                ["@limit"]=60,["@offset"]=0,["@samples"]=20
            };
            var priceKeys=first.Listings.Select(v=>LocalAuctionPriceKey.From(v.Listing)).Distinct().ToArray();
            for(int i=0;i<priceKeys.Length;i++)
            {
                var key=priceKeys[i];parameters[$"@subtype{i}"]=key.Subtype;parameters[$"@item{i}"]=key.ItemId;
                parameters[$"@upgrade{i}"]=key.Reinforcement;parameters[$"@amp{i}"]=key.AmplificationType;parameters[$"@forge{i}"]=key.Forge;
            }
            async Task<string> Explain(string sql)
            {
                using var command=new MySqlConnector.MySqlCommand("EXPLAIN FORMAT=TREE "+sql,explainDb);
                foreach(string name in System.Text.RegularExpressions.Regex.Matches(sql,"@[a-zA-Z][a-zA-Z0-9_]*").Select(m=>m.Value).Distinct())
                    command.Parameters.AddWithValue(name,parameters[name]);
                return (string)(await command.ExecuteScalarAsync(token))!;
            }
            string ScanInput(string sql)
            {
                // MySQL can pre-evaluate the scalar count branch and omit its
                // shared CTE plan from TREE. Explain the exact captured scan
                // input as well, without changing any filter or join parameter.
                var input=System.Text.RegularExpressions.Regex.Match(sql,@"(?<source>FROM local_auction_active_index AS l[\s\S]*?)\)\s*SELECT totals\.total");
                Check.True(input.Success);return "SELECT l.listing_id,l.unit_price "+input.Groups["source"].Value;
            }
            string activeSql=statements.First(sql=>sql.StartsWith("WITH search_matches AS (",StringComparison.Ordinal)&&sql.Contains("auction_active_price",StringComparison.Ordinal));
            string templateSql=statements.First(sql=>sql.StartsWith("WITH search_matches AS (",StringComparison.Ordinal)&&sql.Contains("auction_active_template",StringComparison.Ordinal));
            string complete=await Explain(activeSql);
            string active=await Explain(ScanInput(activeSql));
            string template=await Explain(ScanInput(templateSql));
            string samples=await Explain(statements.First(sql=>sql.Contains("FROM local_auction_sale_index",StringComparison.Ordinal)&&sql.Contains("ORDER BY occurred_at DESC",StringComparison.Ordinal)));
            string evidence=Path.Combine(Program.Work,"auction-index-explain.txt");
            await File.WriteAllTextAsync(evidence,complete+"\n\n"+active+"\n\n"+template+"\n\n"+samples,token);
            Check.True(active.Contains("Covering index",StringComparison.Ordinal)&&active.Contains("auction_active_price",StringComparison.Ordinal),active);
            Check.True(template.Contains("auction_active_template",StringComparison.Ordinal)&&System.Text.RegularExpressions.Regex.IsMatch(template,@"item_id\s*=\s*110"),template);
            Check.True(samples.Contains("auction_sale_price",StringComparison.Ordinal)&&samples.Contains("Limit: 20 row(s)",StringComparison.Ordinal)&&!samples.Contains("Sort",StringComparison.Ordinal),samples);
            Console.WriteLine("Auction covering/template index and per-group limit20 EXPLAIN: "+evidence);
        }
        // Same fixture and complete read/filter/average work on each side. Timings
        // are evidence for this fixture, never a machine-independent pass limit.
        var baseline=new LocalAuctionQuery(0,0,13006);var plan=LocalAuctionQueryRules.Prepare(baseline,catalog);
        long start=GC.GetTotalAllocatedBytes(true);var timer=Stopwatch.StartNew();
        for(int i=0;i<3;i++)
        {
            var book=await store.ReadAuctionBookAsync(null,token);
            var page=LocalAuctionQueryRules.Search(book.Listings,baseline,catalog.ItemInfo,now,catalog.OptionIds);
            foreach(var key in page.Listings.Select(v=>LocalAuctionPriceKey.From(v.Listing)).Distinct())
                _=LocalAuctionMarketRules.RecentAverage(book.Sales.Where(s=>LocalAuctionPriceKey.From(s)==key),now);
        }
        long oldBytes=GC.GetTotalAllocatedBytes(true)-start;double oldMs=timer.Elapsed.TotalMilliseconds;
        start=GC.GetTotalAllocatedBytes(true);timer.Restart();
        for(int i=0;i<3;i++)
        {
            var page=await store.ReadAuctionPageAsync(plan,now,token);
            foreach(var group in page.Sales.GroupBy(LocalAuctionPriceKey.From))_=LocalAuctionMarketRules.RecentAverage(group,now);
        }
        Console.WriteLine($"Auction search same fixture / 3 reads: old {oldMs:F1} ms {oldBytes} allocated bytes; paged {timer.Elapsed.TotalMilliseconds:F1} ms {GC.GetTotalAllocatedBytes(true)-start} allocated bytes; market {all.Listings.Length} listings {all.Sales.Length} samples.");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(()=>store.ReadAuctionPageAsync(plan,now,cancelled.Token));
    }

    private static async Task SearchSnapshot()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        var catalog=new SearchCatalog();store.BindAssetCarryPolicy(catalog);
        var seller=await Create(store,"cloud:81","SnapshotSeller",0,0,null,token);ushort id=seller.Account.Selected!.Id;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var listing=SearchListing(id,2,now);
        var state=new LocalAuctionState(1000,[listing]);await SeedSearchAuction(database,id,state,token);
        var sale=new LocalAuctionSale(listing.Id,0,checked((ushort)(id+1)),listing.ItemId,0,1,999,0,now,listing.Item!.Attributes);
        var changed=state with {Listings=[listing with {Status=LocalAuctionStatus.Sold}],Market=new([sale],[])};
        await using var mutation=await database.Factory.OpenAsync(token);await using var mutationTx=await mutation.BeginTransactionAsync(token);
        using var update=mutation.CreateCommand();update.Transaction=mutationTx;
        update.CommandText="UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Auction',CAST(@auction AS JSON)) WHERE id=@id";
        update.Parameters.AddWithValue("@auction",JsonSerializer.Serialize(changed));update.Parameters.AddWithValue("@id",id);
        int fired=0;
        using var scope=new Activity("AuctionSnapshot").SetIdFormat(ActivityIdFormat.W3C).Start();var trace=scope.TraceId;
        using var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> options)=>options.TraceId==trace?ActivitySamplingResult.AllData:ActivitySamplingResult.None,
            ActivityStopped=activity=>
            {
                if(activity.TraceId!=trace||activity.OperationName!="Execute")return;
                var sql=(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string;
                if(sql?.StartsWith("WITH search_matches AS (",StringComparison.Ordinal)==true
                    &&Interlocked.CompareExchange(ref fired,1,0)==0)
                {
                    Check.Equal(1,update.ExecuteNonQueryAsync(token).GetAwaiter().GetResult());
                    MySqlAuctionIndex.RebuildAsync(mutation,mutationTx,token).GetAwaiter().GetResult();
                    mutationTx.CommitAsync(token).GetAwaiter().GetResult();
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        var plan=LocalAuctionQueryRules.Prepare(new(0,0),catalog);var page=await store.ReadAuctionPageAsync(plan,now,token);
        Check.Equal(1,fired);Check.Equal(1,page.Total);Check.Equal(listing.Id,page.Listings.Single().Listing.Id);Check.True(page.Sales.IsEmpty);
        var current=await store.ReadAuctionPageAsync(plan,now,token);Check.Equal(0,current.Total);Check.True(current.Listings.IsEmpty);
    }

    private static LocalAuctionListing SearchListing(ushort seller,int index,long now)
    {
        uint itemId=index==70?114:(uint)(110+index%4);
        var template=new LocalItemTemplate(itemId,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true};
        var attributes=new LocalItemAttributes(1234,80,(byte)(index%3),(byte)(index%2));var raw=new byte[119];
        raw[10]=attributes.Reinforcement;raw[87]=attributes.Forge;raw[71]=1;raw[72]=5;raw[82]=255;
        if(index%4==0){raw[82]=0;raw[84]=9;}
        if(index%7==0){raw[71]=2;raw[72]=0;raw[73]=5;raw[74]=9;raw[82]=1;raw[83]=1;raw[84]=8;}
        if(index%5==0){attributes=attributes with {AmplificationType=0x81,AmplificationValue=10,InitialAmplification=true};raw[19]=0x80;}
        if(index==1)
        {
            Array.Clear(raw);attributes=new(1234,80){MagicSeal=new(new(9,50,50),new(5,50,50),null,7,1,template.ResourceHash)};
        }
        var item=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,attributes,raw.ToImmutableArray(),[]);
        return new(((long)seller<<32)|(uint)index,index==69?(byte)1:(byte)0,index==69?null:item,
            index==69?2681725:itemId,1,100+index%7*10,index==69?1_000_000:0,now-100,index==68?now:now+1000,
            index==67?LocalAuctionStatus.Sold:LocalAuctionStatus.Active);
    }

    private static async Task SeedSearchAuction(MySqlTestDatabase database,ushort id,LocalAuctionState state,CancellationToken token)
    {
        LocalAuctionRules.Validate(state,id);
        await using var db=await database.Factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(token);
        using var command=db.CreateCommand();command.Transaction=tx;
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Auction',CAST(@auction AS JSON)) WHERE id=@id";
        var json=JsonSerializer.SerializeToNode(state)!;
        // Existing JSON readers accept omitted zero enum/revision fields. Keep
        // those historical defaults in SQL, not only freshly serialized rows.
        if(state.Listings.Length>0&&state.Listings[0].Subtype==0)
        {
            var first=json["Listings"]![0]!.AsObject();first.Remove("Subtype");first.Remove("Status");first.Remove("Revision");
        }
        if(state.Market.Sales.Length>1)
        {
            var sample=json["Market"]!["Sales"]![1]!.AsObject();sample.Remove("Subtype");sample.Remove("ListingRevision");
        }
        command.Parameters.AddWithValue("@auction",json.ToJsonString());command.Parameters.AddWithValue("@id",id);
        Check.Equal(1,await command.ExecuteNonQueryAsync(token));
        await MySqlAuctionIndex.RebuildAsync(db,tx,token);await tx.CommitAsync(token);
    }
}

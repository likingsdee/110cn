using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class BurstGoldDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>[GoldReward];
    }
    private static Task PickupBurst()=>PickupBurst(0);
    private static Task PickupBurstSegmentedHistory()=>PickupBurst(453);
    private static async Task PickupBurst(int appendCount)
    {
        const int count=40,historyCount=3349;
        await using var f=await Fixture.Create(count,dropCatalog:new BurstGoldDrops());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"PICKBURST",2);
        var history=Enumerable.Range(0,historyCount).ToDictionary(i=>$"synthetic-history:{i}",
            i=>new LocalRewardReceipt($"synthetic-history:{i}",new string('I',1200),new string('R',650),1));
        byte[][]? originalSegments=null;int historyBytes;
        if(appendCount>0)
        {
            originalSegments=await SeedSegmentedPickupHistory(f,id,history,appendCount);
            historyBytes=2+originalSegments.Sum(segment=>segment.Length);
        }
        else
        {
            byte[] original=JsonSerializer.SerializeToUtf8Bytes(history);historyBytes=original.Length;
            await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
            await ReceiptHistoryTestData.ReplaceAsync(db,id,original);
        }
        await SeedBurstProfile(f,id);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        for(int i=0;i<count;i++)await LocalEntryTests.Send(socket,39,Death((ushort)(402+i),id),(ushort)(100+i));
        for(int i=0;i<count;i++)
        {await LocalEntryTests.ReadExpected(socket,0,38,(ushort)(100+i));await LocalEntryTests.ReadExpected(socket,0,37,(ushort)(100+i));}
        Check.Equal(count,f.Run.GroundDrops.Count);
        using var diagnostics=new BurstWindowDiagnostics(appendCount>0?"pickup40-rich-453segments":"pickup40-rich");
        long pickupRevision=f.Character.Revision;
        long allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();var latency=new List<double>();
        for(int i=0;i<count;i++)
        {
            byte[] body=new byte[20];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,((uint)(402+i)<<16)|1);
            await LocalEntryTests.Send(socket,43,body,(ushort)(200+i));
        }
        for(int i=0;i<count;i++)
        {
            ushort sequence=(ushort)(200+i);
            await ReadPacedPickup(socket,id,sequence,(ushort)(402+i),(uint)(17*(i+1)));
            latency.Add(elapsed.Elapsed.TotalMilliseconds);
        }
        diagnostics.Stop();
        allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        long pickupTransactions=f.Character.Revision-pickupRevision;
        Console.WriteLine($"PICKUP_BURST count={count} transactions={pickupTransactions} history={historyCount} historyBytes={historyBytes} historyAppends={appendCount} quests=2905 assets=70 totalMs={latency[^1]:F1} p50Ms={latency[19]:F1} p95Ms={latency[37]:F1} allocatedBytes={allocated} logging=JSONL synthetic=True");
        diagnostics.Report();
        await Barrier(socket,300);Check.Equal(0,f.Run.GroundDrops.Count);Check.Equal(680L,f.Assets.Gold);
        Check.True(pickupTransactions>0&&pickupTransactions<count,"Already buffered consecutive pickups must share durable transactions");
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var assets=await cold.ReadAssetsAsync(account,f.Token);
        Check.Equal(680L,assets.Gold);Check.Equal(historyCount+count*2,assets.Receipts.Count);Check.Equal(70,assets.Items.Length);
        if(originalSegments is not null)
        {
            Check.Equal(count,f.Run.DeadActors.Count);Check.Equal(400UL,account.Selected!.Gameplay.Progression.Experience);
            Check.Equal(2905,account.Selected.Gameplay.Quests.Cleared.Count);
            foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,assets.Receipts[pair.Key]));
            Check.True(LocalItemRules.SameAssets(f.Assets,assets));
            // Every death commits one block; each pickup batch commits one block
            // containing all of its per-object receipts. The cold receipt count
            // above still requires every individual event to survive.
            await AssertSegmentedPickupHistory(f,id,originalSegments,checked(count+(int)pickupTransactions));
        }
    }

    private static async Task MotionBurst()
    {
        const int count=40;
        await using var f=await Fixture.Create(1);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"MOTIONBURST",2);
        await SeedBurstProfile(f,id);await SelectTown(f,socket,id,3);
        using var diagnostics=new BurstWindowDiagnostics("motion40-rich");
        long revision=f.Character.Revision,allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();
        for(int i=0;i<count;i++)await LocalEntryTests.Send(socket,35,LocalEntryTests.Position((ushort)(500+i),250),(ushort)(100+i));
        await Barrier(socket,200);
        double total=elapsed.Elapsed.TotalMilliseconds;diagnostics.Stop();allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        Console.WriteLine($"MOTION_BURST count={count} quests=2905 assets=70 totalMs={total:F1} allocatedBytes={allocated} logging=JSONL synthetic=True");
        diagnostics.Report();
        Check.Equal((ushort)539,f.Character.X);Check.Equal((ushort)250,f.Character.Y);Check.Equal(revision+count,f.Character.Revision);
        var cold=await f.ColdStoreAsync();var stored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.Equal(f.Character.X,stored.Selected!.X);Check.Equal(f.Character.Y,stored.Selected.Y);
        Check.Equal(2905,stored.Selected.Gameplay.Quests.Cleared.Count);Check.Equal(70,(await cold.ReadAssetsAsync(stored,f.Token)).Items.Length);
    }
    private static Task DeathBurst()=>DeathBurst(1600,1100,700);
    private static Task DeathBurstLargeHistory()=>DeathBurst(2458,1500,700);
    private static Task DeathBurstRichProfile()=>DeathBurst(3349,1200,650,true);
    private static async Task DeathBurst(int historyCount,int inputLength,int resultLength,bool richProfile=false)
    {
        const int count=40;
        await using var f=await Fixture.Create(count);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BURST",2);
        var history=Enumerable.Range(0,historyCount).ToImmutableDictionary(i=>$"synthetic-history:{i}",
            i=>new LocalRewardReceipt($"synthetic-history:{i}",new string('I',inputLength),new string('R',resultLength),1));
        byte[] historyJson=JsonSerializer.SerializeToUtf8Bytes(history);
        await using(var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true))
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=@history WHERE character_id=@id";
            sql.Parameters.AddWithValue("@history",historyJson);sql.Parameters.AddWithValue("@id",id);
            Check.Equal(1,await sql.ExecuteNonQueryAsync(f.Token));
        }
        if(richProfile)await SeedBurstProfile(f,id);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        using var diagnostics=richProfile?new BurstWindowDiagnostics("death40-rich"):null;
        long allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();
        // Open-loop burst: send all deaths before awaiting any reply, retaining queue delay.
        for(int i=0;i<count;i++)await LocalEntryTests.Send(socket,39,Death((ushort)(402+i),id),(ushort)(100+i));
        var latencies=new List<double>();
        for(int i=0;i<count;i++)
        {
            var death=await LocalEntryTests.ReadExpected(socket,0,38,(ushort)(100+i));
            Check.Equal((ushort)(402+i),System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.Body));
            await LocalEntryTests.ReadExpected(socket,0,37,(ushort)(100+i));latencies.Add(elapsed.Elapsed.TotalMilliseconds);
        }
        double total=elapsed.Elapsed.TotalMilliseconds;diagnostics?.Stop();allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        await Barrier(socket,200);
        Console.WriteLine($"DEATH_BURST count={count} history={historyCount} historyBytes={historyJson.Length} totalMs={total:F1} p50Ms={latencies[19]:F1} p95Ms={latencies[37]:F1} maxMs={latencies[^1]:F1} allocatedBytes={allocated} logging=JSONL synthetic=True");
        diagnostics?.Report();
        Check.Equal(count,f.Run.DeadActors.Count);Check.Equal(historyCount+count,f.Assets.Receipts.Count);
        Check.Equal(400UL,(ulong)f.Character.Gameplay.Progression.Experience);Check.Equal(count,f.Drops.Calls);
        var reopened=await f.ColdStoreAsync();
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var assets=await reopened.ReadAssetsAsync(durable,f.Token);
        Check.Equal(historyCount+count,assets.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,assets.Receipts[pair.Key]));
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        if(richProfile)
        {Check.Equal(70,assets.Items.Length);Check.Equal(2905,durable.Selected!.Gameplay.Quests.Cleared.Count);}
    }
    private static async Task SeedBurstProfile(Fixture f,ushort id)
    {
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
        await using var transaction=await db.BeginTransactionAsync(f.Token);
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=@id";query.Parameters.AddWithValue("@id",id);
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((byte[])(await query.ExecuteScalarAsync(f.Token))!)!;
        profile=profile with {Quests=profile.Quests with {Cleared=Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1)}};
        query.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile,personal_capacity_100=152 WHERE id=@id";
        query.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(profile));Check.Equal(1,await query.ExecuteNonQueryAsync(f.Token));
        for(int i=0;i<70;i++)
        {
            var template=new LocalItemTemplate((uint)(1000+i),LocalItemKind.Stackable,57,104,ushort.MaxValue,9999,0,1,1,new string('A',64));
            byte[] raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw,template.TemplateId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4),1);
            await InsertFixtureItem(db,transaction,id,template,2,i,raw,f.Token);
        }
        await transaction.CommitAsync(f.Token);
    }

    // These independent fixture rows are loaded before the character is selected.
    private static async Task InsertFixtureItem(MySqlConnection db,MySqlTransaction transaction,ushort id,
        LocalItemTemplate template,byte location,int slot,byte[] raw,CancellationToken token)
    {
        var uid=Guid.NewGuid();
        using var insert=db.CreateCommand();insert.Transaction=transaction;
        insert.CommandText="INSERT INTO local_asset_uid_registry(uid) VALUES (@registryUid)";
        insert.Parameters.AddWithValue("@registryUid",uid.ToByteArray(bigEndian:true));
        Check.Equal(1,await insert.ExecuteNonQueryAsync(token));
        insert.CommandText="""
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES('local',@id,@uid,@template,1,@location,@slot,@attributes,@raw,X'')
            """;
        insert.Parameters.AddWithValue("@id",id);insert.Parameters.AddWithValue("@uid",uid.ToString("N"));
        insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(template));
        insert.Parameters.AddWithValue("@location",location);insert.Parameters.AddWithValue("@slot",slot);
        insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(0,0)));
        insert.Parameters.AddWithValue("@raw",raw);Check.Equal(1,await insert.ExecuteNonQueryAsync(token));
    }

}

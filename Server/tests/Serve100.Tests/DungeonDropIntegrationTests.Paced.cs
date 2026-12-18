using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class PacedDropRequest(ushort opcode,ushort sequence,ushort actor,double plannedMs,byte[] body)
    {
        public ushort Opcode {get;}=opcode;
        public ushort Sequence {get;}=sequence;
        public ushort Actor {get;}=actor;
        public double PlannedMs {get;}=plannedMs;
        public byte[] Body {get;}=body;
        public int Started,Completed,Packets;
        public double SentMs,ReplyMs;
    }

    private sealed class PacedItemDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public System.Collections.Immutable.ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>[ItemReward];
    }
    private static Task MixedPacedDrops()=>MixedPacedDrops(false);
    private static async Task MixedPacedDrops(bool items,bool richProfile=false)
    {
        const int count=24,intervalMs=50;
        int historyCount=richProfile?0:3349,appendCount=richProfile?4929:240;
        int warmup=Environment.GetEnvironmentVariable("S9A1_TEST_PACED_WARMUP")=="1"?8:0;
        var history=Enumerable.Range(0,historyCount).ToDictionary(i=>$"synthetic-paced-base:{i}",
            i=>new LocalRewardReceipt($"synthetic-paced-base:{i}",new string('I',1200),new string('R',650),1));
        byte[] original=JsonSerializer.SerializeToUtf8Bytes(history);
        Check.True(richProfile?original.Length==2:original.Length is >5*1024*1024 and <7*1024*1024);
        var appends=Enumerable.Range(1,appendCount).Select(i=>new LocalRewardReceipt($"synthetic-paced-append:{i}",
            richProfile?new string('I',1200):"input",richProfile?new string('R',4500):"result",1)).ToArray();
        foreach(var receipt in appends)history.Add(receipt.Key,receipt);

        // Separate schemas/stores exercise two independent owners concurrently;
        // this deliberately makes no claim about same-schema owner lock contention.
        ILocalDungeonDropCatalog catalog=items?new PacedItemDrops():new BurstGoldDrops();
        await using var first=await Fixture.Create(count+warmup,dropCatalog:catalog);
        await using var second=await Fixture.Create(count+warmup,dropCatalog:catalog);
        using var firstSocket=await first.Open();using var secondSocket=await second.Open();
        await LocalEntryTests.List(firstSocket);ushort firstId=await LocalEntryTests.Create(firstSocket,"PACEDONE",2);
        await LocalEntryTests.List(secondSocket);ushort secondId=await LocalEntryTests.Create(secondSocket,"PACEDTWO",2);
        int historyBytes=await SeedPacedHistory(first,firstId,original,appends);
        Check.Equal(historyBytes,await SeedPacedHistory(second,secondId,original,appends));
        if(richProfile){await SeedPacedRichProfile(first,firstId);await SeedPacedRichProfile(second,secondId);}
        await SelectTown(first,firstSocket,firstId,3);await Enter(first,firstSocket,firstId,6);
        await SelectTown(second,secondSocket,secondId,3);await Enter(second,secondSocket,secondId,6);
        var preserved=new[]{first,second}.Select(f=>JsonSerializer.SerializeToUtf8Bytes(new
            {f.Character.Gameplay.Mailbox,f.Character.Gameplay.SpecialAssets})).ToArray();
        Check.True(first.Account.OwnerGuid!=second.Account.OwnerGuid);
        Check.True(first.Database.Schema!=second.Database.Schema);
        await WarmPickup(firstSocket,firstId);await WarmPickup(secondSocket,secondId);
        var requests=new[]{PacedDropRequests(firstId,count,intervalMs,warmup),PacedDropRequests(secondId,count,intervalMs,warmup)};

        using(var phase=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(phase.Token,first.Token,second.Token))
        // Existing wire helpers have their own read deadline. Closing both test
        // sockets also interrupts their actual Receive/Send on phase cancellation.
        using(var closeFirst=cancellation.Token.Register(firstSocket.Dispose))
        using(var closeSecond=cancellation.Token.Register(secondSocket.Dispose))
        {
            var errors=new ConcurrentQueue<Exception>();
            long allocatedBefore=GC.GetTotalAllocatedBytes(true);TimeSpan pauseBefore=GC.GetTotalPauseDuration();
            var clock=Stopwatch.StartNew();
            async Task Observe(Task operation)
            {
                try{await operation;}
                catch(Exception error){errors.Enqueue(error);cancellation.Cancel();}
            }
            // Readers run throughout the fixed schedule. Neither sender waits
            // for a death reply before sending its already planned pickup.
            Task[] readers=[Observe(ReadPacedDrops(firstSocket,firstId,requests[0],clock,items)),
                Observe(ReadPacedDrops(secondSocket,secondId,requests[1],clock,items))];
            Task[] senders=[Observe(SendPacedDrops(firstSocket,requests[0],clock,cancellation.Token)),
                Observe(SendPacedDrops(secondSocket,requests[1],clock,cancellation.Token))];
            await Task.WhenAll(senders);
            double stoppedMs=clock.Elapsed.TotalMilliseconds;
            int stopDebt=requests.Sum(owner=>owner.Count(r=>Volatile.Read(ref r.Started)!=0&&Volatile.Read(ref r.Completed)==0));
            await Task.WhenAll(readers);
            double drainedMs=clock.Elapsed.TotalMilliseconds;
            int sent=requests.Sum(owner=>owner.Count(r=>r.Started!=0)),completed=requests.Sum(owner=>owner.Count(r=>r.Completed!=0));
            int packets=requests.Sum(owner=>owner.Sum(r=>r.Packets));
            int expectedPackets=count*10;
            Console.WriteLine($"MIXED_PACED_COST allocatedBytes={GC.GetTotalAllocatedBytes(true)-allocatedBefore} gcPauseMs={(GC.GetTotalPauseDuration()-pauseBefore).TotalMilliseconds:F3}");
            Console.WriteLine($"PICKUP_MEASUREMENT fullTransaction={Environment.GetEnvironmentVariable("S9A1_TEST_FULL_PICKUP")=="1"} warmupPairsPerOwner={warmup} richProfile={richProfile}");
            Console.WriteLine($"MIXED_PACED reward={(items?"item":"gold")} owners=2 ownerIsolation=separateSchemaAndStore intervalMs={intervalMs} requestsPerSecondPerOwner={1000/intervalMs} planned={count*4} sent={sent} completed={completed} packets={packets} expectedPackets={expectedPackets} historyBytesPerOwner={historyBytes} historyAppendsPerOwner={appendCount} stopInputMs={stoppedMs:F1} stopDebt={stopDebt} unsent={count*4-sent} finalDebt={sent-completed} failedTasks={errors.Count} canceled={cancellation.IsCancellationRequested} drainMs={drainedMs-stoppedMs:F1} latencyPopulation=completeRepliesOnly excludedUnfinished={count*4-completed} logging=JSONL synthetic=True");
            for(int owner=0;owner<requests.Length;owner++)ReportPacedLatency(owner+1,requests[owner],drainedMs);
            if(Environment.GetEnvironmentVariable("S9A1_TEST_PACED_SAMPLES")=="1")
                Console.WriteLine("MIXED_PACED_SAMPLES "+JsonSerializer.Serialize(requests.Select(owner=>owner.Select(r=>new
                    {r.Opcode,r.Sequence,r.PlannedMs,r.SentMs,r.ReplyMs,r.Completed}))));
            if(!errors.IsEmpty)throw new AggregateException("Fixed-rate mixed TCP workload failed; unfinished requests remain in the counters above.",errors);
            Check.Equal(count*4,sent);Check.Equal(sent,completed);Check.Equal(expectedPackets,packets);
        }

        await AssertPacedDurable(first,firstSocket,firstId,count+warmup,appendCount,original,history,items);
        await AssertPacedDurable(second,secondSocket,secondId,count+warmup,appendCount,original,history,items);
        if(richProfile)
            foreach(var (fixture,index) in new[]{first,second}.Select((fixture,index)=>(fixture,index)))
            {
                Check.Equal(80,fixture.Character.Gameplay.SpecialAssets.Items.Length);
                Check.Equal(20,fixture.Character.Gameplay.Mailbox.Mails.Length);
                Check.Equal(2905,fixture.Character.Gameplay.Quests.Cleared.Count);
                Check.Bytes(preserved[index],JsonSerializer.SerializeToUtf8Bytes(new
                    {fixture.Character.Gameplay.Mailbox,fixture.Character.Gameplay.SpecialAssets}));
            }

        async Task WarmPickup(Socket socket,ushort id)
        {
            for(int i=0;i<warmup;i++)
            {
                ushort actor=(ushort)(402+i),sequence=(ushort)(20+2*i);
                await Kill(socket,Death(actor,id),sequence,(ulong)(10*(i+1)));
                byte[] body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,((uint)actor<<16)|1);
                await LocalEntryTests.Send(socket,43,body,(ushort)(sequence+1));
                if(items)await ReadPacedItemPickup(socket,id,(ushort)(sequence+1),actor,i+1);
                else await ReadPacedPickup(socket,id,(ushort)(sequence+1),actor,(uint)(17*(i+1)));
            }
        }
    }

    private static PacedDropRequest[] PacedDropRequests(ushort id,int count,int intervalMs,int offset=0)
    {
        var requests=new List<PacedDropRequest>();
        for(int i=0;i<count;i++)
        {
            ushort actor=(ushort)(402+i+offset),sequence=(ushort)(100+2*i);
            byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,((uint)actor<<16)|1);
            requests.Add(new(39,sequence,actor,intervalMs*(2*i+1),Death(actor,id)));
            requests.Add(new(43,(ushort)(sequence+1),actor,intervalMs*(2*i+2),pickup));
        }
        return requests.ToArray();
    }

    private static async Task SendPacedDrops(Socket socket,PacedDropRequest[] requests,Stopwatch clock,CancellationToken token)
    {
        foreach(var request in requests)
        {
            double remaining=request.PlannedMs-clock.Elapsed.TotalMilliseconds;
            if(remaining>0)await Task.Delay(TimeSpan.FromMilliseconds(remaining),token);
            token.ThrowIfCancellationRequested();
            request.SentMs=clock.Elapsed.TotalMilliseconds;
            Volatile.Write(ref request.Started,1);
            await LocalEntryTests.Send(socket,request.Opcode,request.Body,request.Sequence);
        }
    }

    private static async Task ReadPacedDrops(Socket socket,ushort id,PacedDropRequest[] requests,Stopwatch clock,bool items)
    {
        foreach(var request in requests)
        {
            int index=request.Actor-402;
            if(request.Opcode==39)
            {
                byte[] ground=(await LocalEntryTests.ReadExpected(socket,0,38,request.Sequence)).Body;request.Packets++;
                AssertGroundNotice(ground,request.Actor,id,((uint)request.Actor<<16)|1,(ushort)(index+1),items?ItemReward:GoldReward);
                byte[] experience=(await LocalEntryTests.ReadExpected(socket,0,37,request.Sequence)).Body;request.Packets++;
                Check.Equal(91,experience.Length);Check.Equal((ulong)(10*(index+1)),BinaryPrimitives.ReadUInt64LittleEndian(experience.AsSpan(1)));
            }
            else if(items)await ReadPacedItemPickup(socket,id,request.Sequence,request.Actor,index+1,request);
            else await ReadPacedPickup(socket,id,request.Sequence,request.Actor,(uint)(17*(index+1)),request);
            request.ReplyMs=clock.Elapsed.TotalMilliseconds;
            Check.Equal(1,Volatile.Read(ref request.Started));Volatile.Write(ref request.Completed,1);
        }
    }

    private static async Task ReadPacedItemPickup(Socket socket,ushort id,ushort sequence,ushort actor,int count,
        PacedDropRequest? request=null,bool replay=false)
    {
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);if(request is not null)request.Packets++;
        ushort slot=(ushort)(9+actor-402);
        if(!replay)
        {
            byte[] expected=new byte[19];BinaryPrimitives.WriteUInt32LittleEndian(expected,((uint)actor<<16)|1);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(16),slot);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,sequence)).Body);if(request is not null)request.Packets++;
        }
        byte[] update=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;if(request is not null)request.Packets++;
        byte[] expectedUpdate=new byte[156];expectedUpdate[1]=1;Core(slot,120,345678901,45).CopyTo(expectedUpdate,3);Check.Bytes(expectedUpdate,update);
        if(!replay)return;
        byte[] bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;if(request is not null)request.Packets++;
        Check.Equal(5+(count+2)*153,bag.Length);Check.Equal((ushort)(count+2),BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        Check.Bytes(Core(0,0,0,0),bag.AsSpan(5,119).ToArray());Check.Bytes(Core(1,1,10,0),bag.AsSpan(158,119).ToArray());
        for(int i=0;i<count;i++)Check.Bytes(Core((ushort)(9+i),120,345678901,45),bag.AsSpan(311+i*153,119).ToArray());
    }

    private static async Task ReadPacedPickup(Socket socket,ushort id,ushort sequence,ushort actor,uint balance,
        PacedDropRequest? request=null,bool replay=false)
    {
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,sequence)).Body);if(request is not null)request.Packets++;
        if(!replay)
        {
            byte[] notice=(await LocalEntryTests.ReadExpected(socket,0,39,sequence)).Body;if(request is not null)request.Packets++;
            byte[] expected=new byte[55];BinaryPrimitives.WriteUInt32LittleEndian(expected,((uint)actor<<16)|1);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);expected[6]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(7),17);expected[11]=1;Check.Bytes(expected,notice);
        }
        byte[] update=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;if(request is not null)request.Packets++;
        byte[] expectedUpdate=new byte[156];expectedUpdate[1]=1;Core(0,0,balance,0).CopyTo(expectedUpdate,3);Check.Bytes(expectedUpdate,update);
        if(replay)
        {
            byte[] bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;if(request is not null)request.Packets++;
            AssertBag(bag,balance,false);
        }
    }

    private static void ReportPacedLatency(int owner,PacedDropRequest[] requests,double stoppedMs)
    {
        foreach(ushort opcode in new ushort[]{39,43})
        {
            var all=requests.Where(r=>r.Opcode==opcode).ToArray();var complete=all.Where(r=>r.Completed!=0).ToArray();
            string Summary(IEnumerable<double> values)
            {
                double[] sorted=values.Order().ToArray();
                return sorted.Length==0?"p50=NA,p95=NA,max=NA":$"p50={sorted[(int)Math.Ceiling(sorted.Length*.50)-1]:F1},p95={sorted[(int)Math.Ceiling(sorted.Length*.95)-1]:F1},max={sorted[^1]:F1}";
            }
            double oldestUnfinished=all.Where(r=>r.Completed==0).Select(r=>Math.Max(0,stoppedMs-r.PlannedMs)).DefaultIfEmpty(0).Max();
            Console.WriteLine($"MIXED_PACED_LATENCY owner={owner} operation={(opcode==39?"death":"pickup")} planned={all.Length} sent={all.Count(r=>r.Started!=0)} completed={complete.Length} excludedUnfinished={all.Length-complete.Length} scheduledToFullReplyMs=[{Summary(complete.Select(r=>r.ReplyMs-r.PlannedMs))}] sentToFullReplyMs=[{Summary(complete.Select(r=>r.ReplyMs-r.SentMs))}] sendLagMs=[{Summary(all.Where(r=>r.Started!=0).Select(r=>r.SentMs-r.PlannedMs))}] oldestUnfinishedScheduledAgeMs={oldestUnfinished:F1}");
        }
    }

    private static async Task<int> SeedPacedHistory(Fixture f,ushort id,byte[] original,LocalRewardReceipt[] appends)
    {
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
        await using var transaction=await db.BeginTransactionAsync(f.Token);
        using var sql=db.CreateCommand();sql.Transaction=transaction;sql.Parameters.AddWithValue("@id",id);
        sql.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=@id";await sql.ExecuteNonQueryAsync(f.Token);
        sql.CommandText="UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=@id";
        var json=sql.Parameters.AddWithValue("@json",original);Check.Equal(1,await sql.ExecuteNonQueryAsync(f.Token));
        sql.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(@id,@no,@json)";
        var number=sql.Parameters.AddWithValue("@no",0);
        int historyBytes=original.Length;
        for(int i=0;i<appends.Length;i++)
        {
            byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,LocalRewardReceipt>{{appends[i].Key,appends[i]}});
            number.Value=i+1;json.Value=encoded;historyBytes+=encoded.Length;
            Check.Equal(1,await sql.ExecuteNonQueryAsync(f.Token));
        }
        await transaction.CommitAsync(f.Token);
        return historyBytes;
    }

    private static async Task AssertPacedDurable(Fixture f,Socket socket,ushort id,int count,int appendCount,byte[] original,
        Dictionary<string,LocalRewardReceipt> history,bool items)
    {
        await Barrier(socket,300);Check.Equal(0,f.Run.GroundDrops.Count);Check.Equal(count,f.Run.DeadActors.Count);
        long gold=items?0:17*count;
        Check.Equal(gold,f.Assets.Gold);Check.Equal(items?count:0,f.Assets.Items.Length);Check.Equal((ulong)(10*count),f.Character.Gameplay.Progression.Experience);
        Check.Equal(history.Count+count*2,f.Assets.Receipts.Count);
        long revision=f.Character.Revision;var before=f.Assets;
        // Exact replay must not roll, append another permanent receipt, award XP,
        // or send the incremental ground/gold NOTI39 a second time.
        await LocalEntryTests.Send(socket,39,Death(402,id),301);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,301)).Body);
        await Barrier(socket,302);
        byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,0x01920001);
        await LocalEntryTests.Send(socket,43,pickup,303);
        if(items)await ReadPacedItemPickup(socket,id,303,402,count,replay:true);
        else await ReadPacedPickup(socket,id,303,402,(uint)gold,replay:true);
        await Barrier(socket,304);Check.Equal(revision,f.Character.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));

        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var durable=await cold.ReadAssetsAsync(account,f.Token);
        Check.Equal(gold,durable.Gold);Check.True(LocalItemRules.SameAssets(f.Assets,durable));
        Check.Equal((ulong)(10*count),account.Selected!.Gameplay.Progression.Experience);
        Check.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(f.Character.Gameplay),
            JsonSerializer.SerializeToElement(account.Selected.Gameplay)));
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,durable.Receipts[pair.Key]));
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);using var sql=db.CreateCommand();
        sql.CommandText="SELECT receipts_json FROM local_character_receipts WHERE character_id=@id";sql.Parameters.AddWithValue("@id",id);
        Check.Bytes(original,(byte[])(await sql.ExecuteScalarAsync(f.Token))!);
        sql.CommandText="SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=@id";
        Check.Equal((long)(appendCount+count*2),Convert.ToInt64(await sql.ExecuteScalarAsync(f.Token)));
    }
}

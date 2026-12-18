using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    // Synthetic, isolated MySQL inputs. The payload deliberately exceeds the
    // production 32MiB receipt LRU; a smaller rich-profile history misses the bug.
    private const int GeneralHistoryAppends=4929;
    private sealed class GeneralLatencySpecialRewards : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
            LocalDungeonState run,DateTimeOffset now)=>null;
    }

    private static async Task<int> SeedGeneralLatency(Fixture f,ushort id)
    {
        await SeedBurstProfile(f,id);
        await SeedPacedRichProfile(f,id);
        var receipts=Enumerable.Range(1,GeneralHistoryAppends).Select(i=>new LocalRewardReceipt(
            $"synthetic-general-latency:{i}",new string('I',1200),new string('R',5800),1)).ToArray();
        int bytes=await SeedPacedHistory(f,id,"{}"u8.ToArray(),receipts);
        Check.True(bytes>32*1024*1024&&bytes<38*1024*1024,$"General latency history bytes: {bytes}");
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
        await using var transaction=await db.BeginTransactionAsync(f.Token);
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="UPDATE local_entry_accounts SET cargo_capacity=40 WHERE account='local'";
        Check.Equal(1,await query.ExecuteNonQueryAsync(f.Token));
        var item=new LocalItemTemplate(5000,LocalItemKind.Stackable,65,120,ushort.MaxValue,9999,0,1,1,Hash);
        await InsertFixtureItem(db,transaction,id,item,0,65,new byte[119],f.Token);
        await transaction.CommitAsync(f.Token);
        return bytes;
    }

    private static async Task GeneralTownLatency()
    {
        await using var f=await Fixture.Create(generalLatencyBenchmark:true);
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"GENERALTOWN",2);
        int bytes=await SeedGeneralLatency(f,id);
        using var measurements=new GeneralLatencyMeasurements("town",bytes);
        await GeneralSelectTown(f,socket,id,3,measurements,"first-selection");
        byte[] profile=GeneralPreservedProfile(f);
        long revision=f.Character.Revision;
        var home=new LocalTownPoint(38,1,450,234,5);
        byte[] enter=new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(enter,38);enter[4]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(enter.AsSpan(5),home.X);
        BinaryPrimitives.WriteUInt16LittleEndian(enter.AsSpan(7),home.Y);
        enter[9]=home.Direction;BinaryPrimitives.WriteUInt32LittleEndian(enter.AsSpan(10),38);

        for(int i=0;i<7;i++)
        {
            ushort exitSequence=(ushort)(10+i*2),enterSequence=(ushort)(exitSequence+1);
            string temperature=i==0?"first":"subsequent";
            await measurements.Measure("town-room-return",temperature,1418,exitSequence,async sample=>
            {
                await sample.Send(socket,1418,[],exitSequence);
                Check.Bytes(LocalEntryPackets.RoomReturnAccepted(),(await sample.Expected(socket,1,1418,exitSequence)).Body);
                await sample.Expected(socket,0,23,exitSequence);
                await sample.Expected(socket,0,24,exitSequence);
            });
            Check.Equal(++revision,f.Character.Revision);
            Check.Equal((ushort)38,f.Character.Town);
            Check.Equal((byte)0,f.Character.Area);
            var street=LocalTownRules.Point(f.Character);
            await measurements.Measure("town-area-change",temperature,36,enterSequence,async sample=>
            {
                await sample.Send(socket,36,enter,enterSequence);
                await sample.Expected(socket,0,23,enterSequence);
                await sample.Expected(socket,0,24,enterSequence);
            });
            Check.Equal(++revision,f.Character.Revision);
            Check.Equal(home,LocalTownRules.Point(f.Character));
            Check.Equal(street,f.Character.RoomReturnPoint);
        }

        Check.Bytes(profile,GeneralPreservedProfile(f));
        await GeneralAssertCold(f,id,bytes);
        var cold=await f.ColdStoreAsync();
        var durable=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.Equal(f.Character.RoomReturnPoint,durable.Selected!.RoomReturnPoint);
        foreach(var sample in measurements.Samples.Where(sample=>sample.Opcode is 36 or 1418))
        {
            Check.Equal(0,sample.HistoryScans);
            Check.True(sample.SqlExecutions<=10,$"C{sample.Opcode} performed {sample.SqlExecutions} SQL commands");
        }
        measurements.Complete=true;
    }

    private static async Task GeneralEntryLatency()
    {
        await using var f=await Fixture.Create(generalLatencyBenchmark:true);
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"GENERALENTRY",2);
        int bytes=await SeedGeneralLatency(f,id);
        using var measurements=new GeneralLatencyMeasurements("entry",bytes);
        await GeneralSelectTown(f,socket,id,3,measurements,"first-selection");
        byte[] profile=GeneralPreservedProfile(f);
        await LocalEntryTests.Send(socket,1418,[],10);
        await LocalEntryTests.ReadExpected(socket,1,1418,10);
        await LocalEntryTests.ReadExpected(socket,0,23,10);await LocalEntryTests.ReadExpected(socket,0,24,10);
        byte[] gate=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(gate,38);gate[4]=2;
        BinaryPrimitives.WriteUInt16LittleEndian(gate.AsSpan(5),1085);BinaryPrimitives.WriteUInt16LittleEndian(gate.AsSpan(7),249);
        gate[9]=5;BinaryPrimitives.WriteUInt32LittleEndian(gate.AsSpan(10),38);
        await LocalEntryTests.Send(socket,36,gate,11);
        await LocalEntryTests.ReadExpected(socket,0,23,11);await LocalEntryTests.ReadExpected(socket,0,24,11);
        for(int i=0;i<7;i++)
        {
            ushort seq=(ushort)(20+i*2);
            await measurements.Measure("selector",i==0?"first":"subsequent",15,seq,async sample=>
            {
                await sample.Send(socket,15,new byte[4],seq);
                await GeneralReadSelector(socket,seq,sample);
                await sample.Barrier(socket,(ushort)(seq+1));
            });
        }
        // Send movement before reading the preceding selector reply: its time
        // includes real per-connection queueing, unlike an ACK-paced motion loop.
        await measurements.Measure("selector-then-queued-motion","queued",15,40,async sample=>
        {
            await sample.Send(socket,15,new byte[4],40);
            sample.FollowupOpcode=623;sample.FollowupSentMs=measurements.ElapsedMs;
            await sample.Send(socket,623,GeneralMotion(1086,249),41);
            await sample.Send(socket,120,[],42);
            await GeneralReadSelector(socket,40,sample);
            Check.Bytes([0,0],(await sample.Expected(socket,1,120,42)).Body);
            sample.FollowupReplyMs=measurements.ElapsedMs;
            Check.Equal((ushort)1086,f.Character.X);
        });
        long entryRevision=f.Character.Revision;ushort entryFatigue=f.Character.Gameplay.Progression.Fatigue;
        var enter=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(enter,3);enter[9]=255;enter[10]=255;
        await measurements.Measure("admission","first-full-admission",16,50,async sample=>
        {
            await sample.Send(socket,16,enter,50);await GeneralReadCount(socket,50,sample);
            foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
            {
                var packet=await sample.Expected(socket,cls,op,50);
                if(cls==1)Check.Bytes([1,3,(byte)id,(byte)(id>>8)],packet.Body);
            }
            await sample.Barrier(socket,51);
            // The synthetic dungeon charges exactly one fatigue at admission;
            // loading its two living start monsters cannot charge or save again.
            Check.Equal((ushort)1,f.Run.Definition!.EntryFatigueCost);
            Check.Equal(entryRevision+1,f.Character.Revision);
            Check.Equal((ushort)(entryFatigue-1),f.Character.Gameplay.Progression.Fatigue);
        });
        await measurements.Measure("room-load","first-full-load",37,52,async sample=>
        {
            await sample.Send(socket,37,new byte[8],52);
            Check.Bytes([1],(await sample.Expected(socket,1,37,52)).Body);
            foreach(ushort op in new ushort[]{37,30,120,36,3})await sample.Expected(socket,0,op,52);
            await GeneralReadCount(socket,52,sample);await sample.Barrier(socket,53);
            Check.Equal(entryRevision+1,f.Character.Revision);
            Check.Equal((ushort)(entryFatigue-1),f.Character.Gameplay.Progression.Fatigue);
        });
        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
        Check.Bytes(profile,GeneralPreservedProfile(f));
        await GeneralAssertCold(f,id,bytes);
        measurements.Complete=true;
    }

    private static async Task GeneralAssetLatency()
    {
        await using var f=await Fixture.Create(generalLatencyBenchmark:true);
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"GENERALASSETS",2);
        int bytes=await SeedGeneralLatency(f,id);
        using var measurements=new GeneralLatencyMeasurements("assets",bytes);
        await GeneralSelectTown(f,socket,id,3,measurements,"first-selection");
        var home=LocalTownRules.Point(f.Character);
        byte[] profile=GeneralPreservedProfile(f);Guid uid=f.Assets.Items.Single(row=>row.Template.TemplateId==5000).InstanceId;
        ushort sequence=20,slot=65;
        // Two round trips per container, four complete observations of each
        // C19 variant. Counts are reported; this finite comparison is not a P99 test.
        for(int round=0;round<2;round++)
        {
            ushort next=slot==65?(ushort)66:(ushort)65;
            await Move(0,slot,0,next,"bag");slot=next;
            await Move(0,slot,0,slot==65?(ushort)66:(ushort)65,"bag");slot=slot==65?(ushort)66:(ushort)65;
            await Move(0,slot,2,100,"personal-deposit");await Move(2,100,0,slot,"personal-withdraw");
            await Move(0,slot,12,0,"account-deposit");await Move(12,0,0,slot,"account-withdraw");
            for(int i=0;i<2;i++)
            {
                await Motion(35,(ushort)(460+round*10+i));
                await Motion(623,(ushort)(470+round*10+i));
            }
        }
        Check.Bytes(profile,GeneralPreservedProfile(f));
        Check.Equal(uid,f.Assets.Items.Single(row=>row.Template.TemplateId==5000).InstanceId);
        await GeneralAssertCold(f,id,bytes);
        socket.Dispose();using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);
        await GeneralSelectTown(f,reconnect,id,80,measurements,"reconnected-owner");
        Check.Bytes(profile,GeneralPreservedProfile(f));
        var restored=f.Assets.Items.Single(row=>row.Template.TemplateId==5000);
        Check.Equal(uid,restored.InstanceId);Check.Equal((byte)0,restored.Location);Check.Equal(slot,restored.Slot);
        Check.Equal(1U,restored.Count);Check.Equal(home,LocalTownRules.Point(f.Character));
        measurements.Complete=true;

        async Task Move(byte source,ushort sourceSlot,byte destination,ushort destinationSlot,string operation)
        {
            ushort seq=sequence;sequence+=2;
            uint hint=source==destination?0:f.Assets.Items.SingleOrDefault(row=>row.Location==source&&row.Slot==destinationSlot)?.Template.TemplateId??0;
            byte[] body=new byte[28];body[0]=source;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),sourceSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),5000);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),1);
            body[11]=destination;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12),destinationSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(14),hint);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(22),uint.MaxValue);
            await measurements.Measure(operation,measurements.HasOperation(operation)?"subsequent":"first",19,seq,async sample=>
            {
                await sample.Send(socket,19,body,seq);
                var ack=new byte[11];ack[0]=1;ack[1]=source;BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(2),sourceSlot);
                BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4),1);ack[8]=destination;BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(9),destinationSlot);
                Check.Bytes(ack,(await sample.Expected(socket,1,19,seq)).Body);
                if(!(source==0&&destination==0))
                {
                    var changed=destination==0?new[]{LocalAssetsModule.ItemView(f.Assets.Items.Single(row=>row.Template.TemplateId==5000))}:[];
                    ushort[] removed=source==0?[sourceSlot]:[];
                    Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,changed,removed),(await sample.Expected(socket,0,14,seq)).Body);
                }
                foreach(byte list in new[]{source,destination}.Distinct().Where(list=>list is 2 or 12))
                    GeneralAssertBag((await sample.Expected(socket,0,13,seq)).Body,list,destination==list?destinationSlot:null);
                await sample.Barrier(socket,(ushort)(seq+1));
                var row=f.Assets.Items.Single(row=>row.Template.TemplateId==5000);
                Check.Equal(uid,row.InstanceId);Check.Equal(destination,row.Location);Check.Equal(destinationSlot,row.Slot);Check.Equal(1U,row.Count);
                Check.Equal(71,f.Assets.Items.Length);
            });
        }
        async Task Motion(ushort opcode,ushort x)
        {
            ushort seq=sequence;sequence+=2;
            await measurements.Measure("motion-"+opcode,measurements.HasOperation("motion-"+opcode)?"subsequent":"first",opcode,seq,async sample=>
            {
                await sample.Send(socket,opcode,opcode==35?LocalEntryTests.Position(x,250):GeneralMotion(x,250),seq);
                await sample.Barrier(socket,(ushort)(seq+1));Check.Equal(x,f.Character.X);Check.Equal((ushort)250,f.Character.Y);
            });
        }
    }

    private static byte[] GeneralMotion(ushort x,ushort y)
    {
        var body=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(body,x);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),y);
        body[4]=8;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),100);body[7]=3;return body;
    }
    private static byte[] GeneralPreservedProfile(Fixture f)=>JsonSerializer.SerializeToUtf8Bytes(new
        {f.Character.Gameplay.Mailbox,f.Character.Gameplay.SpecialAssets,f.Character.Gameplay.Quests});

    private static async Task GeneralSelectTown(Fixture f,Socket socket,ushort id,ushort seq,GeneralLatencyMeasurements measurements,string temperature)
    {
        await measurements.Measure("character-town-projection",temperature,4,seq,async sample=>
        {
            await sample.Send(socket,4,[0,0],seq);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian((await sample.Expected(socket,1,4,seq)).Body.AsSpan(9)));
            await sample.Expected(socket,0,1378,seq);await GeneralReadCount(socket,seq,sample);
            await sample.Send(socket,120,[],++seq);await sample.Expected(socket,1,120,seq);
            for(int i=0;i<40;i++)
            {
                var packet=await sample.Read(socket);Check.Equal((byte)0,packet.Class);
                Check.Equal(packet.Compressed?(ushort)0:seq,packet.Sequence);
                if(packet.Opcode==19)break;
                if(i==39)throw new InvalidDataException("General latency town projection did not terminate");
            }
            await GeneralReadCount(socket,seq,sample);
            await sample.Send(socket,120,[],++seq);await sample.Expected(socket,1,120,seq);
            await sample.Expected(socket,0,2,seq);await GeneralReadCount(socket,seq,sample);
            await sample.Barrier(socket,++seq);
        });
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        Check.Equal(80,f.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(20,f.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(2905,f.Character.Gameplay.Quests.Cleared.Count);
    }
    private static async Task GeneralReadCount(Socket socket,ushort seq,GeneralLatencySample sample)
        =>Check.Bytes([1,2,225,245,5,6],(await sample.Expected(socket,0,1734,seq)).Body);
    private static async Task GeneralReadSelector(Socket socket,ushort seq,GeneralLatencySample sample)
    {
        await GeneralReadCount(socket,seq,sample);Check.Bytes([1],(await sample.Expected(socket,1,15,seq)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await sample.Expected(socket,0,op,seq);
    }
    private static void GeneralAssertBag(byte[] body,byte list,ushort? itemSlot)
    {
        Check.Equal(list,body[0]);int header=list==12?9:5;
        int ordinary=list==0?2:0,unrelated=list==2?70:0,count=ordinary+unrelated+(itemSlot.HasValue?1:0);
        Check.Equal((ushort)count,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(header-2)));
        Check.Equal(header+count*153+(list==2?1:0),body.Length);
        if(list==0){Check.Bytes(Core(0,0,0,0),body.AsSpan(5,119).ToArray());Check.Bytes(Core(1,1,10,0),body.AsSpan(158,119).ToArray());}
        else Check.Equal(list==2?(ushort)152:(ushort)40,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        for(int i=0;i<unrelated;i++)Check.Bytes(Core((ushort)i,(uint)(1000+i),1,0),body.AsSpan(header+i*153,119).ToArray());
        if(itemSlot is {} slot)Check.Bytes(Core(slot,5000,1,0),body.AsSpan(header+(ordinary+unrelated)*153,119).ToArray());
    }
    private static async Task GeneralAssertCold(Fixture f,ushort id,int bytes)
    {
        var before=f.Assets;byte[] profile=GeneralPreservedProfile(f);
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var durable=await cold.ReadAssetsAsync(account,f.Token);
        Check.Equal(LocalTownRules.Point(f.Character),LocalTownRules.Point(account.Selected!));
        Check.True(LocalItemRules.SameAssets(before,durable));Check.Equal(GeneralHistoryAppends,durable.Receipts.Count);
        Check.Equal(new string('R',5800),durable.Receipts["synthetic-general-latency:4929"].Result);
        Check.Equal(new string('I',1200),durable.Receipts["synthetic-general-latency:1"].Input);
        Check.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(profile),JsonSerializer.SerializeToElement(new
            {account.Selected!.Gameplay.Mailbox,account.Selected.Gameplay.SpecialAssets,account.Selected.Gameplay.Quests})));
        Check.Equal((long)GeneralHistoryAppends,await Scalar(f.Database,$"SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id={id}"));
        Check.Equal((long)bytes,await Scalar(f.Database,$"SELECT (SELECT OCTET_LENGTH(receipts_json) FROM local_character_receipts WHERE character_id={id})+SUM(OCTET_LENGTH(receipts_json)) FROM local_character_receipt_appends WHERE character_id={id}"));
    }

    private sealed class GeneralLatencySample(GeneralLatencyMeasurements owner,string operation,string temperature,ushort opcode,ushort sequence)
    {
        public string Operation {get;}=operation;
        public string Temperature {get;}=temperature;
        public ushort Opcode {get;}=opcode;
        public ushort Sequence {get;}=sequence;
        public double PlannedMs {get;}=owner.ElapsedMs;
        public double SentMs {get;set;}=-1;
        public double ReplyMs {get;set;}
        public double SentToFullReplyMs=>SentMs<0?0:ReplyMs-SentMs;
        public double PlannedToFullReplyMs=>ReplyMs-PlannedMs;
        public ushort? FollowupOpcode {get;set;}
        public double? FollowupSentMs {get;set;}
        public double? FollowupReplyMs {get;set;}
        public double? FollowupSentToBarrierMs=>FollowupReplyMs-FollowupSentMs;
        public int SentRequests {get;set;}
        public int ReplyPackets {get;set;}
        public int ReplyWireBytes {get;set;}
        public int SqlExecutions {get;set;}
        public int ReadOnlySqlCommands {get;set;}
        public int HistoryScans {get;set;}
        public int AssetProjectionReads {get;set;}
        public int SqlErrors {get;set;}
        public bool Completed {get;set;}
        public string? Failure {get;set;}
        public async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence)
        {if(SentMs<0)SentMs=owner.ElapsedMs;SentRequests++;await LocalEntryTests.Send(socket,opcode,body,sequence);}
        public async Task<WirePacket> Expected(Socket socket,byte cls,ushort opcode,ushort sequence)
        {var packet=await LocalEntryTests.ReadExpected(socket,cls,opcode,sequence);Observe(packet);return packet;}
        public async Task<WirePacket> Read(Socket socket,TimeSpan? timeout=null)
        {var packet=await LocalEntryTests.Read(socket,timeout:timeout);Observe(packet);return packet;}
        private void Observe(WirePacket packet){ReplyPackets++;ReplyWireBytes+=packet.Raw.Length;}
        public async Task Barrier(Socket socket,ushort sequence)
        {await Send(socket,120,[],sequence);Check.Bytes([0,0],(await Expected(socket,1,120,sequence)).Body);}
    }
    private sealed class GeneralLatencyMeasurements : IDisposable
    {
        public IReadOnlyList<GeneralLatencySample> Samples=>_samples;
        private readonly int _appends,_resultCharacters;
        private readonly string _name;private readonly int _bytes;
        private readonly Stopwatch _clock=Stopwatch.StartNew();private readonly object _gate=new();
        private readonly List<GeneralLatencySample> _samples=[];private GeneralLatencySample? _active;
        private readonly ActivityListener _listener;
        public bool Complete {get;set;}
        public double ElapsedMs=>_clock.Elapsed.TotalMilliseconds;
        public bool HasOperation(string operation)=>_samples.Any(sample=>sample.Operation==operation);
        public GeneralLatencyMeasurements(string name,int bytes,int appends=GeneralHistoryAppends,int resultCharacters=5800)
        {
            _appends=appends;_resultCharacters=resultCharacters;_name=name;_bytes=bytes;
            _listener=new()
            {
                ShouldListenTo=source=>source.Name=="MySqlConnector",
                Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId=(ref ActivityCreationOptions<string> _)=>ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped=activity=>
                {
                    if(activity.OperationName!="Execute")return;
                    lock(_gate)
                    {
                        if(_active is not {} sample)return;sample.SqlExecutions++;
                        string text=((activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string??"").TrimStart();
                        if(text.StartsWith("SELECT",StringComparison.OrdinalIgnoreCase))sample.ReadOnlySqlCommands++;
                        if(text.Contains("SELECT receipts_json FROM local_character_receipts",StringComparison.OrdinalIgnoreCase))sample.HistoryScans++;
                        if(text.Contains("FROM local_weapon_assets",StringComparison.OrdinalIgnoreCase)
                            &&text.Contains("FROM local_cash_purchases",StringComparison.OrdinalIgnoreCase))sample.AssetProjectionReads++;
                        if(activity.Status==ActivityStatusCode.Error)sample.SqlErrors++;
                    }
                }
            };
            ActivitySource.AddActivityListener(_listener);
        }
        public async Task Measure(string operation,string temperature,ushort opcode,ushort sequence,Func<GeneralLatencySample,Task> action)
        {
            var sample=new GeneralLatencySample(this,operation,temperature,opcode,sequence);_samples.Add(sample);
            lock(_gate)_active=sample;
            try{await action(sample);sample.Completed=true;}
            catch(Exception error){sample.Failure=error.GetType().Name;throw;}
            finally{sample.ReplyMs=ElapsedMs;lock(_gate)_active=null;}
        }
        public void Dispose()
        {
            _listener.Dispose();_clock.Stop();
            string json=JsonSerializer.Serialize(new
            {
                Case="general-latency-"+_name,Complete,HistoryBytes=_bytes,HistoryAppends=_appends,
                ReceiptInputCharacters=1200,ReceiptResultCharacters=_resultCharacters,Avatars=80,Mails=20,ClearedQuests=2905,
                PersonalCargoRows=70,ElapsedMs,Operations=_samples.Count,CompletedOperations=_samples.Count(s=>s.Completed),
                Scope=_name=="large-history-channel"?"isolated synthetic MySQL; C4 through two C120 projections and the ordered C63 ACK and wallet reply":
                    "isolated synthetic MySQL; actual TCP send through every required reply and ordered C120 barrier",
                Sampling="finite closed-loop operations; selector/motion queued sample sends movement before reading selector replies; first/subsequent samples are separate, not a cache-hit claim",
                SqlScope="MySqlConnector Execute activities during one isolated operation; read commands include fencing and digest queries; history scans count complete receipt payload SELECTs; no SQL text or parameters emitted",
                ClientUI="NOT_OBSERVED",Samples=_samples
            });
            string path=Path.Combine(Program.Work,"general-latency-"+_name+"-"+Guid.NewGuid().ToString("N")+".json");
            File.WriteAllText(path,json);Console.WriteLine("GENERAL_LATENCY_MEASUREMENT "+json);Console.WriteLine("GENERAL_LATENCY_ARTIFACT "+path);
        }
    }
}

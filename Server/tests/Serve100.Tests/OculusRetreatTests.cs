using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusRetreatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus real deaths retreat town barrier and repeated continue retain one MySQL admission and clock while refreshing only ordinary spawns",OwnerContinuation);
        yield return("Oculus parked continuation refuses wrong barrier selection source lease and exhausted actor allocator without changing retained facts",Refusals);
        yield return("Oculus parked forfeit and timeout use the original entry and one ending transaction including known rollback",ParkedEnding);
        yield return("Oculus real TCP exact retreat choice failure ACK town C35 continue and Loading replay preserve one admission",NativeContinuation);
        yield return("Oculus real TCP idle parked lobby retains its monotonic deadline across calendar jumps and times out without a client command",NativeParkedClock);
        yield return("Oculus death expiry boundary rollback and real TCP C40 C42 retain the original admission as a recoverable parked scene",DeathReturnBoundary);
    }

    private sealed class ManualClock:TimeProvider
    {
        private long _timestamp=1000;
        public long Timestamp {get=>Interlocked.Read(ref _timestamp);set=>Interlocked.Exchange(ref _timestamp,value);}
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Timestamp;
    }
    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static LocalDungeonEnterCommand EnterRequest()=>new(400000389,true,0){Difficulty=4};
    private static LocalDungeonSettlementExitCommand RetreatRequest()=>new(1,2,[1,2,1]);
    private static async Task<LocalDungeonOutcome> Enter(OculusPartyTests.Fixture f,LocalDungeonEnterCommand? command=null)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(command??EnterRequest(),f.Token)).Outcome!;
    private static async Task<LocalDungeonOutcome> Select(OculusPartyTests.Fixture f,uint dungeon=400000389)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token)).Outcome!;
    private static async Task<LocalOculusOutcome> Retreat(OculusPartyTests.Fixture f,LocalDungeonSettlementExitCommand? command=null)
        =>(LocalOculusOutcome)(await f.Owner.SubmitAsync(command??RetreatRequest(),f.Token)).Outcome!;
    private static async Task Load(OculusPartyTests.Fixture f)
    {
        var result=(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!;
        Check.Equal(LocalDungeonStatus.Loaded,result.Result);Check.Equal(LocalDungeonPhase.Ready,Run(f).Phase);
    }
    private static async Task Ready(OculusPartyTests.Fixture f)
    {
        var owner=f.Owner;
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(2,8,[65],7,true),f.Token)).Outcome!).Result);
        Check.Equal(LocalEntryStatus.OculusAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token)).Outcome!).Status);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Select(f)).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);await Load(f);
    }
    private static ushort Actor(LocalDungeonState run,uint code)
    {
        var room=run.Room!;int index=Enumerable.Range(0,room.Monsters.Length).Single(index=>room.Monsters[index].Code==code);
        return checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));
    }
    private static byte[] DeathBody(ushort actor,ushort owner)
    {
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;return body;
    }
    private static LocalDungeonDeathCommand Death(LocalDungeonState run,ushort owner,uint code)
    {ushort actor=Actor(run,code);return new(actor,owner,DeathBody(actor,owner).ToImmutableArray());}
    private static async Task<LocalDungeonCombatOutcome> Kill(OculusPartyTests.Fixture f,uint code)
    {
        var outcome=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(Death(Run(f),f.Account.Selected!.Id,code),f.Token)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);Check.True(outcome.Apply);return outcome;
    }
    private static async Task Confirm(OculusPartyTests.Fixture f)
    {
        var result=(LocalTownRecoveryOutcome)(await f.Owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!;
        Check.True(result.Restored);Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
    }
    private sealed record Saved(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,string Database);
    private static async Task<Saved> SavePoint(OculusPartyTests.Fixture f)
        =>new(f.Account,await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token),await f.ReadMySqlImageAsync());
    private static async Task NoWrites(OculusPartyTests.Fixture f,Saved prior)
    {
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,f.Account));Check.Equal(prior.Database,await f.ReadMySqlImageAsync());
        var cold=await Cold(f);Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,cold.Account));
        Check.True(LocalItemRules.SameAssets(prior.Assets,cold.Assets));Check.Equal(prior.Assets.Revision,cold.Assets.Revision);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Cold(OculusPartyTests.Fixture f)
    {
        var store=await f.ColdMySqlStoreAsync();var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return(account,await store.ReadAssetsAsync(account,f.Token));
    }
    private static void Used(LocalAssetsSnapshot assets,DateTimeOffset now,byte daily,byte weekly)
    {var counts=LocalOculusEntryRules.Read(assets,now);Check.Equal(daily,counts.DailyUsed);Check.Equal(weekly,counts.WeeklyUsed);}
    private static void Retained(LocalDungeonState original,LocalDungeonState resumed,LocalOculusState party)
    {
        Check.Equal(original.RunId,resumed.RunId);Check.Equal(original.Seed,resumed.Seed);
        Check.Equal(original.StartedAtTimestamp,resumed.StartedAtTimestamp);Check.Equal(original.StartedAtTimestamp,party.Ritual!.StartedAt);
        Check.True(resumed.ActorFirst>original.ActorFirst);Check.True(resumed.GroundDrops.IsEmpty);Check.True(resumed.DeadActors.IsEmpty);
        Check.True(resumed.InitializedRooms.IsEmpty);Check.Equal(LocalDungeonPhase.Loading,resumed.Phase);
    }
    private static async Task StaleReports(OculusPartyTests.Fixture f,LocalDungeonDeathCommand old)
    {
        var prior=await SavePoint(f);
        bool parked=Run(f)==LocalDungeonState.Empty;
        var death=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(old,f.Token)).Outcome!;
        Check.Equal(parked?LocalDungeonCombatStatus.Accepted:LocalDungeonCombatStatus.Rejected,death.Result);
        Check.True(!death.Apply&&death.StateChanges.IsEmpty&&death.Drops.IsEmpty&&death.ExperienceAward==0);
        if(parked)
        {
            Check.Equal((ushort)0,death.Actor);
            Check.True(death.Reason?.StartsWith("scripted/no-living op39 accepted as no-op",StringComparison.Ordinal)==true);
        }
        byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,f.Account.Selected!.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),checked((ushort)old.ActorKey));
        var settle=(LocalDungeonSettlementOutcome)(await f.Owner.SubmitAsync(new LocalDungeonBossConfirmationCommand(
            checked((ushort)old.ActorKey),f.Account.Selected!.Id,confirmation.ToImmutableArray()),f.Token)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,settle.Result);Check.True(!settle.Apply);
        uint key=LocalDungeonDropRules.ObjectKey(checked((ushort)old.ActorKey),0);byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,key);
        var picked=(LocalDungeonPickupOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupCommand(key,pickup.ToImmutableArray()),f.Token)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Rejected,picked.Result);Check.True(!picked.Apply);await NoWrites(f,prior);
    }

    private static async Task OwnerContinuation()
    {
        await using var f=await OculusPartyTests.Fixture.Create(fatigue:30,admission:true,sceneRooms:true,delegatedCombat:true,mySql:true);
        var time=new ManualClock();f.MonotonicClock=time;await f.EnterOwner();await Ready(f);var admission=Run(f);
        var entry=await SavePoint(f);Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);Used(entry.Assets,f.Clock,1,1);
        time.Timestamp=admission.StartedAtTimestamp+600000;
        var ordinary=await Kill(f,71);var elite=await Kill(f,70);var old=Death(admission,f.Account.Selected!.Id,71);
        Check.Equal(1,f.Party.Ritual!.Reductions.Length);Check.Equal(840000L,LocalOculusRitualRules.Remaining(f.Party.Ritual,time.Timestamp));
        Check.True(Run(f).GroundDrops.IsEmpty);Check.True(Run(f).ClearedRooms.Contains((0,0)));
        var durable=await SavePoint(f);var dead=Run(f);var space=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();
        Check.Equal(LocalOculusStatus.Retreated,(await Retreat(f)).Result);Check.Equal(LocalDungeonState.Empty,Run(f));
        Check.Equal(dead,f.Party.Scenes!.Parked);Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(f.Account));
        Check.Equal(LocalOculusPhase.Running,f.Party.Phase);await NoWrites(f,durable);await StaleReports(f,old);
        var parked=f.Party;Check.Equal(LocalOculusStatus.RetreatReplay,(await Retreat(f)).Result);Check.Equal(parked,f.Party);
        Check.Equal(space,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());await NoWrites(f,durable);
        Check.Equal(LocalDungeonStatus.Rejected,(await Select(f)).Result);Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);
        await Confirm(f);Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);
        var account=f.Account;Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Select(f)).Result);
        parked=f.Party;Check.True(parked.Scenes!.ResumeSelected);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Select(f)).Result);Check.Equal(parked,f.Party);
        f.Clock=f.Clock.AddDays(7);time.Timestamp+=60000;
        var resumed=await Enter(f);Check.Equal(LocalDungeonStatus.EntryResumed,resumed.Result);Retained(admission,resumed.Run,f.Party);
        Check.Equal(780000L,LocalOculusRitualRules.Remaining(f.Party.Ritual!,time.Timestamp));
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(account,f.Account);
        Check.True(resumed.Run.Room!.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{71}));
        Check.True(LocalDungeonNavigation.OrderedRooms(resumed.Run.Definition!).Single(room=>room.X==5&&room.Y==0).Monsters.Any(monster=>monster.Code==70));
        Check.Equal(1,f.Party.Scenes!.Previous.Length);Check.Equal((uint)2,f.Party.Scenes!.Generation);Check.True(f.Party.Scenes!.Parked is null);
        Check.Equal(dead,f.Party.Scenes!.Previous[0].Run);await NoWrites(f,durable);
        var allocated=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();var party=f.Party;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Enter(f)).Result);Check.Equal(allocated,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());
        Check.Equal(resumed.Run,Run(f));Check.Equal(party,f.Party);Check.Equal(LocalOculusStatus.Rejected,(await Retreat(f)).Result);
        await Load(f);await StaleReports(f,old);await NoWrites(f,durable);
        var assets=(await Cold(f)).Assets;
        Used(assets,f.Clock.AddDays(-7),1,1);
        _=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,assets,dead,dead.Room!,ordinary.Actor);
        _=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,assets,dead,dead.Room!,elite.Actor);
        Check.True(LocalItemRules.SameReceipt(entry.Assets.Receipts[LocalOculusEntryRules.RunKey(admission.RunId)],assets.Receipts[LocalOculusEntryRules.RunKey(admission.RunId)]));
        Check.Equal(LocalOculusStatus.Retreated,(await Retreat(f)).Result);await Confirm(f);await Select(f);
        var second=await Enter(f);Check.Equal(LocalDungeonStatus.EntryResumed,second.Result);Retained(resumed.Run,second.Run,f.Party);
        Check.Equal((uint)3,f.Party.Scenes!.Generation);Check.Equal(1,f.Party.Ritual!.Reductions.Length);
        Check.True(second.Run.Room!.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{71}));await NoWrites(f,durable);
    }

    private sealed class UnusedExecutor:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>throw new InvalidOperationException("Unexpected retreat test fallback");}
    private sealed class ChangedCatalog(ILocalOculusCatalog original,bool dungeon):ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes=>original.Modes.Select(mode=>dungeon
            ?mode with {Dungeon=mode.Dungeon with {ResourceHash=new('F',64)}}:mode with {SourceHash=new('F',64)}).ToImmutableArray();
        public LocalOculusModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(row=>row.Mode==mode);
    }
    private static async Task Refusals()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,mySql:true);
        var time=new ManualClock();f.MonotonicClock=time;await f.EnterOwner();await Ready(f);var prior=await SavePoint(f);
        foreach(var bad in new LocalDungeonSettlementExitCommand[]{new(1,2,[1,2]),new(1,2,[1,2,0]),new(2,2,[2,2,1]),new(1,0,[1,0,1])})
        {Check.Equal(LocalOculusStatus.Rejected,(await Retreat(f,bad)).Result);await NoWrites(f,prior);}
        await Retreat(f);Check.Equal(LocalDungeonStatus.Rejected,(await Select(f)).Result);await Confirm(f);
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);Check.Equal(LocalDungeonStatus.Rejected,(await Select(f,100002669)).Result);
        Check.Equal(LocalOculusStatus.Rejected,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        await Select(f);var parked=f.Party;var actors=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();
        foreach(var bad in new[]{EnterRequest() with {Difficulty=3},new LocalDungeonEnterCommand(400000389,false,0){Difficulty=4},new LocalDungeonEnterCommand(100002669,true,0){Difficulty=4}})
        {Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f,bad)).Result);Check.Equal(parked,f.Party);Check.Equal(actors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());}
        foreach(bool dungeon in new[]{false,true})
        {
            var executor=new LocalOculusExecutor(f.EntryStore,new ChangedCatalog(f.Catalog,dungeon),new UnusedExecutor(),true,()=>f.Clock,f.AssetsStore,time);
            var result=await executor.ExecuteAsync(EnterRequest(),new(f.Owner.Id,f.Owner.Snapshot),f.Token);
            Check.True(result.Prepared is null);Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)result.Outcome!).Result);
        }
        var exhausted=f.Owner.Snapshot with {Modules=f.Owner.Snapshot.Modules!.SetItem(typeof(LocalDungeonActorSpace),new LocalDungeonActorSpace(f.Owner.Id,ushort.MaxValue))};
        var direct=new LocalOculusExecutor(f.EntryStore,f.Catalog,new UnusedExecutor(),true,()=>f.Clock,f.AssetsStore,time);
        var denial=await direct.ExecuteAsync(EnterRequest(),new(f.Owner.Id,exhausted),f.Token);
        Check.True(denial.Prepared is null);Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)denial.Outcome!).Result);
        Check.Equal(parked,f.Party);Check.Equal(actors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());await NoWrites(f,prior);
        var replacement=await f.ColdMySqlStoreAsync();
        using(var takeover=await replacement.PrepareLoginAsync(Guid.NewGuid(),f.Token))takeover.Commit();
        string replaced=await f.ReadMySqlImageAsync();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(400000389),f.Token));
        Check.Equal(replaced,await f.ReadMySqlImageAsync());Check.Equal(parked,f.Party);Check.Equal(actors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());
    }

    private static async Task ParkedEnding()
    {
        foreach(bool expired in new[]{false,true})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,mySql:true);
            var time=new ManualClock();f.MonotonicClock=time;await f.EnterOwner();await Ready(f);var original=Run(f);
            await Retreat(f);var parked=f.Party;var prior=await SavePoint(f);
            time.Timestamp=original.StartedAtTimestamp+(expired?1_200_000:1);
            async Task<LocalOculusOutcome> End()=> (LocalOculusOutcome)(await f.Owner.SubmitAsync(expired
                ?new LocalOculusClockCommand(original.RunId):new LocalOculusFailCommand(),f.Token)).Outcome!;
            if(expired)
            {
                await f.ExecuteMySqlAsync("""
                    CREATE TRIGGER reject_parked_end BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                    BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic parked end rollback';
                    END IF; END
                    """);
                var unchanged=await SavePoint(f);
                try{Check.Equal(LocalOculusStatus.Rejected,(await End()).Result);Check.Equal(parked,f.Party);await NoWrites(f,unchanged);}
                finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_parked_end");}
            }
            var result=await End();Check.Equal(expired?LocalOculusStatus.TimedOut:LocalOculusStatus.Failed,result.Result);
            Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);Check.True(f.Party.Scenes!.Parked is null);Check.True(!f.Party.Scenes!.ResumeSelected);
            Check.Equal(LocalDungeonState.Empty,Run(f));Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Account.Selected!.Revision+1,f.Account.Selected!.Revision);
            var cold=await Cold(f);Used(cold.Assets,f.Clock,expired?(byte)0:(byte)1,expired?(byte)0:(byte)1);
            Check.Equal(prior.Assets.Receipts.Count+1,cold.Assets.Receipts.Count);
            var end=JsonSerializer.Deserialize<LocalOculusEntryEndReceipt>(cold.Assets.Receipts[LocalOculusEntryRules.EndKey(original.RunId)].Input)!;
            Check.Equal(expired?LocalOculusEntryEndReason.Timeout:LocalOculusEntryEndReason.Forfeit,end.Reason);
            Check.Equal(original.StartedAtTimestamp,end.Proof.StartedAt);Check.Equal(original.RunId,end.RunId);
            var ended=await SavePoint(f);Check.Equal(LocalOculusStatus.FailReplay,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusFailCommand(),f.Token)).Outcome!).Result);
            Check.Equal(LocalDungeonStatus.Rejected,(await Select(f)).Result);await NoWrites(f,ended);
        }
    }

    private static readonly byte[] GuideCreate=Convert.FromHexString("08000300000041424301000000000500000006020007");
    private static readonly byte[] Wait=Convert.FromHexString("5100000002BC020401055100000001000000000000");
    private static readonly byte[] Enter25=Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000");
    internal sealed class Client(Socket socket)
    {
        private ushort _sequence=4; // EnterTcp uses the first three request numbers.
        public async Task<List<WirePacket>> Request(ushort opcode,byte[] body)
        {
            ushort sequence=_sequence;_sequence+=2;await LocalEntryTests.Send(socket,opcode,body,sequence);
            // A subsequent serialized wallet exchange proves ACK-only behavior
            // without asserting timing-based socket silence.
            ushort barrier=checked((ushort)(sequence+1));await LocalEntryTests.Send(socket,63,[],barrier);
            var result=new List<WirePacket>();
            while(true)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Class==1&&packet.Opcode==63&&packet.Sequence==barrier)
                {Check.Bytes([1],packet.Body);await LocalEntryTests.ReadExpected(socket,0,53,barrier);return result;}
                Check.Equal(sequence,packet.Sequence);result.Add(packet);Check.True(result.Count<128,"Retreat exchange exceeded bounded projection capacity");
            }
        }
    }
    private static WirePacket Only(List<WirePacket> frames,byte @class,ushort opcode)
        =>frames.Single(frame=>frame.Class==@class&&frame.Opcode==opcode);
    internal static async Task NativeReady(OculusPartyTests.Fixture f,Socket socket,Client client)
    {
        await f.EnterTcp(socket);
        var create=await client.Request(12,GuideCreate);Check.Bytes([1],Only(create,1,12).Body);Check.Equal(2,create.Count);
        var move=await client.Request(36,Wait);Check.Equal(2,move.Count);Check.Equal((ushort)23,move[0].Opcode);Check.Equal((ushort)24,move[1].Opcode);
        var start=await client.Request(1736,[]);Check.Bytes([1],Only(start,1,1736).Body);Check.Equal(2,start.Count);
        var select=await client.Request(15,Convert.FromHexString("8585D7170000"));Check.Equal(1,select.Count);Check.Bytes([1],select[0].Body);
        var enter=await client.Request(16,Enter25);EntryFrames(enter,f.Account.Selected!.Id);
        var loaded=await client.Request(37,new byte[8]);Check.Bytes([1],Only(loaded,1,37).Body);Check.Equal(LocalDungeonPhase.Ready,Run(f).Phase);
    }
    private static void EntryFrames(List<WirePacket> frames,ushort character,bool admission=true)
    {
        var expected=new List<(byte,ushort)>{(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,120),(0,1771)};
        if(admission)expected.Add((0,1769));
        else expected.Insert(0,(0,27));
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(expected));
        if(!admission)Check.Bytes(new byte[47],Only(frames,0,27).Body);
        if(admission)Check.Bytes([1,0,1,0,0,0,1,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0],Only(frames,0,1769).Body);
        Check.Bytes([1,3,checked((byte)character),0],Only(frames,1,16).Body);
        var state=Only(frames,0,1771).Body;Check.Equal(15,state.Length);
        Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(state));
    }
    private static async Task NativeContinuation()
    {
        var time=new ManualClock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,
            monotonicClock:time,sceneRooms:true,delegatedCombat:true,nativePartyNotices:true,mySql:true);var socket=await f.Open();var client=new Client(socket);
        await NativeReady(f,socket,client);var admission=Run(f);time.Timestamp+=600000;
        foreach(uint code in new uint[]{71,70})
        {
            var killed=await client.Request(39,DeathBody(Actor(Run(f),code),f.Account.Selected!.Id));
            Check.True(killed.Any(frame=>frame.Class==0&&frame.Opcode==38));Check.True(killed.All(frame=>frame.Class==0));
        }
        var old=Death(admission,f.Account.Selected!.Id,71);var prior=await SavePoint(f);
        var denied=await client.Request(72,[1,2]);Check.Equal(1,denied.Count);Check.Bytes([0,0,0,2],Only(denied,1,72).Body);await NoWrites(f,prior);
        var retreat=await client.Request(72,[1,2,1]);
        Check.True(retreat.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,72),(0,23),(0,24)}));
        Check.Bytes([1,1,2],retreat[0].Body);Check.Equal((byte)81,retreat[2].Body[0]);Check.Equal((byte)2,retreat[2].Body[1]);
        Check.Equal(LocalDungeonState.Empty,Run(f));Check.True(f.Party.Scenes!.Parked is not null);await NoWrites(f,prior);
        var replay=await client.Request(72,[1,2,1]);Check.Equal(1,replay.Count);Check.Bytes([1,1,2],replay[0].Body);
        var early=await client.Request(15,Convert.FromHexString("8585D7170000"));Check.Equal(1,early.Count);Check.Bytes([0,4],early[0].Body);
        var stale=await client.Request(39,old.CompleteBody.ToArray());Check.Equal(0,stale.Count);
        Check.Equal(LocalDungeonState.Empty,Run(f));await NoWrites(f,prior);
        byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,f.Account.Selected!.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),checked((ushort)old.ActorKey));
        var obsolete=await client.Request(117,confirmation);Check.Equal(1,obsolete.Count);Check.Bytes([0,0],Only(obsolete,0,115).Body);
        var restored=await client.Request(35,LocalEntryTests.Position(700,260));Check.True(restored.Any(frame=>frame.Opcode==120));
        Check.True(restored.All(frame=>frame.Opcode!=9)); // The real Oculus party survives retreat.
        Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
        var without=await client.Request(16,Enter25);Check.Equal(1,without.Count);Check.Bytes([0,4,0,0],without[0].Body);
        var selected=await client.Request(15,Convert.FromHexString("8585D7170000"));Check.Equal(1,selected.Count);Check.Bytes([1],selected[0].Body);
        var actors=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();
        var selectedAgain=await client.Request(15,Convert.FromHexString("8585D7170000"));Check.Equal(1,selectedAgain.Count);Check.Equal(actors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());
        var continued=await client.Request(16,Enter25);EntryFrames(continued,f.Account.Selected!.Id,admission:false);var resumed=Run(f);Retained(admission,resumed,f.Party);
        var spawn=Only(continued,0,29).Body;Check.Equal((byte)1,spawn[18]);
        Check.Equal(resumed.ActorFirst,BinaryPrimitives.ReadUInt16LittleEndian(spawn.AsSpan(25)));
        Check.Equal(71U,BinaryPrimitives.ReadUInt32LittleEndian(spawn.AsSpan(27)));
        var usedActors=f.Owner.Snapshot.Get<LocalDungeonActorSpace>();var party=f.Party;
        var loadingReplay=await client.Request(16,Enter25);Check.Equal(1,loadingReplay.Count);Check.Bytes([1,3,1,0],loadingReplay[0].Body);
        Check.Equal(resumed,Run(f));Check.Equal(party,f.Party);Check.Equal(usedActors,f.Owner.Snapshot.Get<LocalDungeonActorSpace>());
        Check.True(!continued.Any(frame=>frame.Opcode==1736));await NoWrites(f,prior);Used((await Cold(f)).Assets,f.Clock,1,1);
        var loaded=await client.Request(37,new byte[8]);Check.Bytes([1],Only(loaded,1,37).Body);
        Check.Equal(LocalDungeonPhase.Ready,Run(f).Phase);Check.True(old.ActorKey<resumed.ActorFirst);
        var obsoleteDeath=await client.Request(39,old.CompleteBody.ToArray());
        byte[] rejectedDeath=new byte[3];BinaryPrimitives.WriteUInt16LittleEndian(rejectedDeath.AsSpan(1),checked((ushort)old.ActorKey));
        Check.Equal(1,obsoleteDeath.Count);Check.Bytes(rejectedDeath,Only(obsoleteDeath,1,39).Body);
        await NoWrites(f,prior);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task NativeParkedClock()
    {
        var time=new ManualClock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,
            monotonicClock:time,ritualClock:true,sceneRooms:true,delegatedCombat:true,mySql:true);var socket=await f.Open();var client=new Client(socket);
        await NativeReady(f,socket,client);var original=Run(f);
        await client.Request(72,[1,2,1]);var prior=await SavePoint(f);Check.True(f.Party.Scenes!.Parked is not null);
        f.Clock=f.Clock.AddDays(7);await client.Request(63,[]);await NoWrites(f,prior);
        Check.Equal(original.StartedAtTimestamp,f.Party.Ritual!.StartedAt);Check.Equal(1_200_000L,LocalOculusRitualRules.Remaining(f.Party.Ritual,time.Timestamp));
        time.Timestamp=original.StartedAtTimestamp+1_200_000;
        var expired=await LocalEntryTests.ReadExpected(socket,0,1771,0);Check.Equal(5U,BinaryPrimitives.ReadUInt32LittleEndian(expired.Body));
        await LocalEntryTests.ReadExpected(socket,0,23,0);await LocalEntryTests.ReadExpected(socket,0,24,0);
        Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);Check.True(f.Party.Scenes!.Parked is null);Check.Equal(LocalDungeonState.Empty,Run(f));
        var cold=await Cold(f);Used(cold.Assets,f.Clock,0,0);Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(prior.Assets.Receipts.Count+1,cold.Assets.Receipts.Count);
        var end=JsonSerializer.Deserialize<LocalOculusEntryEndReceipt>(cold.Assets.Receipts[LocalOculusEntryRules.EndKey(original.RunId)].Input)!;
        Check.Equal(LocalOculusEntryEndReason.Timeout,end.Reason);Check.Equal(original.StartedAtTimestamp,end.Proof.StartedAt);Check.True(end.Proof.Expired);
        var barrier=await client.Request(63,[]);Check.Equal(2,barrier.Count);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task DeathReturnBoundary()
    {
        await using(var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,mySql:true))
        {
            var time=new ManualClock();long deathTimestamp=100000;f.MonotonicClock=time;f.RevivalClock=()=>deathTimestamp;
            await f.EnterOwner();await Ready(f);var admission=Run(f);time.Timestamp=admission.StartedAtTimestamp+120000;
            var death=(LocalRevivalOutcome)(await f.Owner.SubmitAsync(new LocalPlayerDeathCommand(0,0,0),f.Token)).Outcome!;
            Check.Equal(LocalRevivalStatus.Dead,death.Result);Check.True(death.Apply);Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);
            var deadRun=Run(f);Check.True(deadRun.Death is not null);Check.Equal(deathTimestamp,deadRun.Death!.Started);
            var party=f.Party;var dead=await SavePoint(f);var coldDead=await Cold(f);Check.Equal(0U,coldDead.Account.Selected!.Gameplay.Progression.Hp);
            string deathKey=$"death:{admission.RunId:N}:{deadRun.DeathCycle}";var source=dead.Assets.Receipts[deathKey];
            var entry=dead.Assets.Receipts[LocalOculusEntryRules.RunKey(admission.RunId)];
            long due=checked(deathTimestamp+Stopwatch.Frequency*10L);deathTimestamp=due-1;
            foreach(var request in new LocalDeathExpiryCommand[]{new(admission.RunId,deadRun.DeathCycle),
                new(Guid.NewGuid(),deadRun.DeathCycle),new(admission.RunId,checked(deadRun.DeathCycle+1))})
            {
                var ignored=(LocalRevivalOutcome)(await f.Owner.SubmitAsync(request,f.Token)).Outcome!;
                Check.Equal(LocalRevivalStatus.Ignored,ignored.Result);Check.True(!ignored.Apply);
                Check.Equal(deadRun,Run(f));Check.Equal(party,f.Party);await NoWrites(f,dead);
            }
            deathTimestamp=due;
            foreach(var request in new LocalDeathExpiryCommand[]{new(Guid.NewGuid(),deadRun.DeathCycle),
                new(admission.RunId,checked(deadRun.DeathCycle+1))})
            {
                var ignored=(LocalRevivalOutcome)(await f.Owner.SubmitAsync(request,f.Token)).Outcome!;
                Check.Equal(LocalRevivalStatus.Ignored,ignored.Result);Check.Equal(deadRun,Run(f));await NoWrites(f,dead);
            }
            await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_oculus_dead_return BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Oculus death return rollback'
                """);
            var beforeFailure=await SavePoint(f);
            try
            {
                var failed=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalDeathExpiryCommand(admission.RunId,deadRun.DeathCycle),f.Token)).Outcome!;
                Check.Equal(LocalOculusStatus.Rejected,failed.Result);Check.True(!failed.Apply);
                Check.Equal(deadRun,Run(f));Check.Equal(party,f.Party);Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);
                Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);await NoWrites(f,beforeFailure);
            }
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_oculus_dead_return");}
            var returned=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalDeathExpiryCommand(admission.RunId,deadRun.DeathCycle),f.Token)).Outcome!;
            Check.Equal(LocalOculusStatus.Retreated,returned.Result);Check.True(returned.Apply);Check.Equal(LocalDungeonState.Empty,Run(f));
            var parked=f.Party.Scenes!.Parked!;Check.True(parked.Death is null);Check.Equal(deadRun.DeathCycle,parked.DeathCycle);
            Check.Equal(admission.RunId,parked.RunId);Check.Equal(admission.Seed,parked.Seed);Check.Equal(admission.StartedAtTimestamp,parked.StartedAtTimestamp);
            Check.Equal(LocalOculusPhase.Running,f.Party.Phase);Check.Equal(party.Ritual,f.Party.Ritual);
            Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(f.Account));
            var alive=f.Account.Selected!;Check.Equal(checked((uint)alive.Stats.Get("hp_max")),alive.Gameplay.Progression.Hp);
            Check.Equal(checked((uint)alive.Stats.Get("mp_max")),alive.Gameplay.Progression.Mp);Check.Equal((byte)0,alive.State);
            Check.Equal(dead.Account.Selected!.Gameplay.Progression.Fatigue,alive.Gameplay.Progression.Fatigue);
            Check.Equal(dead.Account.Selected!.Revision+1,alive.Revision);
            var cold=await Cold(f);Check.True(LocalAssetsRules.SameAccountFacts(f.Account,cold.Account));Used(cold.Assets,f.Clock,1,1);
            Check.True(LocalItemRules.SameReceipt(source,cold.Assets.Receipts[deathKey]));Check.True(LocalItemRules.SameReceipt(entry,cold.Assets.Receipts[entry.Key]));
            Check.True(!cold.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(admission.RunId)));
            var recovered=await SavePoint(f);await f.Owner.SubmitAsync(new LocalDeathExpiryCommand(admission.RunId,deadRun.DeathCycle),f.Token);
            Check.Equal(parked,f.Party.Scenes!.Parked);await NoWrites(f,recovered);
            Check.Equal(LocalDungeonStatus.Rejected,(await Select(f)).Result);await Confirm(f);await Select(f);
            var resumed=await Enter(f);Check.Equal(LocalDungeonStatus.EntryResumed,resumed.Result);Retained(admission,resumed.Run,f.Party);
            Check.Equal(deadRun.DeathCycle,resumed.Run.DeathCycle);Check.Equal(1_080_000L,LocalOculusRitualRules.Remaining(f.Party.Ritual!,time.Timestamp));
            await NoWrites(f,recovered);
        }
        // Real native C40 followed by immediate C42 exercises the Host's town
        // projection as well as the same durable HP/MP recovery transaction.
        {
            var time=new ManualClock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,
                monotonicClock:time,sceneRooms:true,delegatedCombat:true,mySql:true);long deathTimestamp=100000;f.RevivalClock=()=>deathTimestamp;
            var socket=await f.Open();var client=new Client(socket);await NativeReady(f,socket,client);var admission=Run(f);
            var died=await client.Request(40,new byte[6]);Check.Equal(1,died.Count);Check.Equal((ushort)32,died[0].Opcode);
            Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);Check.True(Run(f).Death is not null);
            var dead=await SavePoint(f);var returned=await client.Request(42,[]);
            Check.True(returned.Any(frame=>frame.Class==0&&frame.Opcode==23));
            var town=Only(returned,0,24);Check.Equal((byte)81,town.Body[0]);Check.Equal((byte)2,town.Body[1]);
            Check.Equal(LocalDungeonState.Empty,Run(f));Check.True(f.Party.Scenes!.Parked is {Death:null});
            Check.Equal(LocalOculusPhase.Running,f.Party.Phase);Check.Equal(admission.RunId,f.Party.Scenes!.Parked!.RunId);
            var cold=await Cold(f);Used(cold.Assets,f.Clock,1,1);Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.True(cold.Account.Selected!.Gameplay.Progression.Hp>0);Check.Equal(dead.Account.Selected!.Revision+1,cold.Account.Selected!.Revision);
            Check.True(!cold.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(admission.RunId)));
            var recovered=await SavePoint(f);
            var confirmed=await client.Request(35,LocalEntryTests.Position(700,260));Check.True(confirmed.Any(frame=>frame.Opcode==120));
            var selected=await client.Request(15,Convert.FromHexString("8585D7170000"));Check.Bytes([1],Only(selected,1,15).Body);
            var resumed=await client.Request(16,Enter25);EntryFrames(resumed,f.Account.Selected!.Id,admission:false);Retained(admission,Run(f),f.Party);
            await NoWrites(f,recovered);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
    }
}

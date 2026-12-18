using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusCoinTests
{
    private static readonly ImmutableDictionary<string,long> PotionCooldowns=new Dictionary<string,long>
        {{"group:0",1_900_000_000_000},{"group:10",1_900_000_010_000},{"group:102",1_900_000_020_000}}.ToImmutableDictionary();
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus shared revival quota personal coin debit exact replay retained scenes and formal elite bonus use one MySQL history",QuotaAndBonus);
        yield return("Oculus revival SQL rejection and known commit-stage rollback preserve dead player balance quota and original receipts",Rollback);
        yield return("Oculus uncertain revival COMMIT keeps its original exception retires the owner and cold-reads only durable coin usage",UnknownCommit);
        yield return("Oculus real TCP revival debit state bytes quota refusal elite bonus and due C41 return retain one admission",NativeCoins);
    }
    private sealed class ManualClock:TimeProvider
    {
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>1000;
    }
    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static void Freeze(OculusPartyTests.Fixture f)
    {
        // Independent synthetic vectors: guide2, single6 and one extra shared
        // revival for the formal elite70 source. No actual PVF value is inferred.
        f.Catalog.Modes=f.Catalog.Modes.Select(mode=>mode with
        {SourceCoinLimit=mode.Mode==2?2:mode.Mode==6?6:mode.SourceCoinLimit,
            Rules=mode.Rules with {KillCoinLimitBonuses=[new(70,1)]}}).ToImmutableArray();
    }
    private static async Task Ready(OculusPartyTests.Fixture f,ushort mode=2)
    {
        var owner=f.Owner;uint dungeon=mode==6?100002669U:400000389U;
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        await Load(f);
    }
    private static async Task Load(OculusPartyTests.Fixture f)
        =>Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!).Result);
    private static async Task Die(OculusPartyTests.Fixture f)
    {
        var death=(LocalRevivalOutcome)(await f.Owner.SubmitAsync(new LocalPlayerDeathCommand(0,0,0),f.Token)).Outcome!;
        Check.Equal(LocalRevivalStatus.Dead,death.Result);Check.True(death.Apply);Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);
    }
    private static async Task<LocalRevivalOutcome> Revive(OculusPartyTests.Fixture f,ushort? target=null)
        =>(LocalRevivalOutcome)(await f.Owner.SubmitAsync(new LocalCoinRevivalCommand(target??f.Account.Selected!.Id),f.Token)).Outcome!;
    private static LocalOculusCoinState Coins(OculusPartyTests.Fixture f,LocalAssetsSnapshot assets)
        =>LocalOculusCoinRules.Read(f.Account,assets,f.Party,f.Catalog.Get(f.Party.Mode)!,LocalOculusSceneRules.EffectiveRun(f.Party,Run(f))!);
    private static async Task CheckCoins(OculusPartyTests.Fixture f,byte total,byte used,long personal)
    {
        var cold=await Cold(f);Check.Equal(personal,cold.Assets.Coin);
        Check.Equal(new LocalOculusCoinState(total,used),Coins(f,cold.Assets));
        Check.Equal(total,f.Party.Coins!.Total);Check.Equal(used,f.Party.Coins!.Used);
    }
    private sealed record Prior(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run,LocalOculusState Party,string Database);
    private static async Task<Prior> Capture(OculusPartyTests.Fixture f)
        =>new(f.Account,await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token),Run(f),f.Party,await f.ReadMySqlImageAsync());
    private static async Task Unchanged(OculusPartyTests.Fixture f,Prior prior)
    {
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,f.Account));Check.Equal(prior.Run,Run(f));Check.Equal(prior.Party,f.Party);
        Check.Equal(prior.Database,await f.ReadMySqlImageAsync());var cold=await Cold(f);
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,cold.Account));Check.True(LocalItemRules.SameAssets(prior.Assets,cold.Assets));
        Check.Equal(prior.Assets.Revision,cold.Assets.Revision);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Cold(OculusPartyTests.Fixture f)
    {
        var store=await f.ColdMySqlStoreAsync();var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return(account,await store.ReadAssetsAsync(account,f.Token));
    }
    private static ushort Actor(LocalDungeonState run,uint code)
    {var room=run.Room!;return checked((ushort)(LocalDungeonNavigation.ActorBase(run)+Enumerable.Range(0,room.Monsters.Length).Single(index=>room.Monsters[index].Code==code)));}
    private static byte[] DeathBody(ushort actor,ushort owner)
    {byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;return body;}
    private static async Task Continue(OculusPartyTests.Fixture f)
    {
        Check.True(((LocalTownRecoveryOutcome)(await f.Owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!).Restored);
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(400000389),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryResumed,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(400000389,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        await Load(f);
    }
    private static async Task QuotaAndBonus()
    {
        await using(var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:10,potionCooldowns:PotionCooldowns,mySql:true))
        {
            Freeze(f);f.MonotonicClock=new ManualClock();f.RevivalClock=()=>100000;await f.EnterOwner();await Ready(f);
            var admission=Run(f);var entry=(await Cold(f)).Assets.Receipts[LocalOculusEntryRules.RunKey(admission.RunId)];
            await CheckCoins(f,2,0,10);
            for(byte used=1;used<=2;used++)
            {
                await Die(f);var dead=await Capture(f);
                Check.Equal(used==1?3:0,dead.Account.Selected!.Gameplay.PotionCooldowns.Count);
                if(used==1){Check.Equal(LocalRevivalStatus.Rejected,(await Revive(f,2)).Result);await Unchanged(f,dead);}
                var result=await Revive(f);Check.Equal(LocalRevivalStatus.Revived,result.Result);Check.True(result.Apply);
                Check.Equal(dead.Account.Selected!.Revision+1,f.Account.Selected!.Revision);Check.True(Run(f).Death is null);
                await CheckCoins(f,2,used,10-used);var replayed=await Capture(f);
                Check.True(f.Account.Selected!.Gameplay.PotionCooldowns.IsEmpty);
                Check.True((await Cold(f)).Account.Selected!.Gameplay.PotionCooldowns.IsEmpty);
                Check.Equal(LocalRevivalStatus.Replay,(await Revive(f)).Result);await Unchanged(f,replayed);
            }
            await Die(f);var rejected=await Capture(f);Check.Equal(LocalRevivalStatus.Rejected,(await Revive(f)).Result);await Unchanged(f,rejected);
            var parked=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalDungeonReturnCommand(),f.Token)).Outcome!;
            Check.Equal(LocalOculusStatus.Retreated,parked.Result);await CheckCoins(f,2,2,8);await Continue(f);await CheckCoins(f,2,2,8);
            Check.Equal(admission.RunId,Run(f).RunId);Check.Equal(admission.StartedAtTimestamp,Run(f).StartedAtTimestamp);
            var prior=await Capture(f);ushort oldElite=Actor(admission,70);
            var stale=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(oldElite,f.Account.Selected!.Id,
                DeathBody(oldElite,f.Account.Selected!.Id).ToImmutableArray()),f.Token)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Rejected,stale.Result);await Unchanged(f,prior);
            ushort elite=Actor(Run(f),70);var report=new LocalDungeonDeathCommand(elite,f.Account.Selected!.Id,DeathBody(elite,f.Account.Selected!.Id).ToImmutableArray());
            var killed=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(report,f.Token)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,killed.Result);await CheckCoins(f,3,2,8);
            prior=await Capture(f);Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(report,f.Token)).Outcome!).Result);
            await Unchanged(f,prior);
            string key=LocalDungeonCombatRules.DeathKey(Run(f),Run(f).Room!,elite);
            Check.Throws<InvalidDataException>(()=>Coins(f,prior.Assets with {Receipts=prior.Assets.Receipts.Remove(key)}));
            await Die(f);Check.Equal(LocalRevivalStatus.Revived,(await Revive(f)).Result);await CheckCoins(f,3,3,7);
            Check.True(LocalItemRules.SameReceipt(entry,(await Cold(f)).Assets.Receipts[entry.Key]));
            Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
        }
        await using(var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:0,potionCooldowns:PotionCooldowns,mySql:true))
        {
            Freeze(f);f.MonotonicClock=new ManualClock();f.RevivalClock=()=>100000;await f.EnterOwner();await Ready(f,6);
            await CheckCoins(f,6,0,0);await Die(f);var prior=await Capture(f);
            Check.Equal(LocalRevivalStatus.Rejected,(await Revive(f)).Result);await Unchanged(f,prior);await CheckCoins(f,6,0,0);
            Check.Equal(3,(await Cold(f)).Account.Selected!.Gameplay.PotionCooldowns.Count);
        }
        await using(var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:10,mySql:true))
        {
            Freeze(f);f.MonotonicClock=new ManualClock();const long started=100000;
            bool armed=false;int reads=0;long due=0;
            // C40 freezes started. Within this single C41, Oculus sees the last
            // permitted tick and the inner ordinary revival sees the deadline.
            f.RevivalClock=()=>!armed?started:++reads==1?due-1:due;
            await f.EnterOwner();await Ready(f);var admission=Run(f);await Die(f);var dead=await Capture(f);
            Check.Equal(started,dead.Run.Death!.Started);due=checked(started+Stopwatch.Frequency*10L);armed=true;
            var returned=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalCoinRevivalCommand(f.Account.Selected!.Id),f.Token)).Outcome!;
            Check.Equal(2,reads);Check.Equal(LocalOculusStatus.Retreated,returned.Result);Check.True(returned.Apply);
            Check.Equal(LocalDungeonState.Empty,Run(f));Check.True(f.Party.Scenes!.Parked is {Death:null});
            Check.Equal(dead.Run.DeathCycle,f.Party.Scenes!.Parked!.DeathCycle);Check.Equal(LocalOculusPhase.Running,f.Party.Phase);
            var cold=await Cold(f);Check.Equal(dead.Account.Selected!.Revision+1,cold.Account.Selected!.Revision);
            Check.Equal(checked((uint)cold.Account.Selected!.Stats.Get("hp_max")),cold.Account.Selected.Gameplay.Progression.Hp);
            Check.Equal(checked((uint)cold.Account.Selected!.Stats.Get("mp_max")),cold.Account.Selected.Gameplay.Progression.Mp);
            Check.Equal((byte)0,cold.Account.Selected!.State);Check.Equal((ushort)30,cold.Account.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(dead.Assets.Receipts.Count,cold.Assets.Receipts.Count);
            foreach(var source in dead.Assets.Receipts)Check.True(LocalItemRules.SameReceipt(source.Value,cold.Assets.Receipts[source.Key]));
            Check.True(!cold.Assets.Receipts.ContainsKey($"revive:{admission.RunId:N}:{dead.Run.DeathCycle}"));
            Check.True(!cold.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(admission.RunId)));
            await CheckCoins(f,2,0,10);var parked=await Capture(f);await Continue(f);await CheckCoins(f,2,0,10);
            Check.Equal(admission.RunId,Run(f).RunId);Check.Equal(admission.StartedAtTimestamp,Run(f).StartedAtTimestamp);
            Check.Equal(dead.Run.DeathCycle,Run(f).DeathCycle);Check.True(Run(f).ActorFirst>admission.ActorFirst);
            Check.True(LocalAssetsRules.SameAccountFacts(parked.Account,f.Account));Check.Equal(parked.Database,await f.ReadMySqlImageAsync());
        }
    }

    private static async Task Rollback()
    {
        foreach(string fault in new[]{"prepare","commit"})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:10,potionCooldowns:PotionCooldowns,mySql:true);
            var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.RevivalStore=faults;
            Freeze(f);f.MonotonicClock=new ManualClock();f.RevivalClock=()=>100000;await f.EnterOwner();await Ready(f);await Die(f);
            if(fault=="prepare")await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_oculus_coin_prepare BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                BEGIN
                    IF NEW.gameplay_json<>OLD.gameplay_json THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Oculus coin rollback';
                    END IF;
                END
                """);
            if(faults is not null)
            {
                faults.Next=Fault.KnownRollback;
            }
            var prior=await Capture(f);
            Check.Equal(3,prior.Account.Selected!.Gameplay.PotionCooldowns.Count);
            try
            {
                var rejected=await Revive(f);
                Check.Equal(LocalRevivalStatus.Rejected,rejected.Result);
                Check.Equal(fault=="prepare"?"Oculus revival preparation rolled back":"Commit rolled back",rejected.Reason);
                await Unchanged(f,prior);
                Check.True(f.Owner.Snapshot.Active);Check.True(f.Owner.UncertainCommit is null);await CheckCoins(f,2,0,10);
                if(faults is not null)
                {
                    Check.Equal(1,faults.Calls);
                    Check.Equal(1,faults.Disposals);
                    Check.Equal(1,faults.KnownRollbacks);
                }
            }
            finally
            {
                if(fault=="prepare")await f.ExecuteMySqlAsync("DROP TRIGGER reject_oculus_coin_prepare");
            }
            Check.Equal(LocalRevivalStatus.Revived,(await Revive(f)).Result);await CheckCoins(f,2,1,9);
            Check.True((await Cold(f)).Account.Selected!.Gameplay.PotionCooldowns.IsEmpty);
        }
    }
    private enum Fault { None,Before,After,KnownRollback }
    private sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals,KnownRollbacks;public IOException Cause {get;}=new("Synthetic uncertain Oculus coin COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
            var fault=Next;Next=Fault.None;
            return fault==Fault.None?write:new Write(this,write,fault);
        }
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                owner.Calls++;
                if(fault==Fault.Before)throw owner.Cause;
                if(fault==Fault.KnownRollback)
                {
                    // Roll back the real prepared revival before reporting a definite failure.
                    Dispose();owner.KnownRollbacks++;
                    throw new LocalEntryPersistenceException("AssetsCommit",new IOException("Synthetic after known MySQL rollback"));
                }
                actual.Commit();
                if(fault==Fault.After)throw owner.Cause;
            }
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:10,potionCooldowns:PotionCooldowns,mySql:true);
            Freeze(f);f.MonotonicClock=new ManualClock();f.RevivalClock=()=>100000;var faults=new FaultStore(f.AssetsStore);f.RevivalStore=faults;
            await f.EnterOwner();await Ready(f);await Die(f);var prior=await Capture(f);faults.Next=fault;
            Exception? observed=null;try{await Revive(f);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(faults.Cause,observed));await f.Owner.Completion.WaitAsync(f.Token);
            Check.True(!f.Owner.Snapshot.Active);Check.True(ReferenceEquals(observed,f.Owner.UncertainCommit!.Cause));
            Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);
            Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,f.Account));Check.Equal(prior.Party,f.Party);Check.Equal(prior.Run,Run(f));
            var cold=await Cold(f);bool committed=fault==Fault.After;
            Check.Equal(committed?9L:10L,cold.Assets.Coin);Check.Equal(prior.Account.Selected!.Revision+(committed?1:0),cold.Account.Selected!.Revision);
            Check.Equal(committed?100U:0U,cold.Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(committed?0:3,cold.Account.Selected.Gameplay.PotionCooldowns.Count);
            Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Assets.Receipts.Count+(committed?1:0),cold.Assets.Receipts.Count);
            string key=$"revive:{prior.Run.RunId:N}:{prior.Run.DeathCycle}";Check.Equal(committed,cold.Assets.Receipts.ContainsKey(key));
            var durableRun=prior.Run with {Death=committed?null:prior.Run.Death,LastRevived=committed};
            Check.Equal(new LocalOculusCoinState(2,committed?(byte)1:(byte)0),LocalOculusCoinRules.Read(cold.Account,cold.Assets,prior.Party,f.Catalog.Get(2)!,durableRun));
            if(!committed)Check.Equal(prior.Database,await f.ReadMySqlImageAsync());
        }
    }

    private static readonly byte[] GuideCreate=Convert.FromHexString("08000300000041424301000000000500000006020007");
    private static readonly byte[] Wait=Convert.FromHexString("5100000002BC020401055100000001000000000000");
    private static readonly byte[] Enter25=Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000");
    private sealed class Client(Socket socket)
    {
        private ushort _sequence=4; // EnterTcp uses the first three request numbers.
        public async Task<List<WirePacket>> Request(ushort opcode,byte[] body)
        {
            ushort sequence=_sequence;_sequence+=2;await LocalEntryTests.Send(socket,opcode,body,sequence);
            ushort barrier=checked((ushort)(sequence+1));await LocalEntryTests.Send(socket,63,[],barrier);var result=new List<WirePacket>();
            while(true)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Class==1&&packet.Opcode==63&&packet.Sequence==barrier)
                {Check.Bytes([1],packet.Body);await LocalEntryTests.ReadExpected(socket,0,53,barrier);return result;}
                Check.Equal(sequence,packet.Sequence);result.Add(packet);Check.True(result.Count<128,"Oculus coin exchange exceeded bounded projection capacity");
            }
        }
    }
    private static WirePacket Only(List<WirePacket> frames,byte @class,ushort opcode)=>frames.Single(frame=>frame.Class==@class&&frame.Opcode==opcode);
    private static byte[] State(byte total,byte used)
    {byte[] body=new byte[15];BinaryPrimitives.WriteUInt32LittleEndian(body,2);body[9]=total;body[10]=used;return body;}
    private static async Task NativeReady(OculusPartyTests.Fixture f,Socket socket,Client client)
    {
        await f.EnterTcp(socket);Check.Bytes([1],Only(await client.Request(12,GuideCreate),1,12).Body);
        await client.Request(36,Wait);var armed=await client.Request(1736,[]);Check.Bytes([1],Only(armed,1,1736).Body);
        var initial=State(2,0);initial[0]=1;Check.Bytes(initial,Only(armed,0,1771).Body);
        Check.Bytes([1],Only(await client.Request(15,Convert.FromHexString("8585D7170000")),1,15).Body);
        Check.Bytes([1,3,1,0],Only(await client.Request(16,Enter25),1,16).Body);
        Check.Bytes([1],Only(await client.Request(37,new byte[8]),1,37).Body);
    }
    private static void SuccessfulRevival(List<WirePacket> frames,uint personal,byte total,byte used)
    {
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,41),(0,32),(0,14),(0,1771)}));
        Check.Bytes([1,1,0,0],frames[0].Body);Check.Bytes([1,0,1,0],frames[1].Body);Check.Equal(156,frames[2].Body.Length);
        Check.Equal(personal,BinaryPrimitives.ReadUInt32LittleEndian(frames[2].Body.AsSpan(9)));Check.Bytes(State(total,used),frames[3].Body);
    }
    private static async Task NativeContinue(OculusPartyTests.Fixture f,Client client)
    {
        await client.Request(35,LocalEntryTests.Position(700,260));
        Check.Bytes([1],Only(await client.Request(15,Convert.FromHexString("8585D7170000")),1,15).Body);
        Check.Bytes([1,3,1,0],Only(await client.Request(16,Enter25),1,16).Body);
        Check.Bytes([1],Only(await client.Request(37,new byte[8]),1,37).Body);
        Check.Equal(LocalDungeonPhase.Ready,Run(f).Phase);
    }
    private static async Task NativeCoins()
    {
        await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,sceneRooms:true,delegatedCombat:true,revivalCoins:10,mySql:true);
        Freeze(f);f.MonotonicClock=new ManualClock();long deathTimestamp=100000;f.RevivalClock=()=>deathTimestamp;
        var socket=await f.Open();var client=new Client(socket);await NativeReady(f,socket,client);var admission=Run(f);
        for(byte used=1;used<=2;used++)
        {
            await client.Request(40,new byte[6]);SuccessfulRevival(await client.Request(41,[1,0]),checked((uint)(10-used)),2,used);
            await CheckCoins(f,2,used,10-used);var prior=await Capture(f);
            var replay=await client.Request(41,[1,0]);Check.Equal(1,replay.Count);
            Check.Bytes([0,0,0],Only(replay,1,41).Body);
            await Unchanged(f,prior);
        }
        await client.Request(40,new byte[6]);var rejected=await Capture(f);var refused=await client.Request(41,[1,0]);
        Check.Equal(1,refused.Count);Check.Bytes([0,0,0],Only(refused,1,41).Body);await Unchanged(f,rejected);
        await client.Request(42,[]);await NativeContinue(f,client);await CheckCoins(f,2,2,8);
        ushort oldElite=Actor(admission,70);var old=await client.Request(39,DeathBody(oldElite,f.Account.Selected!.Id));
        Check.Equal(1,old.Count);Check.Equal((byte)1,old[0].Class);Check.Equal((ushort)39,old[0].Opcode);
        var beforeBonus=await Capture(f);ushort elite=Actor(Run(f),70);var report=DeathBody(elite,f.Account.Selected!.Id);
        var bonus=await client.Request(39,report);Check.Equal((ushort)38,bonus[0].Opcode);Check.Bytes(State(3,2),Only(bonus,0,1771).Body);
        Check.Equal(beforeBonus.Assets.Coin,(await Cold(f)).Assets.Coin);await CheckCoins(f,3,2,8);
        var granted=await Capture(f);var duplicate=await client.Request(39,report);
        Check.True(!duplicate.Any(frame=>frame.Opcode==1771));await Unchanged(f,granted);
        await client.Request(40,new byte[6]);SuccessfulRevival(await client.Request(41,[1,0]),7,3,3);await CheckCoins(f,3,3,7);
        await client.Request(40,new byte[6]);var dead=await Capture(f);deathTimestamp=checked(deathTimestamp+Stopwatch.Frequency*10L);
        var late=await client.Request(41,[1,0]);Check.Bytes([0,0,0],Only(late,1,41).Body);
        Check.True(late.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,41),(0,23),(0,24)}));
        Check.Equal((byte)81,Only(late,0,24).Body[0]);Check.Equal((byte)2,Only(late,0,24).Body[1]);
        Check.Equal(LocalDungeonState.Empty,Run(f));Check.True(f.Party.Scenes!.Parked is {Death:null});Check.Equal(LocalOculusPhase.Running,f.Party.Phase);
        Check.Equal(dead.Account.Selected!.Revision+1,f.Account.Selected!.Revision);Check.True(f.Account.Selected!.Gameplay.Progression.Hp>0);
        await CheckCoins(f,3,3,7);await NativeContinue(f,client);await CheckCoins(f,3,3,7);
        Check.Equal(admission.RunId,Run(f).RunId);Check.Equal(admission.StartedAtTimestamp,Run(f).StartedAtTimestamp);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}

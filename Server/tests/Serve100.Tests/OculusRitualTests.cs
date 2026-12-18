using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class OculusRitualTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus ritual monotonic limits floor progress twenty percent rewind and full-duration clamp use exact boundary vectors",ClockArithmetic);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus server tick expires exactly at its monotonic limit while wall-clock jumps never release entries",TickBoundary);
        yield return("Oculus C1735 before expiration forfeits and at expiration refunds counts without refunding fatigue or replaying writes",EndReasons);
        yield return("Oculus ritual discarded prepare SQL rejection and known commit-stage rollback retain every admitted fact",Rollback);
        yield return("Oculus ritual unknown COMMIT preserves its original exception retires the owner and cold-recovers only actual durable state",UnknownCommit);
        yield return("Oculus committed elite death rewinds the ritual once and native replay cannot add another reduction",CommittedEliteDeath);
        yield return("Oculus persisted C40 death survives failed ending transactions and recovers HP MP state and return barrier with each committed forfeit or timeout",DeadPlayerEnding);
    }

    private static DateTimeOffset At(int day,int hour=12)=>new(2026,10,day,hour,0,0,TimeSpan.FromHours(8));
    private sealed class ManualClock:TimeProvider
    {
        public long Timestamp {get;set;}=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Timestamp;
    }
    private static Task ClockArithmetic()
    {
        var state=new LocalOculusRitualState(1000,1000,1200,[]);
        foreach(var vector in new[]{(At:1000L,Remaining:1_200_000L,Percent:0L),
            (At:1001L,Remaining:1_199_999L,Percent:0L),(At:12999L,Remaining:1_188_001L,Percent:0L),
            (At:13000L,Remaining:1_188_000L,Percent:1L),(At:1_200_999L,Remaining:1L,Percent:99L),
            (At:1_201_000L,Remaining:0L,Percent:100L),(At:long.MaxValue,Remaining:0L,Percent:100L)})
        {
            Check.Equal(vector.Remaining,LocalOculusRitualRules.Remaining(state,vector.At));
            Check.Equal(vector.Percent,(long)LocalOculusRitualRules.Progress(state,vector.At));
        }
        var twenty=new LocalOculusRitualReduction(402,70,"synthetic-death-a",20,601000);
        Check.Equal(840000L,LocalOculusRitualRules.Remaining(state with {Reductions=[twenty]},601000));
        Check.Equal(30L,(long)LocalOculusRitualRules.Progress(state with {Reductions=[twenty]},601000));
        var early=twenty with {AtTimestamp=121000};
        Check.Equal(1_200_000L,LocalOculusRitualRules.Remaining(state with {Reductions=[early]},121000));
        Check.Equal(1_199_000L,LocalOculusRitualRules.Remaining(state with {Reductions=[early]},122000));
        Check.Equal(1L,LocalOculusRitualRules.Remaining(new(0,10000,1,[]),9999));
        foreach(var invalid in new[]{state with {StartedAt=-1},state with {Frequency=0},state with {LimitSeconds=0},
            state with {LimitSeconds=86401},state with {Reductions=default},
            state with {Reductions=Enumerable.Repeat(twenty,129).ToImmutableArray()}})
            Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(invalid,601000));
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state,999));
        foreach(var reduction in new[]{twenty with {Actor=401},twenty with {Monster=0},twenty with {Percent=0},
            twenty with {Percent=101},twenty with {DeathKey=""},twenty with {DeathKey=new('x',257)},
            twenty with {AtTimestamp=999},twenty with {AtTimestamp=601001}})
            Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state with {Reductions=[reduction]},601000));
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state with {Reductions=[twenty,twenty with {DeathKey="other"}]},601000));
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state with {Reductions=[twenty,twenty with {Actor=403}]},601000));
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state with {Reductions=[twenty,
            twenty with {Actor=403,DeathKey="synthetic-death-b",AtTimestamp=600999}]},601000));
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.Remaining(state with {Reductions=[twenty with {AtTimestamp=1_201_000}]},1_201_000));
        return Task.CompletedTask;
    }

    private static async Task Ready(OculusPartyTests.Fixture f,GameSession owner,ushort mode=2)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        Check.Equal(LocalEntryStatus.OculusAreaChanged,((LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token)).Outcome!).Status);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        uint dungeon=mode==6?100002669U:400000389U;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!).Result);
        Check.Equal(LocalOculusPhase.Running,f.Party.Phase);Check.True(f.Party.Ritual is not null);
    }
    private static async Task<LocalOculusOutcome> Fail(OculusPartyTests.Fixture f,GameSession owner)
        =>(LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusFailCommand(),f.Token)).Outcome!;
    private static async Task<LocalOculusOutcome> Tick(OculusPartyTests.Fixture f,GameSession owner,Guid? run=null)
        =>(LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusClockCommand(run??f.Party.PartyId),f.Token)).Outcome!;
    private static LocalOculusEntryEndReceipt End(LocalAssetsSnapshot assets,Guid run)
        =>JsonSerializer.Deserialize<LocalOculusEntryEndReceipt>(assets.Receipts[LocalOculusEntryRules.EndKey(run)].Input)!;
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Cold(OculusPartyTests.Fixture f,LocalAccountSnapshot source)
    {
        var store=await f.ColdMySqlStoreAsync();var account=await store.ReadLocalEntryAsync(source.OwnerGuid,source.Epoch,f.Token);
        return(account,await store.ReadAssetsAsync(account,f.Token));
    }
    private static void Used(LocalAssetsSnapshot assets,DateTimeOffset now,byte daily,byte weekly)
    {var counts=LocalOculusEntryRules.Read(assets,now);Check.Equal(daily,counts.DailyUsed);Check.Equal(weekly,counts.WeeklyUsed);}
    private sealed record Prior(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalOculusState Party,LocalDungeonState Run,string Database);
    private static async Task<Prior> Capture(OculusPartyTests.Fixture f,GameSession owner)
        =>new(f.Account,await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token),f.Party,owner.Snapshot.Get<LocalDungeonState>()!,await f.ReadMySqlImageAsync());
    private static async Task Unchanged(OculusPartyTests.Fixture f,GameSession owner,Prior prior)
    {
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,owner.Snapshot.Get<LocalAccountSnapshot>()!));
        Check.True(LocalItemRules.SameAssets(prior.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(prior.Party,owner.Snapshot.Get<LocalOculusState>()!);Check.Equal(prior.Run,owner.Snapshot.Get<LocalDungeonState>()!);
        Check.Equal(prior.Database,await f.ReadMySqlImageAsync());var cold=await Cold(f,prior.Account);
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,cold.Account));Check.True(LocalItemRules.SameAssets(prior.Assets,cold.Assets));
        Check.Equal(prior.Assets.Revision,cold.Assets.Revision);
    }

    private static async Task TickBoundary()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);var time=new ManualClock();f.MonotonicClock=time;
        var owner=await f.EnterOwner();await Ready(f,owner);var prior=await Capture(f,owner);long start=f.Party.Ritual!.StartedAt;
        Check.Equal(time.Timestamp,start);Used(prior.Assets,f.Clock,1,1);
        Check.Equal(LocalOculusStatus.ClockIgnored,(await Tick(f,owner,Guid.NewGuid())).Result);await Unchanged(f,owner,prior);
        f.Clock=At(25);Check.Equal(LocalOculusStatus.ClockIgnored,(await Tick(f,owner)).Result);await Unchanged(f,owner,prior);
        Check.True(!prior.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(prior.Run.RunId)));
        Used((await Cold(f,prior.Account)).Assets,At(18),1,1);f.Clock=At(18);
        time.Timestamp=start+1;Check.Equal(LocalOculusStatus.ClockIgnored,(await Tick(f,owner)).Result);
        time.Timestamp=start+1_199_999;var before=await Tick(f,owner);Check.Equal(LocalOculusStatus.RitualUpdated,before.Result);
        Check.Equal((byte)99,f.Party.PrayerProgress);Check.Equal(prior.Account.Selected!.Revision,f.Account.Selected!.Revision);
        Check.Equal(prior.Database,await f.ReadMySqlImageAsync());Used((await Cold(f,prior.Account)).Assets,f.Clock,1,1);
        time.Timestamp++;var expired=await Tick(f,owner);Check.Equal(LocalOculusStatus.TimedOut,expired.Result);Check.True(expired.Apply);
        Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);Check.Equal((byte)100,f.Party.PrayerProgress);
        Check.Equal(LocalDungeonState.Empty,owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
        var cold=await Cold(f,f.Account);Used(cold.Assets,f.Clock,0,0);Check.Equal(prior.Assets.Receipts.Count+1,cold.Assets.Receipts.Count);
        Check.Equal(LocalOculusEntryEndReason.Timeout,End(cold.Assets,prior.Run.RunId).Reason);
        var ended=await Capture(f,owner);Check.Equal(LocalOculusStatus.ClockIgnored,(await Tick(f,owner,prior.Run.RunId)).Result);
        await Unchanged(f,owner,ended);
    }

    private static async Task EndReasons()
    {
        foreach(bool expired in new[]{false,true})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);var time=new ManualClock();f.MonotonicClock=time;
            var owner=await f.EnterOwner();await Ready(f,owner);var prior=await Capture(f,owner);
            time.Timestamp=f.Party.Ritual!.StartedAt+1_200_000-(expired?0:1);
            var result=await Fail(f,owner);Check.Equal(expired?LocalOculusStatus.TimedOut:LocalOculusStatus.Failed,result.Result);Check.True(result.Apply);
            Check.Equal(LocalDungeonState.Empty,owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
            Check.Equal(prior.Account.Selected!.Gameplay.Progression.Fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Account.Selected!.Revision+1,f.Account.Selected!.Revision);
            var cold=await Cold(f,f.Account);Used(cold.Assets,f.Clock,expired?(byte)0:(byte)1,expired?(byte)0:(byte)1);
            var end=End(cold.Assets,prior.Run.RunId);Check.Equal(expired?LocalOculusEntryEndReason.Timeout:LocalOculusEntryEndReason.Forfeit,end.Reason);
            Check.Equal(expired,end.Proof.Expired);Check.Equal(expired?0L:1L,end.Proof.RemainingMilliseconds);
            Check.Equal(prior.Assets.Receipts.Count+1,cold.Assets.Receipts.Count);
            foreach(var receipt in prior.Assets.Receipts)Check.True(LocalItemRules.SameReceipt(receipt.Value,cold.Assets.Receipts[receipt.Key]));
            var ended=await Capture(f,owner);time.Timestamp+=10000;
            Check.Equal(LocalOculusStatus.FailReplay,(await Fail(f,owner)).Result);await Unchanged(f,owner,ended);
        }
    }

    private sealed class UnusedExecutor:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>throw new InvalidOperationException("Unexpected ritual fallback");}
    private static async Task Rollback()
    {
        foreach(string fault in new[]{"discard","prepare","commit"})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);var time=new ManualClock();f.MonotonicClock=time;
            var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await Ready(f,owner);time.Timestamp=f.Party.Ritual!.StartedAt+1_200_000;
            if(fault=="prepare")await InstallReceiptFault(f,"reject_ritual_prepare","synthetic ritual preparation rollback");
            var prior=await Capture(f,owner);
            if(faults is not null)faults.Next=Fault.KnownRollback;
            try
            {
                if(fault=="discard")
                {
                    var executor=new LocalOculusExecutor(f.EntryStore,f.Catalog,new UnusedExecutor(),true,()=>f.Clock,f.AdmissionStore,time);
                    var effect=await executor.ExecuteAsync(new LocalOculusFailCommand(),new(owner.Id,owner.Snapshot),f.Token);
                    Check.True(effect.Prepared is not null);var prepared=effect.Prepared!;
                    try{Check.Equal(LocalOculusStatus.TimedOut,((LocalOculusOutcome)prepared.Success.Outcome!).Result);}
                    finally{prepared.Dispose();prepared.Dispose();}
                }
                else Check.Equal(LocalOculusStatus.Rejected,(await Fail(f,owner)).Result);
                Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);await Unchanged(f,owner,prior);
                if(faults is not null)AssertKnownRollback(faults);
            }
            finally
            {
                if(fault=="prepare")await f.ExecuteMySqlAsync("DROP TRIGGER reject_ritual_prepare");
            }
            Check.Equal(LocalOculusStatus.TimedOut,(await Fail(f,owner)).Result);
            Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);Used((await Cold(f,f.Account)).Assets,f.Clock,0,0);
        }
    }

    private static Task InstallReceiptFault(OculusPartyTests.Fixture f,string trigger,string message)=>f.ExecuteMySqlAsync($"""
        CREATE TRIGGER {trigger} BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
        BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='{message}';
        END IF; END
        """);
    private static void AssertKnownRollback(FaultStore faults)
    {
        Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);Check.Equal(1,faults.KnownRollbacks);
    }
    private enum Fault { None,Before,After,KnownRollback }
    private sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals,KnownRollbacks;
        public IOException Cause {get;}=new("Synthetic uncertain Oculus ritual COMMIT");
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
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                owner.Calls++;
                if(fault==Fault.Before)throw owner.Cause;
                if(fault==Fault.KnownRollback)
                {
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
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);var time=new ManualClock();f.MonotonicClock=time;
            var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await Ready(f,owner);var prior=await Capture(f,owner);
            time.Timestamp=f.Party.Ritual!.StartedAt+1_200_000;faults.Calls=0;faults.Disposals=0;faults.Next=fault;
            Exception? observed=null;try{await Fail(f,owner);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(faults.Cause,observed));await owner.Completion.WaitAsync(f.Token);
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);
            Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,owner.Snapshot.Get<LocalAccountSnapshot>()!));
            Check.Equal(prior.Party,owner.Snapshot.Get<LocalOculusState>()!);Check.Equal(prior.Run,owner.Snapshot.Get<LocalDungeonState>()!);
            Check.True(LocalItemRules.SameAssets(prior.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            var cold=await Cold(f,prior.Account);bool committed=fault==Fault.After;
            Check.Equal(prior.Account.Selected!.Revision+(committed?1:0),cold.Account.Selected!.Revision);
            Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Assets.Receipts.Count+(committed?1:0),cold.Assets.Receipts.Count);
            Used(cold.Assets,f.Clock,committed?(byte)0:(byte)1,committed?(byte)0:(byte)1);
            Check.Equal(committed,cold.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(prior.Run.RunId)));
            if(!committed)Check.Equal(prior.Database,await f.ReadMySqlImageAsync());
            await owner.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(owner.Id,f.Token);owner=await f.EnterOwner();
            if(committed){await Ready(f,owner,6);Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);}
            else
            {
                Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(6,8,[65],7,true),f.Token)).Outcome!).Result);
                await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
                await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token);await owner.SubmitAsync(new LocalDungeonSelectCommand(100002669),f.Token);
                Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonEnterCommand(100002669,true,0){Difficulty=4},f.Token)).Outcome!).Result);
            }
            var recovered=await Cold(f,f.Account);Used(recovered.Assets,f.Clock,1,1);
        }
    }

    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;}
    private static async Task CommittedEliteDeath()
    {
        await using var f=await OculusPartyTests.Fixture.Create(mySql:true);await f.EnterOwner();var account=f.Account;
        var assets=await f.AssetsStore.ReadAssetsAsync(account,f.Token);var original=f.Catalog.Get(2)!;
        var room=new LocalDungeonRoom(0,0,200,[new(70,100,0),new(50,100,3)]);
        var definition=original.Dungeon with {Start=room,Rooms=[room],ResourceHash=new('F',64),DisableExperience=true,DisableDrops=true,DisableClearReward=true};
        var mode=original with {Dungeon=definition,Rules=original.Rules with {KillTimeoverBonuses=[new(70,20)]}};
        var party=new LocalOculusState(account.OwnerGuid,account.Epoch,account.Selected!.Id,1,Guid.NewGuid(),1,2,
            LocalOculusPhase.Starting,8,[65],7,mode.SourceHash){Members=[account.Selected!.Id]};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,-63,
            [definition.Id],definition,7){RunId=party.PartyId,ActorFirst=402,Room=room,StartedAtTimestamp=1000,RewardLevel=100};
        var admission=LocalOculusEntryRules.Plan(account,assets,party,mode,run,f.Clock);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(account,assets,admission.Character,admission.Assets,f.Token))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        party=party with {Phase=LocalOculusPhase.Running,Ritual=LocalOculusRitualRules.Start(mode,1000,1000)};
        run=run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,402);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),account.Selected!.Id);body[30]=1;
        var report=new LocalDungeonDeathCommand(402,account.Selected!.Id,body.ToImmutableArray());
        var combat=new LocalDungeonCombatExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new UnusedExecutor(),true);
        var effect=await combat.ExecuteAsync(report,Context(),f.Token);Check.True(effect.Prepared is not null);
        LocalDungeonCombatOutcome accepted;
        using(var prepared=effect.Prepared!)
        {
            accepted=(LocalDungeonCombatOutcome)prepared.Success.Outcome!;Check.Equal(LocalDungeonCombatStatus.Accepted,accepted.Result);
            Check.True(prepared.Commit() is null);
        }
        account=accepted.Account;assets=accepted.Assets!;run=accepted.Run;
        var cold=await Cold(f,account);Check.True(LocalItemRules.SameAssets(assets,cold.Assets));
        _=LocalDungeonCombatRules.ReadCommittedDeath(cold.Account,cold.Assets,run,room,402);
        var reduced=LocalOculusRitualRules.CommittedDeath(party,mode,accepted,601000,1000)!;
        Check.Equal(1,reduced.Ritual!.Reductions.Length);Check.Equal(840000L,LocalOculusRitualRules.Remaining(reduced.Ritual,601000));
        var proof=LocalOculusRitualRules.Proof(account,assets,reduced,mode,run,601000,1000);Check.Equal(840000L,proof.RemainingMilliseconds);
        var replay=await combat.ExecuteAsync(report,Context(),f.Token);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)replay.Outcome!).Result);
        Check.True(LocalOculusRitualRules.CommittedDeath(reduced,mode,(LocalDungeonCombatOutcome)replay.Outcome!,601000,1000) is null);
        Check.Equal(1,reduced.Ritual!.Reductions.Length);
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.CommittedDeath(reduced,mode,accepted,601000,1000));
        string key=LocalDungeonCombatRules.DeathKey(run,room,402);
        Check.Throws<InvalidDataException>(()=>LocalOculusRitualRules.CommittedDeath(party,mode,accepted with {Assets=assets with {Receipts=assets.Receipts.Remove(key)}},601000,1000));
    }

    private static async Task DeadPlayerEnding()
    {
        foreach(bool expired in new[]{false,true})
        foreach(string fault in new[]{"prepare","commit"})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);var time=new ManualClock();f.MonotonicClock=time;
            var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await Ready(f,owner);
            var loaded=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token)).Outcome!;
            Check.Equal(LocalDungeonStatus.Loaded,loaded.Result);Check.Equal(LocalDungeonPhase.Ready,loaded.Run.Phase);
            var death=(LocalRevivalOutcome)(await owner.SubmitAsync(new LocalPlayerDeathCommand(0,0,0),f.Token)).Outcome!;
            Check.Equal(LocalRevivalStatus.Dead,death.Result);Check.True(death.Apply);
            Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);Check.True(death.Run.Death is not null);
            var dead=await Capture(f,owner);var durableDeath=await Cold(f,dead.Account);
            Check.Equal(0U,durableDeath.Account.Selected!.Gameplay.Progression.Hp);
            Check.True(LocalAssetsRules.SameAccountFacts(dead.Account,durableDeath.Account));
            string deathKey=$"death:{dead.Run.RunId:N}:{dead.Run.DeathCycle}";
            Check.True(durableDeath.Assets.Receipts.ContainsKey(deathKey));
            var deathReceipt=durableDeath.Assets.Receipts[deathKey];Used(durableDeath.Assets,f.Clock,1,1);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
            time.Timestamp=f.Party.Ritual!.StartedAt+(expired?1_200_000:1_199_999);
            if(fault=="prepare")await InstallReceiptFault(f,"reject_dead_ritual_prepare","synthetic dead ritual preparation rollback");
            var beforeFailure=await Capture(f,owner);
            if(faults is not null)faults.Next=Fault.KnownRollback;
            try
            {
                var rejected=expired?await Tick(f,owner):await Fail(f,owner);
                Check.Equal(LocalOculusStatus.Rejected,rejected.Result);Check.True(!rejected.Apply);
                await Unchanged(f,owner,beforeFailure);Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
                Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Hp);
                Check.True(owner.Snapshot.Get<LocalDungeonState>()!.Death is not null);
                Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
                if(faults is not null)AssertKnownRollback(faults);
            }
            finally
            {
                if(fault=="prepare")await f.ExecuteMySqlAsync("DROP TRIGGER reject_dead_ritual_prepare");
            }
            var result=expired?await Tick(f,owner):await Fail(f,owner);
            Check.Equal(expired?LocalOculusStatus.TimedOut:LocalOculusStatus.Failed,result.Result);Check.True(result.Apply);
            var alive=f.Account.Selected!;var expectedHp=checked((uint)dead.Account.Selected!.Stats.Get("hp_max"));
            var expectedMp=checked((uint)dead.Account.Selected!.Stats.Get("mp_max"));
            Check.True(expectedHp>0&&expectedMp>0);
            Check.Equal(expectedHp,alive.Gameplay.Progression.Hp);Check.Equal(expectedMp,alive.Gameplay.Progression.Mp);
            Check.Equal((byte)0,alive.State);Check.Equal(dead.Account.Selected!.Revision+1,alive.Revision);
            Check.Equal(dead.Account.Selected!.Gameplay.Progression.Fatigue,alive.Gameplay.Progression.Fatigue);
            Check.Equal(LocalDungeonState.Empty,owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
            var recovery=owner.Snapshot.Get<LocalTownRecovery>()!;Check.True(recovery is not null&&recovery.Current(f.Account));
            Check.Equal(dead.Run.RunId,recovery!.RunId);Check.True(!recovery!.SelectorOnly);
            Check.Equal(recovery,result.StateChanges.OfType<LocalTownRecovery>().Single());
            Check.True(result.StateChanges.OfType<LocalAccountSnapshot>().Single().Selected!.Gameplay.Progression.Hp>0);
            var cold=await Cold(f,f.Account);Check.True(LocalAssetsRules.SameAccountFacts(f.Account,cold.Account));
            Check.Equal(expectedHp,cold.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(expectedMp,cold.Account.Selected!.Gameplay.Progression.Mp);
            Check.Equal((byte)0,cold.Account.Selected!.State);Check.Equal(alive.Gameplay.Progression.Fatigue,cold.Account.Selected!.Gameplay.Progression.Fatigue);
            Used(cold.Assets,f.Clock,expired?(byte)0:(byte)1,expired?(byte)0:(byte)1);
            Check.Equal(dead.Assets.Receipts.Count+1,cold.Assets.Receipts.Count);
            Check.True(LocalItemRules.SameReceipt(deathReceipt,cold.Assets.Receipts[deathKey]));
            Check.Equal(expired?LocalOculusEntryEndReason.Timeout:LocalOculusEntryEndReason.Forfeit,End(cold.Assets,dead.Run.RunId).Reason);
            long revision=alive.Revision;var confirmed=(LocalTownRecoveryOutcome)(await owner.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),f.Token)).Outcome!;
            Check.True(confirmed.Restored);Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
            Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(revision,(await Cold(f,f.Account)).Account.Selected!.Revision);
        }
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class OculusEntryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Oculus unlimited admission exceeds byte counters preserves history fatigue and weekly guide bindings",Unlimited);}
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        foreach(var test in CountdownCases())yield return test;
        yield return("Oculus audited offline daily credit preserves admission proofs rewards bindings and next native entry limits",OfflineCreditRoundTrip);
        yield return("Oculus offline credit rejects duplicate source stale periods tampered admission and malformed maintenance facts",OfflineCreditRejected);
        yield return("Oculus C16 MySQL entry atomically saves fatigue shared counters and three receipts before loading replay and cold read",AdmissionAndReplay);
        yield return("Oculus C16 shared guide single day06 Thursday06 limits survive reconnect and clock rollback",PeriodBoundaries);
        yield return("Oculus C16 discarded prepare SQL fault and known commit-stage rollback preserve every prior fact",Rollback);
        yield return("Oculus C16 uncertain before and after MySQL COMMIT retire the owner and recover only actual durable facts",UnknownCommit);
        yield return("Oculus C16 rejects changed resources options malicious prepared proof and an old owner without another admission",RefusalsAndLease);
    }

    private static DateTimeOffset At(int day,int hour=12,int minute=0)
        =>new(2026,10,day,hour,minute,0,TimeSpan.FromHours(8));
    private static uint Dungeon(ushort mode)=>mode switch {2=>400000389,6=>100002669,_=>100000007};
    private static LocalDungeonEnterCommand Request(ushort mode=2)=>new(Dungeon(mode),true,0){Difficulty=4};
    private static async Task<LocalDungeonOutcome> Enter(GameSession owner,LocalDungeonEnterCommand? request=null,CancellationToken token=default)
        =>(LocalDungeonOutcome)(await owner.SubmitAsync(request??Request(),token)).Outcome!;
    private static async Task Ready(OculusPartyTests.Fixture f,GameSession owner,ushort mode=2,bool exhausted=false)
    {
        var created=(LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65,66,67],7,true),f.Token)).Outcome!;
        Check.Equal(LocalOculusStatus.Created,created.Result);
        var moved=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token)).Outcome!;
        Check.Equal(LocalEntryStatus.OculusAreaChanged,moved.Status);
        var armed=(LocalOculusOutcome)(await owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!;
        Check.Equal(exhausted?LocalOculusStatus.Rejected:LocalOculusStatus.StartArmed,armed.Result);
        if(exhausted)
        {
            Check.Equal("Oculus shared daily or weekly entry limit is exhausted",armed.Reason);
            Check.Equal(LocalOculusPhase.Recruiting,f.Party.Phase);
            return;
        }
        var selected=(LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonSelectCommand(Dungeon(mode)),f.Token)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged,selected.Result);
        Check.Equal(armed.Party!.PartyId,selected.Run.RunId);
    }
    private static async Task<GameSession> Reconnect(OculusPartyTests.Fixture f)
    {
        var previous=f.Owner;await previous.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(previous.Id,f.Token);
        return await f.EnterOwner();
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Cold(OculusPartyTests.Fixture f,LocalAccountSnapshot expected)
    {
        var store=await f.ColdMySqlStoreAsync();
        var account=await store.ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,f.Token);
        return(account,await store.ReadAssetsAsync(account,f.Token));
    }
    private static void AssetsEqual(LocalAssetsSnapshot expected,LocalAssetsSnapshot actual)
    {
        Check.True(LocalItemRules.SameAssets(expected,actual));
        Check.Equal(expected.Owner,actual.Owner);Check.Equal(expected.Epoch,actual.Epoch);
        Check.Equal(expected.CharacterId,actual.CharacterId);Check.Equal(expected.Revision,actual.Revision);
        Check.Equal(expected.LastMove,actual.LastMove);
    }
    private static void Counts(LocalAssetsSnapshot assets,DateTimeOffset now,long day,long week,int daily,int weekly)
    {
        var counts=LocalOculusEntryRules.Read(assets,now);
        Check.Equal(day,counts.Day);Check.Equal(week,counts.Week);
        Check.Equal((long)daily,(long)counts.DailyUsed);Check.Equal((long)weekly,(long)counts.WeeklyUsed);
    }
    private sealed record Prior(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalAssetsSnapshot? PublishedAssets,
        LocalOculusState Party,LocalDungeonState Selector,LocalDungeonActorSpace? Space,string Database);
    private static async Task<Prior> Capture(OculusPartyTests.Fixture f,GameSession owner)
        =>new(f.Account,await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token),owner.Snapshot.Get<LocalAssetsSnapshot>(),
            owner.Snapshot.Get<LocalOculusState>()!,owner.Snapshot.Get<LocalDungeonState>()!,
            owner.Snapshot.Get<LocalDungeonActorSpace>(),await f.ReadMySqlImageAsync());
    private static async Task Unchanged(OculusPartyTests.Fixture f,GameSession owner,Prior prior)
    {
        Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,owner.Snapshot.Get<LocalAccountSnapshot>()!));
        Check.True(ReferenceEquals(prior.PublishedAssets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        Check.Equal(prior.Party,owner.Snapshot.Get<LocalOculusState>()!);
        Check.Equal(prior.Selector,owner.Snapshot.Get<LocalDungeonState>()!);
        Check.Equal(prior.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
        Check.Equal(prior.Database,await f.ReadMySqlImageAsync());
        var cold=await Cold(f,prior.Account);Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,cold.Account));
        AssetsEqual(prior.Assets,cold.Assets);
    }

    private static async Task AdmissionAndReplay()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
            var owner=await f.EnterOwner();await Ready(f,owner,mode);var prior=await Capture(f,owner);
            Check.Equal((ushort)60,prior.Account.Selected!.Gameplay.Progression.Fatigue);
            var result=await Enter(owner,Request(mode),f.Token);
            Check.Equal(LocalDungeonStatus.EntryStarted,result.Result);Check.True(result.Apply);
            Check.Equal(LocalDungeonPhase.Loading,result.Run.Phase);Check.Equal(prior.Party.PartyId,result.Run.RunId);
            Check.Equal(Dungeon(mode),result.Run.Definition!.Id);Check.Equal((byte)4,result.Run.Definition.Difficulty);
            Check.Equal(LocalOculusPhase.Running,owner.Snapshot.Get<LocalOculusState>()!.Phase);
            Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Account.Selected.Revision+1,f.Account.Selected.Revision);
            Check.Equal(prior.Account.Selected.Town,f.Account.Selected.Town);Check.Equal(prior.Account.Selected.Area,f.Account.Selected.Area);
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(prior.Assets.Receipts.Count+3,assets.Receipts.Count);
            Counts(assets,f.Clock,20261018,20261015,1,1);
            foreach(var receipt in assets.Receipts.Where(pair=>!prior.Assets.Receipts.ContainsKey(pair.Key)).Select(pair=>pair.Value))
            {
                Check.Equal(assets.Revision,receipt.Revision);Check.True(receipt.Grants.IsEmpty);
                Check.True(!string.IsNullOrWhiteSpace(receipt.Input)&&!string.IsNullOrWhiteSpace(receipt.Result));
                var missing=assets with {Receipts=assets.Receipts.Remove(receipt.Key)};
                Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(missing,f.Clock));
                var inconsistent=assets with {Receipts=assets.Receipts.SetItem(receipt.Key,receipt with {Revision=receipt.Revision+1})};
                Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(inconsistent,f.Clock));
            }
            var committed=await Capture(f,owner);var replay=await Enter(owner,Request(mode),f.Token);
            Check.Equal(LocalDungeonStatus.EntryReplay,replay.Result);Check.True(!replay.Apply);
            await Unchanged(f,owner,committed);
            var cold=await Cold(f,f.Account);AssetsEqual(assets,cold.Assets);
            Check.Equal((ushort)30,cold.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.True(LocalAssetsRules.SameAccountFacts(f.Account,cold.Account));
        }
    }

    private static async Task PeriodBoundaries()
    {
        foreach(var (instant,day,week) in new (DateTimeOffset,long,long)[]
        {
            (At(20,5,59),20261019,20261015),(At(20,6),20261020,20261015),
            (At(22,5,59),20261021,20261015),(At(22,6),20261022,20261022),
            (new(2026,10,21,22,0,0,TimeSpan.Zero),20261022,20261022)
        })
        {
            var period=LocalOculusEntryRules.Periods(instant);Check.Equal(day,period.Day);Check.Equal(week,period.Week);
        }
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
        f.Clock=At(20,5,59);var owner=await f.EnterOwner();await Ready(f,owner);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(owner,token:f.Token)).Result);
        var first=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Counts(first,f.Clock,20261019,20261015,1,1);
        Check.Equal((ushort)126,f.Account.Selected!.Gameplay.Progression.Fatigue);
        owner=await Reconnect(f);await Ready(f,owner,6,exhausted:true);var prior=await Capture(f,owner);
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,Request(6),f.Token)).Result);await Unchanged(f,owner,prior);
        f.Clock=At(20,6);owner=await Reconnect(f);await Ready(f,owner,6);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(owner,Request(6),f.Token)).Result);
        var second=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Counts(second,f.Clock,20261020,20261015,1,2);
        Check.Equal(first.Receipts.Count+3,second.Receipts.Count);
        Check.Equal((ushort)126,f.Account.Selected!.Gameplay.Progression.Fatigue);
        foreach(var exhausted in new[]{At(21,6),At(22,5,59)})
        {
            f.Clock=exhausted;owner=await Reconnect(f);await Ready(f,owner,exhausted:true);prior=await Capture(f,owner);
            Counts(prior.Assets,f.Clock,20261021,20261015,0,2);
            Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,token:f.Token)).Result);await Unchanged(f,owner,prior);
        }
        f.Clock=At(22,6);owner=await Reconnect(f);await Ready(f,owner);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(owner,token:f.Token)).Result);
        var nextWeek=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Counts(nextWeek,f.Clock,20261022,20261022,1,1);
        Check.Equal(second.Receipts.Count+3,nextWeek.Receipts.Count);
        f.Clock=At(21);owner=await Reconnect(f);await Ready(f,owner,6,exhausted:true);prior=await Capture(f,owner);
        Counts(prior.Assets,f.Clock,20261022,20261022,1,1);
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,Request(6),f.Token)).Result);await Unchanged(f,owner,prior);
    }

    private sealed class UnusedExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Oculus admission unexpectedly escaped its special-channel owner");
    }
    private static LocalOculusExecutor Direct(OculusPartyTests.Fixture f,ILocalOculusCatalog? catalog=null)
        =>new(f.EntryStore,catalog??f.Catalog,new UnusedExecutor(),true,()=>f.Clock,f.AdmissionStore,f.MonotonicClock);
    private static async Task Rollback()
    {
        foreach(string fault in new[]{"discard","prepare","commit"})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
            var faults=fault=="commit"?new FaultStore(f.AssetsStore):null;
            if(faults is not null)f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await Ready(f,owner);
            if(fault=="prepare")await InstallPrepareFault(f,"synthetic Oculus admission rollback");
            if(faults is not null)faults.Next=Fault.KnownRollback;
            var prior=await Capture(f,owner);
            try
            {
                if(fault=="discard")
                {
                    var effect=await Direct(f).ExecuteAsync(Request(),new(owner.Id,owner.Snapshot),f.Token);
                    Check.True(effect.Prepared is not null);var prepared=effect.Prepared!;
                    try{Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)prepared.Success.Outcome!).Result);}
                    finally{prepared.Dispose();prepared.Dispose();}
                }
                else Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,token:f.Token)).Result);
                Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);await Unchanged(f,owner,prior);
                if(faults is not null)AssertKnownRollback(faults);
            }
            finally
            {
                if(fault=="prepare")await f.ExecuteMySqlAsync("DROP TRIGGER reject_oculus_prepare");
            }
            Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(owner,token:f.Token)).Result);
            Check.Equal((ushort)30,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Counts(owner.Snapshot.Get<LocalAssetsSnapshot>()!,f.Clock,20261018,20261015,1,1);
        }
    }

    private static Task InstallPrepareFault(OculusPartyTests.Fixture f,string message)=>f.ExecuteMySqlAsync($"""
        CREATE TRIGGER reject_oculus_prepare BEFORE UPDATE ON local_entry_characters FOR EACH ROW
        BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='{message}';
        END IF; END
        """);
    private static void AssertKnownRollback(FaultStore faults)
    {
        Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);Check.Equal(1,faults.KnownRollbacks);
    }
    private enum Fault { None,Before,After,Corrupt,KnownRollback }
    private sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals,KnownRollbacks;
        public IOException Cause {get;}=new("Synthetic uncertain Oculus admission COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;
            return new Write(this,write,fault);
        }
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount
            {
                get
                {
                    var proposed=actual.ProposedAccount;if(fault!=Fault.Corrupt)return proposed;
                    var selected=proposed.Selected!;
                    var changed=selected with {Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with
                        {Fatigue=checked((ushort)(selected.Gameplay.Progression.Fatigue+1))}}};
                    return proposed with {Selected=changed,Characters=proposed.Characters.Select(character=>character.Id==changed.Id?changed:character).ToImmutableArray()};
                }
            }
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                owner.Calls++;
                if(fault==Fault.Before)throw owner.Cause;
                if(fault==Fault.KnownRollback)
                {
                    // Dispose the real prepared write before reporting a definite failure.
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
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
            var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;
            var owner=await f.EnterOwner();await Ready(f,owner);var prior=await Capture(f,owner);faults.Next=fault;
            Exception? observed=null;try{await Enter(owner,token:f.Token);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(faults.Cause,observed));await owner.Completion.WaitAsync(f.Token);
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,faults.Calls);Check.Equal(1,faults.Disposals);
            Check.True(LocalAssetsRules.SameAccountFacts(prior.Account,owner.Snapshot.Get<LocalAccountSnapshot>()!));
            Check.Equal(prior.Party,owner.Snapshot.Get<LocalOculusState>()!);Check.Equal(prior.Selector,owner.Snapshot.Get<LocalDungeonState>()!);
            Check.Equal(prior.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
            Check.True(ReferenceEquals(prior.PublishedAssets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            var cold=await Cold(f,prior.Account);bool committed=fault==Fault.After;
            Check.Equal(prior.Account.Selected!.Revision+(committed?1:0),cold.Account.Selected!.Revision);
            Check.Equal((ushort)(committed?30:60),cold.Account.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Assets.Receipts.Count+(committed?3:0),cold.Assets.Receipts.Count);
            Counts(cold.Assets,f.Clock,20261018,20261015,committed?1:0,committed?1:0);
            if(!committed){Check.Equal(prior.Database,await f.ReadMySqlImageAsync());AssetsEqual(prior.Assets,cold.Assets);}
            owner=await Reconnect(f);await Ready(f,owner,6,exhausted:committed);
            Check.Equal(committed?LocalDungeonStatus.Rejected:LocalDungeonStatus.EntryStarted,(await Enter(owner,Request(6),f.Token)).Result);
            var restored=await Cold(f,f.Account);Counts(restored.Assets,f.Clock,20261018,20261015,1,1);
            Check.Equal((ushort)30,restored.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(prior.Assets.Receipts.Count+3,restored.Assets.Receipts.Count);
        }
    }

    private sealed class ChangedCatalog(ILocalOculusCatalog actual):ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes=>actual.Modes.Select(mode=>mode with {SourceHash=new('F',64)}).ToImmutableArray();
        public LocalOculusModeDefinition? Get(ushort mode)=>Modes.FirstOrDefault(row=>row.Mode==mode);
    }
    private static async Task RefusalsAndLease()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,mySql:true);
        var faults=new FaultStore(f.AssetsStore);f.AdmissionStore=faults;
        var owner=await f.EnterOwner();await Ready(f,owner);var prior=await Capture(f,owner);
        foreach(var request in new[]{Request(6),Request() with {Difficulty=3},new LocalDungeonEnterCommand(Dungeon(2),false,0){Difficulty=4}})
        {Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,request,f.Token)).Result);await Unchanged(f,owner,prior);}
        var changed=await Direct(f,new ChangedCatalog(f.Catalog)).ExecuteAsync(Request(),new(owner.Id,owner.Snapshot),f.Token);
        Check.True(changed.Prepared is null);Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)changed.Outcome!).Result);
        await Unchanged(f,owner,prior);
        faults.Next=Fault.Corrupt;
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(owner,token:f.Token)).Result);
        Check.Equal(0,faults.Calls);Check.Equal(1,faults.Disposals);await Unchanged(f,owner,prior);
        var replacement=await f.ColdMySqlStoreAsync();
        using(var takeover=await replacement.PrepareLoginAsync(Guid.NewGuid(),f.Token))takeover.Commit();
        string replaced=await f.ReadMySqlImageAsync();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await owner.SubmitAsync(Request(),f.Token));
        Check.Equal(replaced,await f.ReadMySqlImageAsync());Check.Equal(prior.Party,owner.Snapshot.Get<LocalOculusState>()!);
        Check.Equal(prior.Selector,owner.Snapshot.Get<LocalDungeonState>()!);Check.Equal(prior.Space,owner.Snapshot.Get<LocalDungeonActorSpace>());
    }

}

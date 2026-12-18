using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalCrystalCycleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Crystal cycle uses the admitted connection clock and awaits its shutdown",Lifecycle);
        yield return ("Crystal cycle exact six materials current room premium and full interval proof",Rules);
        yield return ("Crystal cycle rapid ready A B A publications reset before old deadline",Boundaries);
        yield return ("Crystal cycle idle and early ticks skip the projection gate and due ticks recheck after waiting",ProjectionGate);
    }
    internal sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>LocalCrystalContractRules.Crystals.Contains(id)?new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new('A',64)):null;}
    internal sealed class Time:TimeProvider
    {
        private long _stamp=1;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>_stamp;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeSeconds(1_800_000_000).AddMilliseconds(_stamp-1);
        public void Advance(int ms)=>_stamp+=ms;
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run,LocalCrystalCycleClock? Clock=null):SessionCommand;
    private sealed record Seeded(Seed Value):IModuleOutcome
    {public string Status=>"Seed";public ImmutableArray<IModuleState> StateChanges=>Value.Clock is {} clock?[Value.Account,Value.Assets,Value.Run,clock,new LocalChannelState(LocalChannelKind.Town,true)]:[Value.Account,Value.Assets,Value.Run,new LocalChannelState(LocalChannelKind.Town,true)];}
    private sealed class Capture:ICommandExecutor
    {
        public int Ticks;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed)));
            if(command is LocalCrystalCycleTickCommand)
            {Interlocked.Increment(ref Ticks);return ValueTask.FromResult(new CommandEffect("LocalCrystalCycle",new LocalCrystalCycleOutcome("Started",LocalCrystalCycleClock.Empty)));}
            return new FoundationExecutor().ExecuteAsync(command,context,token);
        }
    }
    private sealed class EmptyLifecycle:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private static async Task Lifecycle()
    {
        var executor=new Capture();await using var owner=new GameSession(8,executor);
        var character=new LocalCharacter(3,0,"CrystalClock",0,22,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,0,0,0,0,"")
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){CrystalContractSelection=0}};
        var premium=LocalAccountPremium.Empty with {CrystalExpiresAt=DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()};
        var account=new LocalAccountSnapshot("local",owner.Id,1,LocalEntryPhase.TownReady,[character],character){Premium=premium};
        var assets=new LocalAssetsSnapshot(owner.Id,1,character.Id,character.Revision,[]){Premium=premium};
        assets=LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(new Items().Get(3033)!,2,new(0,0)));
        var room=new LocalDungeonRoom(0,0,100,[]);
        var run=new LocalDungeonState(owner.Id,1,character.Id,LocalDungeonPhase.Ready,0,[],new(10,1,0,0,0,room){ResourceHash=new('A',64)})
            {RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        await owner.SubmitAsync(new Seed(account,assets,run));
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var lifecycle=new LocalDeathLifecycle(new EmptyLifecycle());
        await lifecycle.OpenedAsync(TransportKind.Game,context,default);
        try {await Task.Delay(650);Check.True(Volatile.Read(ref executor.Ticks)>0,"Crystal cycle never reached the real connection lifecycle");}
        finally {await lifecycle.ClosedAsync(TransportKind.Game,owner);}
        int stopped=executor.Ticks;await Task.Delay(350);Check.Equal(stopped,executor.Ticks);
    }
    internal static LocalDungeonState Run(LocalAccountSnapshot account)
    {
        var room=new LocalDungeonRoom(0,0,100,[]);
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,0,[],new(10,1,0,0,0,room){ResourceHash=new('A',64)})
            {RunId=Guid.NewGuid(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
    }
    private static Task Rules()
    {
        var time=new Time();var items=new Items();
        var c=new LocalCharacter(3,0,"CrystalRule",0,22,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,0,0,0,0,"")
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){CrystalContractSelection=0}};
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c)
            {Premium=LocalAccountPremium.Empty with {CrystalExpiresAt=time.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}};
        var assets=new LocalAssetsSnapshot(a.OwnerGuid,a.Epoch,c.Id,c.Revision,[]){Premium=a.Premium};
        assets=LocalAssetsRules.PlanGrant(a,assets,LocalCrystalContractRules.Crystals.Select(id=>new LocalAssetGrant(items.Get(id)!,2,new(0,0))).ToArray());
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        var run=Run(a);
        foreach(byte selection in Enumerable.Range(0,6).Select(x=>(byte)x))
        {
            var selected=a with {Selected=c with {Gameplay=c.Gameplay with {CrystalContractSelection=selection}}};
            var clock=new LocalCrystalCycleClock(LocalCrystalCycleRules.Scene(selected,run),time.GetTimestamp(),time.GetUtcNow());
            Check.Throws<InvalidDataException>(()=>LocalCrystalCycleRules.Plan(selected,assets,run,clock,items,time.GetUtcNow().AddMilliseconds(29999)));
            var plan=LocalCrystalCycleRules.Plan(selected,assets,run,clock,items,time.GetUtcNow().AddSeconds(30));
            LocalCrystalCycleRules.ValidatePlan(selected,assets,plan,items);
            uint id=LocalCrystalContractRules.Crystals[selection];var source=assets.Items.Single(x=>x.Template.TemplateId==id);
            Check.Equal(source.InstanceId,plan.Source);Check.Equal(1u,plan.Assets.Items.Single(x=>x.InstanceId==source.InstanceId).Count);
            foreach(var other in assets.Items.Where(x=>x.InstanceId!=source.InstanceId))Check.True(LocalItemRules.Same(other,plan.Assets.Items.Single(x=>x.InstanceId==other.InstanceId)));
            Check.Throws<InvalidDataException>(()=>LocalCrystalCycleRules.ValidatePlan(selected,assets,plan with {Assets=plan.Assets with {Gold=1}},items));
            Check.True(!LocalCrystalCycleRules.Eligible(selected,run with {Phase=LocalDungeonPhase.Loading},assets,time.GetUtcNow()));
            Check.True(!LocalCrystalCycleRules.Eligible(selected,run with {InCinematicLayer=true},assets,time.GetUtcNow()));
            Check.True(!LocalCrystalCycleRules.Eligible(selected,run,assets,time.GetUtcNow().AddHours(1)));
            Check.Throws<InvalidDataException>(()=>LocalCrystalCycleRules.Plan(selected,assets,run with {RunId=Guid.NewGuid()},clock,items,time.GetUtcNow().AddSeconds(30)));
        }
        return Task.CompletedTask;
    }
    private static async Task Boundaries()
    {
        await using var owner=new GameSession(8,new Capture());var time=new Time();
        var c=new LocalCharacter(3,0,"CrystalBoundary",0,22,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,0,0,0,0,"")
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){CrystalContractSelection=0}};
        var a=new LocalAccountSnapshot("local",owner.Id,1,LocalEntryPhase.TownReady,[c],c)
            {Premium=LocalAccountPremium.Empty with {CrystalExpiresAt=time.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}};
        var assets=new LocalAssetsSnapshot(a.OwnerGuid,a.Epoch,c.Id,c.Revision,[]){Premium=a.Premium};
        assets=LocalAssetsRules.PlanGrant(a,assets,new LocalAssetGrant(new Items().Get(3033)!,2,new(0,0)));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        var run=Run(a);var clock=new LocalCrystalCycleClock(LocalCrystalCycleRules.Scene(a,run),time.GetTimestamp(),time.GetUtcNow());
        await owner.SubmitAsync(new Seed(a,assets,run,clock));time.Advance(29999);
        var room=new LocalDungeonRoom(1,0,101,[]);
        await owner.SubmitAsync(new Seed(a,assets,run with {Room=room,InitializedRooms=run.InitializedRooms.Add((1,0))}));
        await owner.SubmitAsync(new Seed(a,assets,run));time.Advance(1);
        Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active==false,"Fast room roundtrip retained the old deadline");
        foreach(var changed in new[]{a with {Selected=c with {Gameplay=c.Gameplay with {CrystalContractSelection=5}}},
            a with {Premium=a.Premium with {CrystalExpiresAt=a.Premium.CrystalExpiresAt+30}},a with {Phase=LocalEntryPhase.CharacterList,Selected=null}})
        {
            await owner.SubmitAsync(new Seed(a,assets,run,clock));await owner.SubmitAsync(new Seed(changed,assets,run));
            Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active==false);
        }
        await owner.SubmitAsync(new Seed(a,assets,run,clock));await owner.SubmitAsync(new Seed(a,assets with {Items=[]},run));
        Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active==false);
        await owner.SubmitAsync(new Seed(a,assets,run,clock));await owner.SubmitAsync(new Seed(a,assets,run with {DeadActors=run.DeadActors.Add(402)}));
        Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()?.Active==true,"Ordinary combat must not restart the cycle");
        await owner.SubmitAsync(new Seed(a,assets,run,clock));
        var moved=new CommandEffect("SharedRoom",new Seeded(new Seed(a,assets,run with {Room=room})));
        await using(var reservation=await owner.ReserveAsync())
            Check.True(SessionCoordination.TryCommit([reservation],[moved],()=>false) is null);
        Check.True(owner.Snapshot.Get<LocalCrystalCycleClock>()!.Active,"A coordinated rollback reset the clock");
        await using(var reservation=await owner.ReserveAsync())SessionCoordination.Commit([reservation],[moved],()=>{});
        await using(var reservation=await owner.ReserveAsync())SessionCoordination.Commit([reservation],[new("SharedReturn",new Seeded(new Seed(a,assets,run)))],()=>{});
        Check.True(!owner.Snapshot.Get<LocalCrystalCycleClock>()!.Active,"Coordinated rapid room roundtrip retained its deadline");
    }
}

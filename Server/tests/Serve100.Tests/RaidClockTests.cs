using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidClockTests
{
    private static readonly StageTimerKey Ordinary=new(StageTimerFamily.Ordinary,500,7),Raid=new(StageTimerFamily.Raid,1,150);
    private static readonly StageDungeonId Dungeon=new(101);
    private static StageProgram Source()
    {
        var at=new StageSourceSpan("synthetic/clock.etc",1,100,new('C',64));
        var dgn=new StageDungeonDefinition(Dungeon,null,new(new(1,"HP"),10000),StageDungeonState.Open,1,null,null,null,null,at);
        var rule=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,Dungeon,at),[],
            [new StageSetTimer(Ordinary,2,at),new StageSetTimer(Raid,3,at),new StageReserveDungeonState(Dungeon,StageDungeonState.Hidden,2,at)],at);
        var phase=new StageDefinition(0,"CLOCK",new("synthetic.img",0),null,[dgn],[],[],[rule],[],[],[],at);
        return new(3,new(at.ResourcePath,new('A',64),new('B',64),"synthetic/clock.symbol",new('D',64),new('E',64))
            {Archive=new(new('F',64),1234)},ImmutableDictionary<string,StageSymbol>.Empty.Add("HP",new(1,"HP")),
            new(2,[3600,3600],null,300,3,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),
            [phase,phase with {WireIndex=1,Rules=[]}],[]);
    }
    private static StageProgram Action(StageProgram source,int index,Func<StageAction,StageAction> edit)
    {
        var phase=source.Stages[0];var rule=phase.Rules[0];
        return source with {Stages=source.Stages.SetItem(0,phase with {Rules=[rule with {OrderedActions=rule.OrderedActions.SetItem(index,edit(rule.OrderedActions[index]))}]})};
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid clock local seconds convert only exact declared timer and deferred tuples",()=>
        {
            var source=Source();var units=LocalRaidClockUnits.LocalSeconds(source,1000);
            Check.Equal(StageRuntimeKernel.SourceIdentity(source),units.SourceIdentity);Check.Equal(1000L,units.TimestampFrequency);
            Check.True(units.SupportsTimer(StageTimerFamily.Ordinary));Check.True(units.SupportsTimer(StageTimerFamily.Raid));Check.True(units.SupportsDeferredState);
            Check.Equal(2000L,units.TimerDelayTicks(Ordinary,2));Check.Equal(3000L,units.TimerDelayTicks(Raid,3));
            Check.Equal(2000L,units.DungeonStateDelayTicks(Dungeon,2));
            Check.Throws<StageRuntimeException>(()=>units.TimerDelayTicks(Ordinary,3));
            Check.Throws<StageRuntimeException>(()=>units.TimerDelayTicks(Ordinary with {RawA=999},2));
            Check.Throws<StageRuntimeException>(()=>units.TimerDelayTicks(new((StageTimerFamily)99,500,7),2));
            Check.Throws<StageRuntimeException>(()=>units.DungeonStateDelayTicks(new(102),2));
            Check.Throws<StageRuntimeException>(()=>units.DungeonStateDelayTicks(Dungeon,-1));
            return Task.CompletedTask;
        });
        yield return("Raid clock kernel expires real adapter timers and deferred state at exact due tick",()=>
        {
            var source=Source();var units=LocalRaidClockUnits.LocalSeconds(source,1000);
            var dependencies=new StageRuntimeDependencies(null,units,[StageMechanic.AuthoritativeDungeonEvents]);
            Check.True(StageRuntimeKernel.Preflight(source,dependencies).Ready);
            var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),3,0,1,StageRuntimeKernel.SourceIdentity(source));
            var before=StageRuntimeKernel.Create(source,scope);var kernel=new StageRuntimeKernel();
            var plan=kernel.Plan(source,before,new(scope,0,7,Guid.NewGuid(),new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,Dungeon)),dependencies);
            Check.Equal(2007L,plan.After.Timers[Ordinary].DueTick);Check.Equal(3007L,plan.After.Timers[Raid].DueTick);
            Check.Equal(2007L,plan.After.DeferredStates.Single().DueTick);Check.True(before.Timers.IsEmpty);
            var early=kernel.Plan(source,plan.After,new(scope,1,2006,Guid.NewGuid(),new StageClockFact()),dependencies);
            Check.Equal(2,early.After.Timers.Count);Check.Equal(StageDungeonState.Open,early.After.Dungeons[Dungeon]);
            var due=kernel.Plan(source,early.After,new(scope,2,2007,Guid.NewGuid(),new StageClockFact()),dependencies);
            Check.Equal(1,due.After.Timers.Count);Check.True(due.After.Timers.ContainsKey(Raid));
            Check.Equal(StageDungeonState.Hidden,due.After.Dungeons[Dungeon]);Check.True(due.After.DeferredStates.IsEmpty);
            var last=kernel.Plan(source,due.After,new(scope,3,3007,Guid.NewGuid(),new StageClockFact()),dependencies);
            Check.True(last.After.Timers.IsEmpty);
            Check.Throws<StageRuntimeException>(()=>StageRuntimeKernel.EnsureApplicable(plan,before,dependencies with {ClockUnits=LocalRaidClockUnits.LocalSeconds(source,1001)}));
            Check.Throws<StageRuntimeException>(()=>kernel.Plan(source,before,new(scope,0,long.MaxValue-1,Guid.NewGuid(),new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,Dungeon)),dependencies));
            Check.True(before.Timers.IsEmpty&&before.DeferredStates.IsEmpty);
            return Task.CompletedTask;
        });
        yield return("Raid clock identities bind source frequency typed duration and delay without opaque hash alias",()=>
        {
            var source=Source();string original=LocalRaidClockUnits.LocalSeconds(source,10).Identity;
            var changed=Action(source,0,a=>((StageSetTimer)a) with {DurationRaw=4});
            Check.Equal(StageRuntimeKernel.SourceIdentity(source),StageRuntimeKernel.SourceIdentity(changed));
            Check.True(original!=LocalRaidClockUnits.LocalSeconds(changed,10).Identity);
            Check.True(original!=LocalRaidClockUnits.LocalSeconds(source,11).Identity);
            Check.True(original!=LocalRaidClockUnits.LocalSeconds(source with {Source=source.Source with {Archive=new(new('9',64),1234)}},10).Identity);
            Check.Equal(original,LocalRaidClockUnits.LocalSeconds(source,10).Identity);
            return Task.CompletedTask;
        });
        yield return("Raid clock rejects foreign source and uncovered future-phase declarations before any activation",()=>
        {
            var source=Source();var units=LocalRaidClockUnits.LocalSeconds(source,1000);
            var dependencies=new StageRuntimeDependencies(null,units,[StageMechanic.AuthoritativeDungeonEvents]);
            var phase=source.Stages[1];var future=phase with {Rules=[source.Stages[0].Rules[0] with {
                OrderedActions=[new StageSetTimer(Raid,4,phase.Source)]}]};
            var kernel=new StageRuntimeKernel();
            foreach(var changed in new[]{source with {Stages=source.Stages.SetItem(1,future)},
                Action(source,0,a=>((StageSetTimer)a) with {DurationRaw=4}),
                source with {Source=source.Source with {RuleEntrySha256=new('9',64)}}})
            {
                Check.True(!StageRuntimeKernel.Preflight(changed,dependencies).Ready,"A source-bound clock cannot cover another full program");
                var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),3,0,1,StageRuntimeKernel.SourceIdentity(changed));
                var before=StageRuntimeKernel.Create(changed,scope);
                Check.Throws<StageRuntimeException>(()=>kernel.Plan(changed,before,new(scope,0,0,Guid.NewGuid(),new StageActivationFact()),dependencies));
                Check.True(before.Timers.IsEmpty&&before.DeferredStates.IsEmpty);
            }
            // An equal immutable copy retains exactly the same complete input.
            Check.True(StageRuntimeKernel.Preflight(source with {},dependencies).Ready);
            return Task.CompletedTask;
        });
        yield return("Raid clock zero and maximum declared seconds convert without floating point or hidden timers",()=>
        {
            var source=Action(Source(),0,a=>((StageSetTimer)a) with {DurationRaw=0});
            var units=LocalRaidClockUnits.LocalSeconds(source,1_000_000_000);
            Check.Equal(0L,units.TimerDelayTicks(Ordinary,0));
            source=Action(source,0,a=>((StageSetTimer)a) with {DurationRaw=int.MaxValue});
            Check.Equal(2_147_483_647_000_000_000L,LocalRaidClockUnits.LocalSeconds(source,1_000_000_000).TimerDelayTicks(Ordinary,int.MaxValue));
            return Task.CompletedTask;
        });
        yield return("Raid clock rejects unsupported frequency source phases and malformed declarations",()=>
        {
            var source=Source();
            foreach(long frequency in new[]{0L,-1L,1_000_000_001L})
                Check.Throws<InvalidDataException>(()=>LocalRaidClockUnits.LocalSeconds(source,frequency));
            foreach(var invalid in new[]{source with {RaidType=2},source with {Stages=[source.Stages[0]]},
                source with {Source=source.Source with {RuleEntrySha256="bad"}},
                Action(source,0,a=>((StageSetTimer)a) with {DurationRaw=-1}),
                Action(source,0,a=>((StageSetTimer)a) with {Key=new((StageTimerFamily)99,500,7)}),
                Action(source,2,a=>((StageReserveDungeonState)a) with {DelayRaw=-1}),
                Action(source,2,a=>((StageReserveDungeonState)a) with {Dungeon=new(102)})})
                Check.Throws<InvalidDataException>(()=>LocalRaidClockUnits.LocalSeconds(invalid,1000));
            return Task.CompletedTask;
        });
    }
}

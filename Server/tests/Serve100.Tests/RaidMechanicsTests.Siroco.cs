using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class RaidMechanicsTests
{
    private static (StageProgram Program,StageExecutionState Stage,LocalRaidMechanicsSnapshot Mechanics,SirocoBossFormSourceBindings Bindings) SirocoFixture()
    {
        StageAction set=new StageSirocoSetBossType(At),change=new StageSirocoChangeBossType(At with {StartLine=3,EndLine=4});
        var p=Program(6);var archive=new StageArchiveIdentity(new('F',64),1000);
        var slots=Enumerable.Range(0,3).Select(i=>new SirocoBossDungeonSourceBinding(new(100000269+i),new(221+i,$"TRUECOFFIN{i+1} TYPE"))).ToImmutableArray();
        StageSymbol origin=new(224,"ORIGIN TYPE"),hp=new(226,"SIROCO HP");
        var damage=Enumerable.Range(0,3).Select(i=>new StageSymbol(227+i,$"TRUECOFFIN{i+1} DAMAGE")).ToArray();
        var symbols=slots.Select(s=>s.TypeSymbol).Append(origin).Append(hp).Concat(damage).ToImmutableDictionary(s=>s.Name);
        var dungeons=slots.Select(slot=>new StageDungeonDefinition(slot.Dungeon,"coffin",new(hp,10000),StageDungeonState.Open,1,null,null,null,null,At)).ToImmutableArray();
        var later=p.Stages[1] with {Dungeons=dungeons,Rules=[new StageRule(0,new StageMapEnteredEvent(Map,At),[],[set,change],At)]};
        p=p with {Source=p.Source with {Archive=archive},Symbols=symbols,Stages=p.Stages.SetItem(1,later),
            Special=p.Special with {SharedHp=slots.Select((slot,i)=>new StageSharedHpBinding(slot.Dungeon,damage[i],true,At)).ToImmutableArray()}};
        int[] monsters=[109011149,109011279,109011144];int[] maps=[2,0,1];
        var forms=Enumerable.Range(0,3).Select(i=>new SirocoBossFormSourceBinding(i,monsters[i],[maps[i],1],
            new(archive,$"monster/form{i}.mob",new((char)('A'+i),64)))).ToImmutableArray();
        var bindings=SirocoBossFormSourceBindings.Freeze(p,new(archive,"monster/dummy/Proc.act",new('D',64)),slots,forms);
        var b=StageRuntimeKernel.Create(p,new(Guid.NewGuid(),1,Guid.NewGuid(),6,1,2,StageRuntimeKernel.SourceIdentity(p))) with {Version=41};
        var selected=SirocoBossFormPlanner.Create(bindings,b.Scope,12345,SirocoBossFormPolicy.LocalPermutationAndRotateV1());
        return(p,b,new(b.Scope,[23]){SirocoForms=selected},bindings);
    }
    private static IEnumerable<(string,Func<Task>)> SirocoCases()
    {
        yield return("Raid Siroco form metadata alone cannot enable or seed shared progress",()=>{
            var f=SirocoFixture();var planner=new LocalRaidMechanicsPlanner(f.Program,f.Stage,f.Mechanics,Guid.NewGuid(),1,1000,f.Bindings);
            Check.True(planner.CoversMechanic(StageMechanic.SirocoBossType));Check.True(!planner.CoversMechanic(StageMechanic.SirocoSharedHp));
            Check.True(f.Mechanics.SirocoSharedHp is null);
            var fresh=StageRuntimeKernel.Create(f.Program,f.Stage.Scope);
            Check.Throws<StageRuntimeException>(()=>LocalRaidMechanicsPlanner.CreateFreshSirocoSharedHp(f.Program,fresh,new(fresh.Scope,[23]),Guid.NewGuid(),1,1000,f.Bindings));
            return Task.CompletedTask;
        });
        yield return("Raid Siroco SET then CHANGE uses previous form choices in the same VM",()=>{
            var f=SirocoFixture();var planner=new LocalRaidMechanicsPlanner(f.Program,f.Stage,f.Mechanics,Guid.NewGuid(),1,1000,f.Bindings);
            var plan=Run(f.Program,f.Stage,planner);var next=planner.Materialize(plan,Dependencies(planner));
            var effects=plan.OrderedRequests.OfType<LocalRaidSirocoFormEffect>().ToArray();
            Check.Equal(42L,plan.After.Version);Check.Equal(2L,next.SirocoForms!.Version);Check.Equal(2,effects.Length);
            Check.Equal("0,1",string.Join(',',effects.Select(e=>e.Plan.ExpectedVersion)));Check.Equal("1,2",string.Join(',',effects.Select(e=>e.Plan.After.Version)));
            Check.True(next.SirocoForms.SymbolValues.Where(p=>p.Key!=224).Select(p=>p.Value).Order().SequenceEqual(new[]{0,1,2}));
            foreach(var pair in next.SirocoForms.SymbolValues)Check.Equal(pair.Value,plan.After.Symbols.GetValueOrDefault(pair.Key));
            Check.Equal(3,effects[1].Plan.Assignments.Length);
            foreach(var assignment in effects[1].Plan.Assignments)
            {
                var expected=f.Bindings.Forms.Single(form=>form.TypeValue==assignment.TypeValue);
                Check.Equal(expected.MonsterIndex,assignment.MonsterIndex);Check.True(expected.PhaseShiftRaw.SequenceEqual(assignment.PhaseShiftRaw));
            }
            Check.Equal(0L,f.Mechanics.SirocoForms!.Version);Check.Equal(0,f.Stage.Symbols.Count);
            return Task.CompletedTask;
        });
        yield return("Raid Siroco requires current VM choices and rejects foreign form prefix metadata",()=>{
            var f=SirocoFixture();var b=f.Stage with {Symbols=f.Stage.Symbols.SetItem(221,1)};
            var stale=new LocalRaidMechanicsPlanner(f.Program,b,f.Mechanics,Guid.NewGuid(),1,1000,f.Bindings);
            Reject(()=>Run(f.Program,b,stale));
            var planner=new LocalRaidMechanicsPlanner(f.Program,f.Stage,f.Mechanics,Guid.NewGuid(),1,1000,f.Bindings);
            var first=f.Program.Stages[1].Rules[0].OrderedActions[0];var context=new StageDomainPlanningContext(f.Stage.Scope,f.Stage.Version,0,f.Stage.Symbols,f.Stage.Dungeons,null);
            var effect=(LocalRaidSirocoFormEffect)planner.Plan(context,first,default)[0];
            foreach(var invalid in new[]{effect with {StageVersion=42},effect with {Plan=effect.Plan with {After=effect.Plan.After with {BindingsIdentity=new('E',64)}}},
                effect with {Plan=effect.Plan with {After=effect.Plan.After with {OwnerSeed=999}}}})
                Reject(()=>planner.Plan(context with {PlannedDomainRequests=ImmutableList.Create<StageRuntimeDomainRequest>(invalid)},first,default));
            Check.Equal(0L,f.Mechanics.SirocoForms!.Version);
            return Task.CompletedTask;
        });
    }
}

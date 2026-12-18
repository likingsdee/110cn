using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;

internal static partial class RaidSirocoSharedHpTests
{
    private static IEnumerable<(string,Func<Task>)> ModeCases()
    {
        foreach(var mode in new[]{LocalRaidMode.Guide,LocalRaidMode.Hard})
            yield return($"Siroco {mode} shared progress freezes exact slots writes controller and terminal zero",()=>{
                var (ordinary,forms,old)=Fixture();int first=mode==LocalRaidMode.Guide?100000411:100000367;
                int count=mode==LocalRaidMode.Guide?1:3;
                var stage=ordinary.Stages[1];
                var dungeons=stage.Dungeons.Select((d,i)=>d with {Id=new(first+i)}).ToImmutableArray();
                var slots=old.Slots.Take(count).Select((s,i)=>s with {Dungeon=new(first+i)}).ToImmutableArray();
                var shared=ordinary.Special.SharedHp.Take(3).Select((s,i)=>s with {Dungeon=new(first+i)}).ToImmutableArray();
                var rules=stage.Rules.Where(r=>r.Ordinal!=34&&(count==3||r.Ordinal is not (43 or 45)))
                    .Select(r=>r with {OrderedActions=r.OrderedActions.Where(a=>count==3||a is not StageSubtractSymbol {SourceSymbol.Key:228 or 229}).ToImmutableArray()}).ToImmutableArray();
                for(int i=0;i<count;i++){
                    var span=new StageSourceSpan(ordinary.Source.RulePath,3300+i*20,3310+i*20,new('A',64));
                    rules=rules.Add(new(100+i,new StageDungeonEvent(StageDungeonEventKind.Cleared,new(first+i),span),[],
                        [new StageSetSymbol(ordinary.Symbols["SIROCO HP"],StageSetOperation.AssignConstant,new StageConstantOperand(0),span)],span));
                }
                var program=ordinary with {Mode=mode,Special=ordinary.Special with {SharedHp=shared},
                    Stages=ordinary.Stages.SetItem(1,stage with {Dungeons=dungeons,Rules=rules})};
                var bindings=SirocoBossFormSourceBindings.Freeze(program,old.ProcSource,slots,forms);
                var definition=SirocoSharedHpDefinition.Freeze(program,bindings);
                Check.Equal(count,definition.Bindings.Length);Check.Equal(count==1?5:11,definition.Writes.Length);
                var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),6,1,1,StageRuntimeKernel.SourceIdentity(program));
                var frame=new SirocoSharedHpFrame(scope,0,new(0,1000),[23],ImmutableDictionary<int,int>.Empty.SetItem(221,0),dungeons.ToImmutableDictionary(d=>d.Id,_=>StageDungeonState.Open));
                var policy=SirocoSharedHpPolicy.SharedNativePreparedControllerMode0V1(10);string registry=new('9',64);
                var before=SirocoSharedHpPlanner.Create(definition,frame,policy,registry);
                Check.Equal(count,before.Streams.Count);
                var set=definition.Writes.First().Action;var hp=program.Symbols["SIROCO HP"];
                before=SirocoSharedHpPlanner.Plan(definition,before,new(scope,0,Guid.NewGuid(),Guid.NewGuid(),registry,frame,set,new(hp,0,10000)),policy).After;
                frame=frame with {StageVersion=1,Symbols=before.Values.SetItem(221,0)};
                uint code=mode==LocalRaidMode.Guide?109012005U:109011826U;
                var run=new SirocoSharedHpRun(Guid.NewGuid(),Guid.NewGuid(),1,23,[23],new(first),0,0,0,bindings.Identity,true)
                    {NativeController=new(402,code,new('A',64),new('B',64),bindings.ProcSource,forms[0])};
                SirocoSharedHpInput Input(SirocoSharedHpRun r)=>new(scope,before.Version,Guid.NewGuid(),Guid.NewGuid(),registry,frame,report:new(0,227,100,1,0,r));
                Check.Throws<SirocoSharedHpException>(()=>SirocoSharedHpPlanner.Plan(definition,before,Input(run with {NativeController=run.NativeController with {ControllerCode=109011200}}),policy));
                before=SirocoSharedHpPlanner.Plan(definition,before,Input(run),policy).After;
                frame=frame with {StageVersion=2,Symbols=before.Values.SetItem(221,0)};
                var terminal=definition.Writes.Last().Action;
                var request=new SirocoSharedHpInput(scope,before.Version,Guid.NewGuid(),Guid.NewGuid(),registry,frame,terminal,new(hp,10000,0));
                var ended=SirocoSharedHpPlanner.Plan(definition,before,request,policy);
                Check.Equal(0,ended.After.Values[226]);Check.True(SirocoSharedHpPlanner.Plan(definition,ended.After,request,policy).Replay);
                Check.Throws<SirocoSharedHpException>(()=>SirocoSharedHpDefinition.Freeze(program with {Mode=LocalRaidMode.Normal},bindings));
                return Task.CompletedTask;
            });
    }
}

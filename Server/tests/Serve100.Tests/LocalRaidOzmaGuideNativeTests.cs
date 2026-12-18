using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;

// Synthetic validator vectors do not certify an actual provider read or native UI.
internal static class LocalRaidOzmaGuideNativeTests
{
    private static (StageProgram,ImmutableArray<LocalRaidSharedOzmaNativeDungeonInput>) Fixture()
    {
        var p=LocalRaidSharedPartyTests.OzmaGuideProgram();var at=p.Stages[1].Source;
        var names=new[]{"OZMA PATTERN BWHALL TIMER ON","OZMA PATTERN 5CHAIN TIMER ON","OZMA PATTERN ALONE TIMER ON","OZMA PATTERN EMBLEM TIMER ON","OZMA PATTERN COUNTER TIMER ON","OZMA PATTERN COUNTER START"};
        foreach(var (name,index) in names.Select((name,index)=>(name,index)))p=p with {Symbols=p.Symbols.Add(name,new(index==5?255:260+index,name))};
        var declarations=LocalRaidOzmaModeRules.GuideBossTargets;
        var rows=ImmutableArray.CreateBuilder<LocalRaidSharedOzmaNativeDungeonInput>();
        foreach(var source in LocalRaidSharedOzmaNativeBindings.RequiredGuideDungeonSources.OrderBy(row=>row.Key))
        {
            byte stage=source.Key==400001555?(byte)1:(byte)0;
            var rooms=declarations.Where(row=>row.Dungeon==source.Key).Select((row,i)=>new LocalDungeonRoom((byte)i,0,row.Map,[new(row.Monster,135,3){Dummy=true}])).ToImmutableArray();
            if(source.Key==400001555)rooms=rooms.Add(new(2,0,400004368,[new(109010898,135,3){Dummy=true}]))
                .Add(new(3,0,400004369,[new(109012564,135,3){Dummy=true}])).Add(new(4,0,400004370,[new(109010898,135,3)]));
            if(rooms.IsEmpty)rooms=[new(0,0,400004365,[new(109012561,135,3)])];
            var layout=new LocalDungeonDefinition(source.Key,100,0,rooms[^1].X,rooms[^1].Y,rooms[0]){Rooms=rooms,ResourceHash=new('8',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            var prepared=new LocalRaidDungeonDefinition(7,stage,source.Key,new('9',64),layout,null){Mode=LocalRaidMode.Guide};
            rows.Add(new(prepared,source.Value,source.Key==400001555?LocalRaidSharedOzmaNativeBindings.RequiredConstants.Add("c:guide",1):ImmutableDictionary<string,int>.Empty));
        }
        var phases=p.Stages.Select(stage=>stage with {Dungeons=rows.Where(row=>row.Prepared.StageIndex==stage.WireIndex).Select(row=>stage.Dungeons[0] with {Id=new((int)row.Prepared.Dungeon)}).ToImmutableArray(),
            Rules=stage.WireIndex==0?declarations.Where(row=>row.Stage==0).Select((row,i)=>new StageRule(i,new StageBossKilledEvent(row.Monster,stage.Source),[],[],stage.Source)).ToImmutableArray():
                Enumerable.Range(0,3).SelectMany(i=>
                {
                    var flag=p.Symbols.Values.Single(s=>s.Key==246+i);var gate=p.Symbols.Values.Single(s=>s.Key==260+i);var key=new StageTimerKey(StageTimerFamily.Ordinary,22+i,100000610);
                    return new[]{new StageRule(i*4,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,21,100000610),at),[],[new StageSetSymbol(flag,StageSetOperation.AssignConstant,new StageConstantOperand(1),at)],at),
                        new StageRule(i*4+1,new StageSymbolChangedEvent(flag,at),[new StageSymbolComparison(flag,StageComparison.Equal,1,at),new StageSymbolComparison(gate,StageComparison.Equal,2,at)],[new StageSetTimer(key,new[]{40,34,45}[i],at)],at),
                        new StageRule(i*4+2,new StageSymbolChangedEvent(gate,at),[new StageSymbolComparison(gate,StageComparison.Equal,2,at),new StageSymbolComparison(flag,StageComparison.Equal,1,at)],[new StageSetTimer(key,new[]{40,34,45}[i],at)],at),
                        new StageRule(i*4+3,new StageTimerEndedEvent(key,at),[],[new StageSetSymbol(flag,StageSetOperation.AssignConstant,new StageConstantOperand(0),at)],at)};
                }).Append(new(99,new StageBossKilledEvent(109012570,at),[],[],at)).ToImmutableArray()}).ToImmutableArray();
        return(p with {Stages=phases},rows.ToImmutable());
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ozma Guide native binding freezes five selected-mode layouts and source actors",()=>
        {
            var(p,rows)=Fixture();var sources=LocalRaidSharedOzmaNativeBindings.RequiredGuideSources;
            var binding=LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows,sources);
            Check.Equal(StageRuntimeKernel.SourceIdentity(p),binding.SourceIdentity);
            foreach(var row in rows){Check.True(binding.Matches(row.Prepared));Check.True(!binding.Matches(row.Prepared with {Mode=LocalRaidMode.Normal}));Check.True(!binding.Matches(row.Prepared with {SourceHash=new('0',64)}));}
            Check.Equal(binding.Identity,LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows.Reverse().ToImmutableArray(),sources.Reverse().ToImmutableArray()).Identity);
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.Freeze(p,rows,sources));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide native UI completion reports only the current source window through C654",()=>
        {
            var(p,rows)=Fixture();var binding=LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows,LocalRaidSharedOzmaNativeBindings.RequiredGuideSources);
            var prepared=rows.Single(row=>row.Prepared.Dungeon==400001555).Prepared;var room=prepared.Layout.Rooms.Single(row=>row.MapId==400004368);
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,410,LocalDungeonPhase.Ready,room,1,true,false,[new(null!,0,LocalRaidSharedMemberLife.Ready)],[],[]);
            var stage=StageRuntimeKernel.Create(p,new(Guid.NewGuid(),1,Guid.NewGuid(),7,1,1,StageRuntimeKernel.SourceIdentity(p)));
            foreach(var (key,active) in new[]{(260,246),(261,247),(262,248),(263,249),(264,255)})
            {
                var current=stage with {Symbols=stage.Symbols.SetItem(active,1)};var fact=binding.TryGuideWindowFact(p,current,run,(uint)key,2);
                Check.True(fact is not null);Check.Equal(key,fact!.Symbol.Key);Check.Equal(2,fact.Value);
                Check.Throws<InvalidDataException>(()=>binding.TryGuideWindowFact(p,stage,run,(uint)key,2));
                Check.Throws<InvalidDataException>(()=>binding.TryGuideWindowFact(p,current,run,(uint)key,1));
                Check.Throws<InvalidDataException>(()=>binding.TryGuideWindowFact(p,current,run with {Prepared=prepared with {Mode=LocalRaidMode.Normal}},(uint)key,2));
            }
            Check.True(binding.TryGuideWindowFact(p,stage,run,234,100) is null);return Task.CompletedTask;
        });
        yield return("Ozma Guide native source binding refuses incomplete foreign actors constants and source boss declarations",()=>
        {
            var(p,rows)=Fixture();var sources=LocalRaidSharedOzmaNativeBindings.RequiredGuideSources;
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p with {Mode=LocalRaidMode.Normal},rows,sources));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows.RemoveAt(0),sources));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows,sources.RemoveAt(0)));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows,sources.SetItem(0,sources[0] with {EntrySha256=new('0',64)})));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows.SetItem(4,rows[4] with {Constants=rows[4].Constants.SetItem("c:guide",0)}),sources));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=[]})},rows,sources));
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedOzmaNativeBindings.FreezeGuide(p,rows.SetItem(0,rows[0] with {Prepared=rows[0].Prepared with {Layout=rows[0].Prepared.Layout with {Rooms=[]}}}),sources));
            return Task.CompletedTask;
        });
    }
}

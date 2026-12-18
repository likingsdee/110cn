using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WatcherEquipmentTests
{
    private static Task TerminalPlans()
    {
        using var resources=Provider();var items=new LocalPvfItemTemplates(resources);
        var rewards=new LocalWatcherEquipmentCatalog(resources,new LocalOculusBossEquipmentCatalog(resources,items));rewards.Prepare();
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        var definitions=catalog.PreparedDefinitions().Where(d=>d.Id==100002512).OrderBy(d=>d.MazeIndex).ToArray();Check.Equal(8,definitions.Length);
        for(byte i=0;i<8;i++){Check.Equal(i,LocalDungeonCatalog.EndGuideMaze((uint)(i*5000)));Check.Equal(i,LocalDungeonCatalog.EndGuideMaze((uint)((i+1)*5000-1)));}
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.EndGuideMaze(40000));
        Check.Equal("contents/custom/dummy/Action/Proc.act",LocalDungeonCatalog.EndGuideProcPath("contents/custom/dummy/test.mob","[proc action]\n`Action/Proc.act`"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.EndGuideProcPath("contents/custom/dummy/test.mob","[proc action]\n`../Proc.act`"));
        foreach(var d in definitions)
        {
            LocalDungeonCatalog.ValidateEndGuideDefinition(d);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ValidateEndGuideDefinition(d with {DisableDrops=true}));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ValidateEndGuideDefinition(d with {UsesOrdinaryRewards=false}));
            var boss=d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY);
            foreach(var code in new uint[]{109013262,109013275})foreach(var change in new Func<LocalDungeonMonster,LocalDungeonMonster>[]
                {m=>m with {Level=134},m=>m with {Type=(byte)(m.Type==0?3:0)},m=>m with {BlocksRoom=false},m=>m with {AiScriptIndex=0}})
            {
                var altered=d with {Rooms=d.Rooms.Select(r=>r==boss?r with {Monsters=r.Monsters.Select(m=>m.Code==code?change(m):m).ToImmutableArray()}:r).ToImmutableArray()};
                Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ValidateEndGuideDefinition(altered));
            }
        }
        var source=definitions[0].Watcher!;Check.True(source.EndGuide);Check.Equal(6,source.Intruders.Length);
        uint[] codes=[109013266,109013265,109013267,109013268,109013269,109013271];
        uint[] starts=[0,10500,21000,31500,42000,52500,58000];
        LocalWatcherReward Plan(uint outcome,uint raid=0)
        {
            int draw=0;return rewards.Plan(source,39,_=>draw++ switch {0=>outcome,3=>raid,_=>0});
        }
        for(int i=0;i<6;i++)foreach(uint at in new[]{starts[i],starts[i+1]-1})
        {
            var plan=Plan(at);Check.Equal(codes[i],plan.Intruder!.Code);Check.Equal(LocalWatcherRules.EndGuidePolicy,plan.Policy);
            Check.Equal(rewards.SourceHash(source),plan.Hash);Check.True(plan.Hash!=rewards.Hash);
            Instance(plan.Guaranteed!.Reward!,false);Check.Equal((byte)2,plan.Guaranteed.Pool);
            if(i==5){Check.True(plan.Raid is null);Instance(plan.Equipment!.Reward!,true);}
            else
            {
                Check.Equal(10316033u,plan.Raid!.Reward.Template!.TemplateId);Check.Equal(1u,plan.Raid.Reward.StackCount);
                Check.Equal((byte)(codes[i]==109013266?4:codes[i]==109013265?3:i+3),plan.Raid.Group);
            }
            var frozen=LocalWatcherRules.Freeze(definitions[0],plan);Check.True(definitions[0].MatchesPreparedVariant(frozen));
            Check.True(!definitions[0].MatchesPreparedVariant(frozen with {WatcherReward=plan with {Guaranteed=null}}));
            Check.Throws<InvalidDataException>(()=>LocalWatcherRules.Validate(source,plan with {Outcome=1000000}));
        }
        foreach(uint outcome in new uint[]{58000,999999})
        {
            var plan=Plan(outcome);Check.True(plan.Intruder is null&&plan.Equipment is null&&plan.Raid is null);Instance(plan.Guaranteed!.Reward!,false);
            foreach(var definition in definitions)Check.True(definition.MatchesPreparedVariant(LocalWatcherRules.Freeze(definition,plan)));
        }
        uint[][] expected=[[10316033,100322829,100345355,100130747],[10316033,100322830,100345356,100140559],
            [10316033,100322828,100345354,100120733],[10316033,100322826,100345352,100100843],[10316033,100322827,100345353,100110791]];
        for(int i=0;i<5;i++)for(int row=0;row<4;row++)foreach(uint edge in new[]{(uint)(row*12500),(uint)((row+1)*12500-1)})
        {
            var plan=Plan(starts[i],edge);Check.Equal(expected[i][row],plan.Raid!.Reward.Template!.TemplateId);
            Check.Equal((uint)(row*12500),plan.Raid.Start);Check.Equal(12500u,plan.Raid.Weight);Check.Equal(50000u,plan.Raid.Total);
            if(row>0)Instance(plan.Raid.Reward,false);else LocalDungeonDropRules.ValidateReward(plan.Raid.Reward);
        }
        Check.Equal(JsonSerializer.Serialize(rewards.Plan(source,77)),JsonSerializer.Serialize(rewards.Plan(source,77)));
        var actor=TownRouteCatalogTests.Character(100,12483);actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        foreach(var bad in new[]{actor with {Level=99},actor with {Gameplay=actor.Gameplay with {Initialized=false}},
            actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}}})Check.True(!catalog.AvailableForCharacter(182,bad).Contains(100002512));
        Check.True(catalog.GetForCharacter(181,100002512,actor,0,[],0) is null);
        Check.True(catalog.GetForCharacter(182,100002512,actor,0,[],1) is null);
        return Task.CompletedTask;
    }
}

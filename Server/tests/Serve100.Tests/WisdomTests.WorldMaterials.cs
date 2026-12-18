using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static Task WorldMaterialSuffix()
    {
        var boss=new LocalDungeonMonster(109010632,100,3){HellPhase=3};
        var room=new LocalDungeonRoom(1,0,100000492,[boss]);
        var weekly=new LocalDungeonDropReward(0,new(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64))
            {PvfGiftItem=true,WeeklyDeletionDay=4}){StackCount=1,PvfDungeonReward=true};
        var reward=new LocalWisdomReward(LocalWisdomRules.Policy,new('B',64),999999,0,null)
            {PillarRewards=true,NormalMaterials=[weekly],AdventureMaterials=[weekly]};
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,1,0,room)
            {Rooms=[room],WisdomReward=reward,ResourceHash=new('C',64)};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[LocalWisdomRules.Dungeon],definition,2643646552)
            {RunId=Guid.NewGuid(),Room=room,ActorFirst=454};
        var input=new LocalDungeonDeathReceiptInput(LocalDungeonCombatRules.Source,LocalDungeonCombatRules.Version,"fixture",run.Owner,1,1,
            run.RunId,definition.Id,0,1,0,room.MapId,[room.MapId],454,boss.Code,boss.Level,boss.Type,true,definition.ResourceHash,1,100,new('D',64),0,1,39,"");
        var world=new LocalDungeonDropReward(0,new(3052,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('E',64)));
        var ordinary=LocalWisdomRules.PhaseRewards(reward,0,3);
        var materialProof=LocalAwakeningMaterialDropRules.CreateProof(new('F',64),new('1',64),ordinary.Length,[world]);
        var drops=LocalDungeonDropRules.Freeze(run,room,454,1,ordinary.Add(world),DateTimeOffset.Parse("2026-11-12T01:18:00+08:00"));
        var result=new LocalDungeonDeathReceiptResult(454,0,false,false,[room.MapId],0,[0,0,0,0])
            {Drops=drops,MaterialPolicy=materialProof,DropRuleHash=LocalAwakeningMaterialDropRules.CombineHash(materialProof.OrdinaryHash,materialProof.MaterialHash)};
        var assets=new LocalAssetsSnapshot(run.Owner,1,1,0,[]);
        void Validate(LocalDungeonDeathReceiptResult value)=>LocalWisdomRules.RequirePillarDeathRewards(null,assets,run,room,input,value,1);
        // The ordinary frozen reward and the independently proven world suffix
        // must both survive. A whole-array comparison incorrectly rejects this.
        LocalAwakeningMaterialDropRules.ValidateCommitted(run,boss,input,result);
        Validate(result);
        Check.Equal(2,result.Drops.Length);
        Check.True(result.Drops[0].Reward.ExpiresAt is not null);
        Check.Equal(3052U,result.Drops[1].Reward.Template!.TemplateId);
        Check.Throws<InvalidDataException>(()=>Validate(result with {MaterialPolicy=null}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {MaterialPolicy=materialProof with {FirstDrop=0,Count=2}}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {MaterialPolicy=materialProof with {Count=0}}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {DropRuleHash=new('2',64)}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {MaterialPolicy=materialProof with {SelectionHash=new('3',64)}}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {Drops=drops.SetItem(0,drops[0] with {Reward=weekly with {StackCount=2}})}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {Drops=drops.SetItem(1,drops[1] with {Reward=world with {Gold=1}})}));
        Check.Throws<InvalidDataException>(()=>Validate(result with {Drops=drops.RemoveAt(0)}));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequirePillarDeathRewards(null,assets,run,room,input with {CompanionActor=455},result,1));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequirePillarDeathRewards(null,assets,run,room,input with {Source=LocalDungeonCombatRules.GmSource},result,1));
        var emptyProof=LocalAwakeningMaterialDropRules.CreateProof(new('F',64),new('1',64),ordinary.Length,[]);
        Validate(result with {Drops=drops.RemoveAt(1),MaterialPolicy=emptyProof});
        Validate(result with {Drops=drops.RemoveAt(1),MaterialPolicy=null,DropRuleHash=new('F',64)});
        var finalRoom=room with {Monsters=[boss with {Code=LocalWisdomRules.PillarMarker,HellPhase=8,Type=0}]};
        var finalRun=run with {Room=finalRoom,Definition=definition with {Start=finalRoom,Rooms=[finalRoom]}};
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequirePillarDeathRewards(null,assets,finalRun,finalRoom,
            input with {Code=LocalWisdomRules.PillarMarker,Type=0},result,1));
        return Task.CompletedTask;
    }
}

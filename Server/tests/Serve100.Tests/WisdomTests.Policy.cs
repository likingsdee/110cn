using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private const string HalfMythicPolicy="Wisdom/guaranteed-epic-plus-half-mythic/v2";
    private const string CurrentEquipmentPolicy="Wisdom/epic30-mythic1/v3";
    private static Task CurrentPolicyBoundaries()
    {
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(9999,3),(10000,2),(309999,2),(310000,0),(999999,0)})
        {
            Check.Equal(pool,LocalWisdomRules.BoostedPool(draw));
            var reward=PolicyReward(CurrentEquipmentPolicy,draw,pool,true);
            LocalWisdomRules.Validate(reward);
            var drops=LocalWisdomRules.PhaseRewards(reward,0,8);
            Check.Equal(pool==2?1:0,drops.Count(row=>row.Mythology is null));
            Check.Equal(pool==3?1:0,drops.Count(row=>row.Mythology is not null));
            Check.True(reward.ExtraEpic is null);
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(reward with {ExtraEpic=PolicyReward(CurrentEquipmentPolicy,10000,2,true).Reward}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(reward with {Pool=pool==3?(byte)2:(byte)3}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(reward with {Policy="Wisdom/unknown/v4"}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(reward with {Policy="Wisdom/guaranteed-epic-plus-tenth-mythic/v3"}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(reward with {Outcome=1000000}));
        }
        Check.Equal(CurrentEquipmentPolicy,LocalWisdomRules.BoostedPolicy);
        Check.Equal(10000U,LocalWisdomRules.BonusMythic);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.BoostedPool(1000000));
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(9999,3),(10000,2),(609999,2),(610000,0),(999999,0)})
        {
            Check.Equal(pool,LocalWisdomRules.PotionPool(draw));
            LocalWisdomRules.Validate(PolicyReward(LocalWisdomRules.PotionPolicy,draw,pool,true));
        }
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.PotionPool(1000000));
        // Wisdom's new policy must not change the terminal or ordinary Watcher source.
        Check.Equal(5500U,LocalWatcherRules.MythicWeight);
        Check.Equal(5500U,LocalWatcherRules.EndGuideIntruders.Single(row=>row.Code==109013271).Weight);
        return Task.CompletedTask;
    }
    private static LocalWisdomReward PolicyReward(string policy,uint draw,byte pool,bool pillar)
    {
        var epic=new LocalDungeonDropReward(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45);
        var mythic=new LocalDungeonDropReward(0,new(121,LocalItemKind.Equipment,9,64,14,1,45,100,ushort.MaxValue,new('C',64))
            {WornSlotIsNative=true,MythologyHash=new('A',64),MythologyOptions=3},123,45)
            {Mythology=new(new('A',64),3,1,2,3)};
        return new(policy,new('D',64),draw,pool,pool==3?mythic:pool==2?epic:null)
            {PillarRewards=pillar,ExtraEpic=policy==HalfMythicPolicy&&pool==3?epic:null};
    }
    private static Task CheckpointCapture()
    {
        var room=new LocalDungeonRoom(0,0,100,[]);
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,0,0,room)
            {ResourceHash=new('F',64),WisdomReward=PolicyReward(HalfMythicPolicy,500000,2,true)};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,LocalWisdomRules.Gate,[LocalWisdomRules.Dungeon],definition,123)
            {RunId=Guid.NewGuid(),Room=room};
        var character=new LocalCharacter(1,0,"WISDOM",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,new('F',64));
        Check.True(ReferenceEquals(character,LocalDungeonCheckpoint.Capture(character,run)));
        var stale=character with {Gameplay=character.Gameplay with {DungeonCheckpoint=new(LocalDungeonCheckpoint.Version,"{}",0)}};
        Check.True(LocalDungeonCheckpoint.Capture(stale,run).Gameplay.DungeonCheckpoint is null);
        return Task.CompletedTask;
    }

    private static Task HistoricalFrozenPlans()
    {
        foreach(bool pillar in new[]{false,true})
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(9999,3),(10000,3),(309999,3),(310000,3),(499999,3),(500000,2),(999999,2)})
        {
            var reward=PolicyReward(HalfMythicPolicy,draw,pool,pillar);
            string serialized=JsonSerializer.Serialize(reward);
            var restored=JsonSerializer.Deserialize<LocalWisdomReward>(serialized)!;
            LocalWisdomRules.Validate(restored);
            foreach(byte difficulty in new byte[]{0,1})
            {
                var drops=LocalWisdomRules.PhaseRewards(restored,difficulty,pillar?(ushort)8:(ushort)3);
                Check.Equal(1,drops.Count(row=>row.Mythology is null));
                Check.Equal(pool==3?1:0,drops.Count(row=>row.Mythology is not null));
                Check.True(LocalWisdomRules.PhaseRewards(restored,difficulty,pillar?(ushort)3:(ushort)8).IsEmpty);
            }
            if(pool==3)Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(restored with {ExtraEpic=null}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(restored with {Policy=CurrentEquipmentPolicy}));
            var owner=Guid.NewGuid();var runId=Guid.NewGuid();var room=new LocalDungeonRoom(0,0,100,[]);
            var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,96,0,0,0,room)
                {ResourceHash=new('F',64),EntryTicketCount=18,WisdomReward=restored};
            var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,LocalWisdomRules.Gate,[LocalWisdomRules.Dungeon],definition,123)
                {RunId=runId,Room=room};
            var stone=new LocalItemAsset(Guid.NewGuid(),new(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('E',64)),
                18,0,121,new(0,0),ImmutableArray.Create(new byte[119]),[]);
            var input=new LocalWisdomEntryInput(HalfMythicPolicy,owner,1,1,runId,definition.Id,definition.ResourceHash,0,0,18,123,restored,[new(stone.InstanceId,18,stone)]);
            string key=$"wisdom-entry:{runId:N}",receipt=JsonSerializer.Serialize(input);
            var assets=new LocalAssetsSnapshot(owner,1,1,7,[])
                {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(key,new(key,receipt,"admitted",6))};
            LocalWisdomRules.RequireEntry(assets,run);
            LocalWisdomRules.RequireEntry(assets,run with {Room=room with {MapId=101}});
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(assets with {Revision=5},run));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(assets,run with {Epoch=2}));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(assets with
                {Receipts=assets.Receipts.SetItem(key,assets.Receipts[key] with {Input=JsonSerializer.Serialize(input with {Seed=124})})},run));
            Check.Equal(receipt,assets.Receipts[key].Input);Check.Equal(serialized,JsonSerializer.Serialize(restored));
            // A new-policy reward cannot replace the already admitted historical reward.
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(assets,run with
                {Definition=definition with {WisdomReward=restored with {Policy=CurrentEquipmentPolicy}}}));
        }
        return Task.CompletedTask;
    }
}

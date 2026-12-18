using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task MemoryResourceSettlement(LocalDungeonCatalog dungeons,ILocalDungeonSpecialRewardCatalog special,
        ILocalDungeonPaidCardRewardCatalog premium,ILocalDungeonCardRewardCatalog gold,uint dungeon=MemoryDaily,byte[]? difficulties=null)
    {
        var evidence=new List<object>();var clock=new SpecialClock();
        foreach(byte difficulty in difficulties??new byte[]{1,2})
        {
            await using var f=await Seed("farming-actual-resources-"+dungeon+"-"+difficulty);
            var character=f.Account.Selected!;
            character=character with {Level=100,Gameplay=character.Gameplay with
                {Progression=character.Gameplay.Progression with {GrowType=33},
                    Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.SetItem(12143,1).SetItem(12185,1)}}};
            var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:200000));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,funded,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var definition=dungeons.GetForCharacter(184,dungeon,f.Account.Selected!,0,[],difficulty)!;
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,character.Id,LocalDungeonPhase.Ready,184,[dungeon],definition)
                {RunId=Guid.Parse("33333333-3333-3333-3333-333333333333"),ActorFirst=402,RewardLevel=100,
                    Room=definition.Start,StartedAtTimestamp=Stopwatch.GetTimestamp()};
            uint expectedWeight=checked((uint)definition.Rooms.SelectMany(r=>r.Monsters).Sum(m=>m.Type==3?4:m.Type is 1 or 2?2:1));
            bool hit=false;
            for(uint seed=0;seed<4096;seed++)
            {
                var candidate=f.Run with {Seed=seed,DungeonCleared=true};
                if(!premium.Plan(candidate,expectedWeight).Surprise)continue;
                f.Run=f.Run with {Seed=seed};hit=true;break;
            }
            Check.True(hit);
            // Loaded scene transitions are explicit synthetic setup. Every actual
            // PVF actor still goes through the combat executor and permanent SQL receipt.
            var rooms=LocalDungeonNavigation.OrderedRooms(definition).OrderBy(r=>r.X==definition.BossX&&r.Y==definition.BossY?1:0);
            foreach(var room in rooms)
            {
                f.Run=f.Run with {Room=room,Visited=f.Run.Visited.Add((room.X,room.Y)),
                    InitializedRooms=f.Run.InitializedRooms.Add((room.X,room.Y))};
                if(room.Monsters.IsEmpty)f.Run=f.Run with {ClearedRooms=f.Run.ClearedRooms.Add((room.X,room.Y))};
                ushort first=LocalDungeonNavigation.ActorBase(f.Run);
                for(int i=0;i<room.Monsters.Length;i++)await Kill(f,checked((ushort)(first+i)));
            }
            Check.True(f.Run.DungeonCleared);
            Check.Equal(dungeon==MemoryDaily?56:definition.Rooms.Sum(room=>room.Monsters.Length),f.Run.DeadActors.Count);
            Check.Equal(expectedWeight,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
            int boss=Enumerable.Range(0,f.Run.Scene!.Monsters.Length).Last(i=>f.Run.Scene.Monsters[i].Type==3&&!f.Run.Scene.Monsters[i].Dummy);
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+boss));
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(actor,character.Id))).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock)).Result);
            await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock);
            var result=LocalDungeonSettlementRules.ReadResult(f.Assets,f.Run,LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run));
            Check.True(result.PaidCardReward!.Surprise);Check.Equal(dungeon>=100000178?100000U:70000U,result.PaidCardReward.Cost);
            Check.Equal((byte)1,result.SpecialReward!.Ordinal);Check.Equal(dungeon,result.SpecialReward.DungeonId);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock)).Result);
            var grants=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Grants;
            Check.True(grants.All(g=>g.InstanceId!=Guid.Empty));
            var beforePaid=f.Assets.Gold;
            Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock)).Result);
            Check.Equal(beforePaid-result.PaidCardReward!.Cost+result.PaidCardReward.Gold,f.Assets.Gold);
            long revision=f.Assets.Revision;string items=JsonSerializer.Serialize(LocalItemRules.All(f.Assets));
            await Execute(f,Free(true),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock);
            await Execute(f,Paid(),rewards:gold,paidRewards:premium,specialRewards:special,timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var durable=await cold.ReadAssetsAsync(account,default);
            Check.Equal(items,JsonSerializer.Serialize(LocalItemRules.All(durable)));
            Check.Equal((byte)1,LocalDungeonSpecialRewardRules.Used(durable,LocalProgressionRules.DayKey(clock.Now),dungeon));
            evidence.Add(new{difficulty,Actors=f.Run.DeadActors.Count,FreeItems=grants,Gold=durable.Gold,Revision=durable.Revision,
                ClientUI="NOT_OBSERVED",SceneTransitions="Synthetic loaded scenes; actual PVF actors and MySQL claims"});
        }
        string file=dungeon==MemoryDaily?"memory-resource-settlement.json":$"farming-{dungeon}-resource-settlement.json";
        File.WriteAllText(Path.Combine(Program.Work,file),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}

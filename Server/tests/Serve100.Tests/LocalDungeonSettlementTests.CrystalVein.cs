using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 水晶矿脉146 map53627：没有阻塞 spawn 的剧情清房 Boss 房，房间里唯一的任务是宽被动
    // 80454（任务3446 的 hunt 目标）。加载即清房，客户端不发 C117，服务端用 actor=0 合成
    // 确认进结算；结算前必须先等房间任务目标（80454）被原生移除报告推进。
    private static async Task CrystalVein146ScriptedClear()
    {
        var room=new LocalDungeonRoom(0,0,53627,[new(107003988,1,0){BlocksRoom=false}])
            {PassiveObjectCodes=[80454]};
        await using var f=await Seed("crystal-vein-146",room);
        f.Run=f.Run with
        {
            Definition=f.Run.Definition! with {Id=146,MazeIndex=0,BossX=0,BossY=0,
                QuestConnections=ImmutableHashSet.Create((ushort)3446)},
            Room=room,
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0)),
            DungeonCleared=true,ClearElapsedMilliseconds=900
        };
        // 无阻塞 spawn 的 Boss 房按剧本清场认定；actor 0 是权威确认目标。
        Check.True(LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        Check.Equal((ushort?)0,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        // 有阻塞 spawn 就不算剧本清场。
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(
            f.Run with {Room=room with {Monsters=[new(107003988,1,0){BlocksRoom=true}]}}));
        // 房间已有死亡记录时也不走 actor0。
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(
            f.Run with {DeadActors=ImmutableHashSet.Create((ushort)402)}));
        // 宽被动 80454 是任务3446 在本房间的目标，走 Quest3446 的独立来源版本。
        Check.Equal((ushort)3446,LocalDungeonCombatRules.WidePassiveQuest(80454,146,53627));
        Check.True(LocalDungeonCombatRules.SupportedWidePassive(f.Run,room,80454));
        Check.Equal(LocalDungeonCombatRules.Quest3446PassiveVersion,
            LocalDungeonCombatRules.PassiveSourceVersion(80454));
        // actor=0 的 39 字节确认能进结算，且零击杀权重不阻断结算结果。
        var owner=f.Account.Selected!.Id;
        var entered=await Execute(f,Confirmation(0,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(0U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
    }
}

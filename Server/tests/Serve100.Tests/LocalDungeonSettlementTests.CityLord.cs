using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 真实 PVF：副本15 迷宫5（任务3190「光之城主」）Boss 房 (1,0) map57979，
    // 15 只生成行；idx4/idx9/idx11 是三只 63525 真实 Boss，idx10 是 dummy 63821。
    private static LocalDungeonRoom CityLordRoom()=>new(1,0,57979,[
        new(700,25,0),new(700,25,0),new(700,25,0),new(701,25,0),
        new(63525,25,3),
        new(701,25,0),new(700,25,0),new(700,25,0),new(700,25,0),
        new(63525,25,3),
        new LocalDungeonMonster(63821,25,3){Dummy=true},
        new(63525,25,3),
        new(65485,25,0),new(65488,25,0),new(65512,25,0)]);
    private static LocalDungeonDefinition CityLordDefinition(LocalDungeonRoom room)
        =>new(15,1,5,1,0,room){ResourceHash=new('A',64),Rooms=[room],
            QuestConnections=ImmutableHashSet.Create((ushort)3190)};
    private static LocalDungeonDefinition CityLordRunDefinition(Fixture f,LocalDungeonRoom room)
        =>f.Run.Definition! with {Id=15,MazeIndex=5,BossX=1,BossY=0,Rooms=[room],
            QuestConnections=ImmutableHashSet.Create((ushort)3190)};

    // 精确绑定：只有「副本15/迷宫5/任务3190/map57979/idx11/63525/零行ownerFFFF reason7」
    // 这一条结尾电影销毁报文可以借 Boss 房清理路径；其余形状一律拒绝。
    private static async Task CityLordEndingBossPreciseBinding()
    {
        var room=CityLordRoom();var definition=CityLordDefinition(room);
        ushort first=409;
        var report=Report(first+11,ushort.MaxValue,7);
        Check.True(LocalDungeonCombatRules.IsCityLordEndingBoss(report,room,11,definition));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(report,room,11,15,definition));
        // 不传 definition 时仍走原有按 dungeonId 的判定，证明 15 没有被整副本放宽。
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(report,room,11,15));
        // 副本15 的生产路径即使被喂了任务号 3190 当 dungeonId，也绝不能回落到旧粗放绑定：
        // 换掉一行冻结生成行后，旧规则（只数非 dummy Type3 数量）仍会命中，而精确规则
        // 不会；此时整体必须拒绝，否则「任务号当副本号」的老毛病仍可绕过精确绑定。
        var drifted=room with {Monsters=room.Monsters.SetItem(0,new(99999,25,0))};
        Check.True(LocalDungeonCombatRules.IsPalaceOfLoadEndingBoss(drifted,11,3190));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,drifted,11,definition));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(report,drifted,11,3190,definition));
        // 既有 3190 剧情副本合成绑定（definition=null）保持原样，不受本次改动影响。
        var legacy=new LocalDungeonRoom(0,0,57979,[new(63525,70,3),new(63525,70,3),new(63525,70,3)]);
        Check.True(LocalDungeonCombatRules.IsPalaceOfLoadEndingBoss(legacy,0,3190));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(Report(first,ushort.MaxValue,7),legacy,0,3190));

        // 错误副本号（含把任务号 3190 当副本号的旧绑定）、错误迷宫、错误任务、
        // 副本定义里的 Boss 房坐标与房间不一致。
        foreach(var wrong in new[]{
            definition with {Id=3190U},definition with {Id=14U},definition with {Id=16U},
            definition with {MazeIndex=4},definition with {MazeIndex=6},
            definition with {BossX=2},definition with {BossY=1},
            definition with {QuestConnections=ImmutableHashSet.Create((ushort)3188)},
            definition with {QuestConnections=ImmutableHashSet.Create((ushort)3191)},
            definition with {QuestConnections=ImmutableHashSet<ushort>.Empty}})
            Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,room,11,wrong));
        // 错误地图、错误房间坐标、错误 actor/index（含两只必须正常击杀的 Boss 与 dummy）。
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,room with {MapId=57980},11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,room with {X=2},11,definition));
        foreach(int i in new[]{0,4,9,10,12,14})
            Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(Report(first+i,ushort.MaxValue,7),room,i,definition));
        // 冻结资源被改动：第三只 Boss 换代码、dummy 行被替换、房间少了生成行。
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
            room with {Monsters=room.Monsters.SetItem(11,new(59521,25,3))},11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
            room with {Monsters=room.Monsters.SetItem(10,new(700,25,0))},11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
            room with {Monsters=room.Monsters.RemoveAt(14)},11,definition));
        // 整房生成序列冻结：任意一行（含与放行无关的普通怪）被替换、改动 type/dummy、
        // 挂上 AIC，或房间被塞入剧情销毁规则，都不再认作这间 Boss 房。
        Check.True(LocalDungeonCombatRules.IsCityLordFrozenBossRoom(room));
        foreach(int i in new[]{0,1,3,5,6,8,12,13,14})
            Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
                room with {Monsters=room.Monsters.SetItem(i,new(99999,25,0))},11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
            room with {Monsters=room.Monsters.SetItem(0,new LocalDungeonMonster(700,25,0){AiScriptIndex=1})},11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(report,
            room with {CinematicDestroys=[new(0,105,null,new('F',64))]},11,definition));
        // 报文形状：玩家归属、reason0/6、带统计行、GM 授权都不得借用剧情销毁通道。
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(Report(first+11,1,7),room,11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(Report(first+11,ushort.MaxValue,0),room,11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(Report(first+11,ushort.MaxValue,6),room,11,definition));
        Check.True(!LocalDungeonCombatRules.IsCityLordEndingBoss(
            Report(first+11,ushort.MaxValue,7,(0x0111,1,1000,1,7)),room,11,definition));

        // 真实 PVF 冻结资源必须与本次绑定逐项一致（资源漂移会先在这里失败）。
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var actual=new LocalDungeonCatalog(resources,quests).PreparedDefinitions().Single(d=>d.Id==15&&d.MazeIndex==5);
        Check.True(actual.QuestConnections.Contains((ushort)3190));
        Check.True(actual.BossX==1&&actual.BossY==0);
        var bossRoom=actual.Rooms.Single(r=>r.MapId==57979);
        Check.Equal(15,bossRoom.Monsters.Length);
        Check.True(bossRoom.CinematicDestroys.IsEmpty);
        foreach(int i in new[]{4,9,11})Check.True(bossRoom.Monsters[i] is {Code:63525,Type:3,Dummy:false});
        Check.True(bossRoom.Monsters[10] is {Code:63821,Type:3,Dummy:true});
        Check.True(LocalDungeonCombatRules.IsCityLordFrozenBossRoom(bossRoom));
        Check.True(LocalDungeonCombatRules.IsCityLordEndingBoss(report,bossRoom,11,actual));
        await Task.CompletedTask;
    }

    // 端到端：两只 63525 正常击杀留下更早收据后，第三只的零行 reason7 报文被接受
    // （零奖励零经验），同一永久收据重放稳定；依赖缺失时仍不能绕过 Boss 清理保护。
    // 原生流程：三只 Boss 全灭即清房，剩余小怪由客户端通关动画自行移除。
    private static async Task CityLordEndingBossSettlement()
    {
        var room=CityLordRoom();
        await using var f=await Seed("city-lord-3190-clear",room);
        f.Run=f.Run with {Definition=CityLordRunDefinition(f,room),
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var defeated=f.Run with {DeadActors=ImmutableHashSet.Create(
            (ushort)(first+4),(ushort)(first+9),(ushort)(first+11))};
        Check.True(LocalDungeonCombatRules.CityLordBossesDefeated(defeated,room));
        // 精确绑定：只少一只 Boss、错误副本/迷宫/任务/Boss房坐标、整房序列漂移，
        // 或房间被塞入剧情销毁规则，一律回落到「阻塞怪全灭」的旧判定。
        foreach(int missing in new[]{4,9,11})
            Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(
                defeated with {DeadActors=defeated.DeadActors.Remove((ushort)(first+missing))},room));
        foreach(var wrong in new[]{
            CityLordRunDefinition(f,room) with {Id=14U},
            CityLordRunDefinition(f,room) with {Id=3190U},
            CityLordRunDefinition(f,room) with {MazeIndex=4},
            CityLordRunDefinition(f,room) with {BossX=2},
            CityLordRunDefinition(f,room) with {QuestConnections=ImmutableHashSet<ushort>.Empty}})
            Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(defeated with {Definition=wrong},room));
        Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(defeated,room with {MapId=57980}));
        Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(defeated,room with {X=2}));
        Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(defeated,
            room with {Monsters=room.Monsters.SetItem(0,new(99999,25,0))}));
        Check.True(!LocalDungeonCombatRules.CityLordBossesDefeated(defeated,
            room with {CinematicDestroys=[new(0,105,null,new('F',64))]}));
        // 通用 RoomCleared 本身没有被放宽，只有两处通关判定接受「Boss 全灭」。
        Check.True(!LocalDungeonCombatRules.RoomCleared(defeated,room));

        for(int i=0;i<10;i++)await Kill(f,(ushort)(first+i));
        Check.True(!f.Run.DungeonCleared);
        var report=Report(first+11,ushort.MaxValue,7);
        var effect=await Combat(f,report);
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Drops.IsEmpty);
        Check.True(f.Run.DeadActors.Contains((ushort)(first+11)));
        // Boss 全灭即通关：dummy idx10 与 idx12/13/14 的普通怪仍没有死亡收据。
        Check.True(f.Run.DungeonCleared);
        Check.True(LocalDungeonCombatRules.CityLordBossesDefeated(f.Run,room));
        Check.True(!f.Run.DeadActors.Contains((ushort)(first+10)));
        Check.True(!f.Run.DeadActors.Contains((ushort)(first+12)));
        // 结算证明必须能在「Boss 全灭即清房」下生成，否则 C117 仍会停在 pending。
        LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run,(ushort)(first+4),ImmutableArray.Create((byte)1));
        // 任务 3190 的完成对话/领奖(C33/C34)：未上报死亡的小怪没有独立收据，旧校验
        // 逐只 ReadCommittedDeath 会抛 "A committed spawn death receipt is missing"
        // (ACK34 error7 → 客户端「任务领取失败」)，任务链因此卡住。现在必须凭三只
        // Boss 的真实永久收据 + 已提交清房事实通过领奖证据校验。
        var quest=LocalQuestCatalog.Parse(3190,LocalGameplayRulesTests.MeetNpc
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","57979\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n15 -1\n[/dungeon info]\n");
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var receipts=ImmutableHashSet.Create(
            LocalDungeonCombatRules.RoomKey(f.Run,room)+":"+quest.Data[0],
            LocalDungeonCombatRules.DeathKey(f.Run,room,(ushort)(first+11)));
        var claimant=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(3190,new(quest.Hash,[0],receipts))}}};
        LocalQuestsRules.RequireCompletedDungeonObjective(claimant,f.Assets,quest,catalog,f.Run,f.Account);
        Check.True(LocalDungeonCombatRules.CityLordCommittedBossRoomClear(f.Account,f.Assets,f.Run,room));
        // 精确绑定：错误副本号、资源漂移或缺失任一 Boss 收据，都回落到逐只通用
        // 校验并被拒绝，绝不能靠电影清理绕过任务领奖。
        foreach(var wrong in new[]{f.Run with {Definition=f.Run.Definition! with {Id=14U}},
            f.Run with {DeadActors=f.Run.DeadActors.Remove((ushort)(first+9))}})
            Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(
                claimant,f.Assets,quest,catalog,wrong,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CityLordCommittedBossRoomClear(
            f.Account,f.Assets with {Receipts=f.Assets.Receipts.Remove(
                LocalDungeonCombatRules.DeathKey(f.Run,room,(ushort)(first+11)))},f.Run,room));
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,
            ((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        // 改过形状的同一收据不能蒙混重放。
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(68,0)}),
            "Changed city lord ending report replay");

        // 只击杀一只 Boss：第三只仍应等待其余 Boss 的正式死亡收据，绝不能 Accepted。
        await using var waiting=await Seed("city-lord-3190-waiting",room);
        waiting.Run=waiting.Run with {Definition=CityLordRunDefinition(waiting,room),
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort waitingFirst=LocalDungeonNavigation.ActorBase(waiting.Run with {Room=room});
        await Kill(waiting,(ushort)(waitingFirst+4));
        var pending=(LocalDungeonCombatOutcome)waiting.Apply(
            await Combat(waiting,Report(waitingFirst+11,ushort.MaxValue,7))).Outcome!;
        Check.True(pending.Result!=LocalDungeonCombatStatus.Accepted,pending.Reason??pending.Status);
        Check.True(!waiting.Run.DeadActors.Contains((ushort)(waitingFirst+11)));

        // 一只小怪都不打：两只 Boss 正式击杀 + 第三只结尾电影销毁即通关。
        await using var bossOnly=await Seed("city-lord-3190-bosses-only",room);
        bossOnly.Run=bossOnly.Run with {Definition=CityLordRunDefinition(bossOnly,room),
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort bossFirst=LocalDungeonNavigation.ActorBase(bossOnly.Run with {Room=room});
        await Kill(bossOnly,(ushort)(bossFirst+4));
        await Kill(bossOnly,(ushort)(bossFirst+9));
        Check.True(!bossOnly.Run.DungeonCleared);
        var ending=(LocalDungeonCombatOutcome)bossOnly.Apply(
            await Combat(bossOnly,Report(bossFirst+11,ushort.MaxValue,7))).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,ending.Result);
        Check.True(bossOnly.Run.DungeonCleared);
        Check.True(!bossOnly.Run.DeadActors.Contains((ushort)(bossFirst+0)));
        Check.True(!bossOnly.Run.DeadActors.Contains((ushort)(bossFirst+12)));
        long bossRevision=bossOnly.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,
            ((LocalDungeonCombatOutcome)bossOnly.Apply(
                await Combat(bossOnly,Report(bossFirst+11,ushort.MaxValue,7))).Outcome!).Result);
        Check.Equal(bossRevision,bossOnly.Assets.Revision);
    }
}

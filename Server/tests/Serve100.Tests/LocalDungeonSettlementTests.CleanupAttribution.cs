using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // Native C39 layouts used by the attribution cases below: a 74-byte report is
    // the zero-statistics removal shape, any other size carries 14-byte rows.
    internal static LocalDungeonDeathCommand Report(int actor,ushort owner,byte reason,params (ushort Kind,ushort Actor,ulong Damage,ushort Hits,ushort Tail)[] rows)
    {
        var body=new byte[74+14*rows.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
        body[30]=(byte)rows.Length;
        for(int i=0;i<rows.Length;i++)
        {
            var row=body.AsSpan(31+14*i,14);
            BinaryPrimitives.WriteUInt16LittleEndian(row,rows[i].Kind);
            BinaryPrimitives.WriteUInt16LittleEndian(row[2..],rows[i].Actor);
            BinaryPrimitives.WriteUInt64LittleEndian(row[4..],rows[i].Damage);
            BinaryPrimitives.WriteUInt16LittleEndian(row[12..],rows[i].Hits);
        }
        body[68+14*rows.Length]=reason;
        return new((uint)actor,owner,body.ToImmutableArray());
    }
    private static async Task CounterAttackFleeCleanup()
    {
        // 85 追击歼灭战 map92426 房间(0,1)：5 个普通士兵 61175 + 4 个「逃跑的士兵」
        // 65682。逃跑士兵由 AI 脚本撤离，客户端按零行 owner=FFFF reason6 上报，
        // 服务端只把这几行记为脚本移除，房间才能清掉开门。
        var room=new LocalDungeonRoom(0,1,92426,[
            new(61175,58,0),new(61175,58,0),new(61175,58,0),new(61175,58,0),new(61175,58,0),
            new(65682,58,0),new(65682,58,0),new(65682,58,0),new(65682,58,0)]);
        Check.True(LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,5,85));
        Check.True(LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,8,85));
        // 同一个房间里的可击杀士兵、其它副本、其它地图都不许借用这条路径。
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,0,85));
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room,5,86));
        Check.True(!LocalDungeonCombatRules.IsCounterAttackFleeCleanup(room with {MapId=92427},5,85));
        await using var f=await Seed("counter-attack-flee",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=85,MazeIndex=1,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)1)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1))};
        var run=f.Run;var account=f.Account;var assets=f.Assets;
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var flee=Report(first+5,ushort.MaxValue,6);
        Check.Equal((ushort)(first+5),
            LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,cleanupActor:(ushort)(first+5),endingReport:flee));
        // 可击杀士兵不是脚本撤离对象：仍以“不在Boss房”拒绝。
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,
            cleanupActor:first,endingReport:Report(first,ushort.MaxValue,6)));
        // reason0 的普通死亡报告不能借 reason6/7 的脚本移除通道。
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.CommittedCleanupBoss(account,assets,run,room,
            cleanupActor:(ushort)(first+5),endingReport:Report(first+5,ushort.MaxValue,0)));
        await Task.CompletedTask;
    }
    private static async Task DummyOnlyBossRoomCleanup()
    {
        // 141 布万加修炼场 maze3 map92139：唯一 Type3 是 dummy Boss 63821，客户端
        // 在演出结束时以 owner=FFFF、零行 reason7 上报场景移除。没有真实 Boss 可
        // 依赖时放行自依赖清理，房间可清、可通关、可进结算。
        var room=new LocalDungeonRoom(3,1,92139,[new(63821,58,3){Dummy=true}]);
        await using var f=await Seed("dummy-only-boss",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=141,MazeIndex=3,BossX=3,BossY=1},
            Visited=ImmutableHashSet.Create(((byte)3,(byte)1)),InitializedRooms=ImmutableHashSet.Create(((byte)3,(byte)1))};
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var effect=await Combat(f,Report(actor,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Drops.IsEmpty);
        var entered=await Execute(f,Confirmation(actor,f.Account.Selected!.Id));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    private static async Task HazeCityEndingMovieBossCleanup()
    {
        // 92 雾都赫伊斯 maze5 Boss房(3,0) map91277：6 行里 派普·乔56033（idx3）是
        // 正常战斗 Boss；范·弗拉丁107000145（idx5）由结尾电影零行 reason7 销毁。
        var room=new LocalDungeonRoom(3,0,91277,[
            new(61245,76,0),new(61245,76,0),new(61245,76,0),new(56033,76,3),new(61245,76,0),new(107000145,76,3)]);
        var movie=Report(1040,ushort.MaxValue,7);
        Check.True(LocalDungeonCombatRules.IsHazeCityEndingMovieBoss(room,5,92));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(movie,room,5,92));
        // 真正的战斗 Boss 不能拿电影销毁蒙混；其它地图/副本也不套用。
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1038,ushort.MaxValue,7),room,3,92));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1040,ushort.MaxValue,7),room with {MapId=91243},5,92));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(1040,ushort.MaxValue,7),room,5,85));
        // 带统计行或玩家归属的普通击杀不是电影销毁形状。
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(
            Report(1040,ushort.MaxValue,7,(0x0111,1,10,2,0)),room,5,92));
        await Task.CompletedTask;
    }
    private static async Task SelfInflictedDeathCleanup()
    {
        // 3340 堕落者的盗贼：1082 石像被自己投掷的手雷炸死，客户端以 owner=FFFF
        // 上报且唯一参与者就是死者自身。只有已确认会自伤的模板允许走这条无归属
        // 免奖励清房路径，任意怪物伪造自伤仍然拒绝。
        var room=new LocalDungeonRoom(1,0,93001,[new(1082,30,0),new(1082,30,0)]);
        var definition=new LocalDungeonDefinition(3340,30,1,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3340],definition,30)
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var self=Report(actor,ushort.MaxValue,0,(0x0211,(ushort)actor,180,24,0));
        Check.True(LocalDungeonCombatRules.SelfParticipantDeath(self));
        Check.True(LocalDungeonCombatRules.IsUnattributedDeath(self,room.Monsters[0]));
        Check.True(LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,self));
        Check.True(LocalDungeonCombatRules.AllowsSelfInflictedDeath(room.Monsters[0]));
        Check.True(!LocalDungeonCombatRules.AllowsSelfInflictedDeath(new LocalDungeonMonster(65682,30,0)));
        // 参与者不是自己的普通无归属死亡不能进入自伤通道。
        var other=Report(actor,ushort.MaxValue,0,(0x0211,(ushort)(actor+1),180,24,0));
        Check.True(!LocalDungeonCombatRules.SelfParticipantDeath(other));
        await Task.CompletedTask;
    }
    private static async Task AntonTowerUpperCleanup()
    {
        // 236 擎天之柱上部 room(1,0) map310046：Type3 Boss 107005001、Type0 虚空之弗曼本体
        // 107005002、Type3 dummy 62824（不阻塞）。Boss 脚本死亡后客户端用零行
        // owner=FFFF reason7 移除 Type0 本体。
        // 上游的 IsBossCleanupReport 是宽松版（只看 body[30]==0 + Type<3||Dummy，不看
        // reason），所以 Type0 本体本来就认作 cleanup，再由 CommittedCleanupBoss 强制
        // Boss 先行收据。这条用例就是钉住"上游已覆盖"，避免以后有人再补一份白名单。
        var room=new LocalDungeonRoom(1,0,310046,[new(107005001,100,3),new(107005002,100,0),new(62824,100,3,false){Dummy=true}]);
        await using var f=await Seed("anton-tower-upper",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=236,MazeIndex=0,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        Check.True(LocalDungeonCombatRules.IsBossCleanupReport(Report(first+1,ushort.MaxValue,7),room.Monsters[1]));
        // Boss 还活着时清理先挂起（Deferred），等 Boss 死亡收据提交后再 drain。
        var early=await Combat(f,Report(first+1,ushort.MaxValue,7));
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)early.Outcome!).Result);
        f.Apply(early);
        await Kill(f,first);
        foreach(ushort actor in f.Run.PendingBossCleanup.Keys.Order().ToArray())
        {
            var drained=await CombatAny(f,new LocalDungeonDrainCleanupCommand(f.Run.RunId,actor));
            Check.Equal(LocalDungeonCombatStatus.Accepted,drained.Result);
        }
        Check.True(f.Run.PendingBossCleanup.IsEmpty);
        Check.True(f.Run.DungeonCleared);
    }
    private static async Task ScriptedClearSettlement()
    {
        // 3260 黄金矿洞 map70107：房间 [monster team]=0，只有一个友方 NPC 66417，没有
        // 可击杀目标。加载即清房通关，客户端不发 C117 —— 服务端用 actor=0 合成确认。
        var emptyRoom=new LocalDungeonRoom(1,0,70107,[new(66417,70,0){BlocksRoom=false}]);
        await using var f=await Seed("scripted-clear-room",emptyRoom);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=3260,MazeIndex=1,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0)),
            DungeonCleared=true,ClearElapsedMilliseconds=1234};
        Check.True(LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        // 有阻塞 spawn 的房间不算剧本清场（必须先杀掉）。
        f.Run=f.Run with {Room=emptyRoom with {Monsters=[new(66417,70,0){BlocksRoom=true}]}};
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        // 有死亡记录的房间走正常 Boss 确认路径。
        f.Run=f.Run with {Room=emptyRoom,DeadActors=ImmutableHashSet.Create((ushort)402)};
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(f.Run));
        f.Run=f.Run with {DeadActors=ImmutableHashSet<ushort>.Empty};
        // actor=0 的确认只在"本房没有任何阻塞 spawn"时被接受。
        var owner=f.Account.Selected!.Id;
        static byte[] Confirmation(ushort owner,ushort actor)
        {
            var body=new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(body,owner);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),actor);
            return body;
        }
        var target=LocalDungeonSettlementRules.ConfirmationTarget(f.Account,f.Assets,f.Run,
            new LocalDungeonBossConfirmationCommand(0,owner,Confirmation(owner,0).ToImmutableArray()));
        Check.Equal((byte)3,target.Type);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ConfirmationTarget(f.Account,f.Assets,
            f.Run with {Room=emptyRoom with {Monsters=[new(66417,70,0){BlocksRoom=true}]}},
            new LocalDungeonBossConfirmationCommand(0,owner,Confirmation(owner,0).ToImmutableArray())));
        // 结算证明：actor=0 + 无阻塞 spawn + 无死亡 → 允许生成 entry，BossActor 为 0。
        var input=LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run,0,Confirmation(owner,0).ToImmutableArray());
        Check.Equal((ushort)0,input.BossActor);
        Check.Equal(3260U,input.Dungeon);
        // 有死亡的房间不能用 actor=0 蒙混结算。
        Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.Proof(f.Account,f.Assets,
            f.Run with {DeadActors=ImmutableHashSet.Create((ushort)402)},0,Confirmation(owner,0).ToImmutableArray()));
        // 格兰迪发电站 104 map76617：唯一阻塞怪是 Type0 61273 + 电影销毁 movie2521。
        // 它的电影销毁收据就是通关事实，确认目标用这只怪自己（不是 actor 0）。
        var movieRule=new LocalDungeonCinematicDestroyRule(0,2521,null,new string('A',64));
        var movieRoom=new LocalDungeonRoom(1,0,76617,[new(61273,70,0)]){CinematicDestroys=[movieRule]};
        await using var movie=await Seed("movie-type0-boss",movieRoom);
        movie.Run=movie.Run with {Definition=movie.Run.Definition! with {Id=104,MazeIndex=1,BossX=1,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)1,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)0)),
            DungeonCleared=true,ClearElapsedMilliseconds=99};
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run) is null);
        ushort movieActor=LocalDungeonNavigation.ActorBase(movie.Run with {Room=movieRoom});
        movie.Run=movie.Run with {DeadActors=ImmutableHashSet.Create(movieActor)};
        Check.Equal(movieActor,LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run));
        // 同样是 Type0 但**没有**电影销毁规则的房间不算剧本房，不能被合成确认。
        movie.Run=movie.Run with {Room=movieRoom with {CinematicDestroys=[]}};
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(movie.Run) is null);
    }
    private static async Task DungeonClearEvidenceRules()
    {
        // I-0057 通关用假 Boss：75100 是「地下城通关用_自爆BOSS(假Boss)」，Type 仍是
        // 普通怪、独自占 Boss 房，客户端不把它当 Boss 也不发 C117。它的普通击杀收据
        // 就是通关事实，没有这条判定会一直卡在 DungeonCleared=false。
        var fakeRoom=new LocalDungeonRoom(0,0,76387,[new(75100,70,0)]);
        await using var fake=await Seed("fake-boss-clear",fakeRoom);
        fake.Run=fake.Run with {Definition=fake.Run.Definition! with {Id=53,MazeIndex=2,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort fakeActor=LocalDungeonNavigation.ActorBase(fake.Run with {Room=fakeRoom});
        await Kill(fake,fakeActor);
        Check.True(fake.Run.DungeonCleared);
        // I-0051 剧情清图 Boss 房：全 Type0，结束电影销毁后按脚本清场通关。
        // 电影销毁本身要过 CinematicDestroy.Prepare 的任务/资源校验，这里只测判定层。
        var scriptedRoom=new LocalDungeonRoom(0,0,76317,[new(65235,70,0)]);
        var scriptedDefinition=new LocalDungeonDefinition(3343,70,1,0,0,scriptedRoom){ResourceHash=new('A',64)};
        ushort scriptedFirst=LocalDungeonNavigation.ActorBase(
            new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3343],scriptedDefinition){Room=scriptedRoom});
        var scriptedState=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3343],scriptedDefinition)
            {Room=scriptedRoom,DeadActors=ImmutableHashSet.Create(scriptedFirst)};
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(scriptedState,scriptedRoom,cinematic:true));
        // 没有电影销毁证明时，全 Type0 房不算通关（必须真的发生过脚本销毁）。
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(scriptedState,scriptedRoom,cinematic:false));
        // 普通房间（既没有 Type3、也没有假 Boss 75100）不能靠这条判定蒙混通关。
        var ordinaryRoom=new LocalDungeonRoom(0,0,70001,[new(61175,70,0)]);
        await using var ordinary=await Seed("ordinary-no-boss",ordinaryRoom);
        ordinary.Run=ordinary.Run with {Definition=ordinary.Run.Definition! with {Id=3000,MazeIndex=1,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        await Kill(ordinary,LocalDungeonNavigation.ActorBase(ordinary.Run with {Room=ordinaryRoom}));
        Check.True(!ordinary.Run.DungeonCleared);
    }
    private static async Task PalaceOfLoadEndingBossCleanup()
    {
        // 3190 城主宫殿 map57979：三个同代码 63525 的 Boss。前两个正常击杀，第三个
        // 被结尾电影销毁，客户端只报零行 owner=FFFF reason7 —— 其余 Boss 都已有
        // 更早的死亡收据，所以它按清场对象处理，房间才能清掉、任务3190 才能完成。
        var room=new LocalDungeonRoom(0,0,57979,[new(63525,70,3),new(63525,70,3),new(63525,70,3)]);
        await using var f=await Seed("palace-of-load",room);
        f.Run=f.Run with {Definition=f.Run.Definition! with {Id=3190,MazeIndex=1,BossX=0,BossY=0},
            Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        // 同代码三只 Boss 只有一只能被规则认成"结尾电影销毁"之前，必须先确认
        // 白名单只放行 63525 且要求房内确有多只非 dummy Type3。
        Check.True(LocalDungeonCombatRules.IsPalaceOfLoadEndingBoss(room,0,3190));
        Check.True(LocalDungeonCombatRules.IsCinematicBossCleanup(Report(first,ushort.MaxValue,7),room,0,3190));
        Check.True(!LocalDungeonCombatRules.IsPalaceOfLoadEndingBoss(room,0,3191));
        Check.True(!LocalDungeonCombatRules.IsPalaceOfLoadEndingBoss(room with {MapId=57980},0,3190));
        Check.True(!LocalDungeonCombatRules.IsCinematicBossCleanup(Report(first,2,7),room,0,3190));
        // 前两只正常击杀。
        await Kill(f,first);
        await Kill(f,checked((ushort)(first+1)));
        Check.True(!f.Run.DungeonCleared);
        // 第三只由结尾电影销毁，零行 reason7。
        var effect=await Combat(f,Report(first+2,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(0U,outcome.ExperienceAward);
    }
    private static async Task PlayerAssistedKillReport()
    {
        // 副本85 尾刀：宠物/召唤/APC 补最后一刀时原生 owner=FFFF，但统计行仍是
        // 当前玩家的 0x0111 行（可能再附 APC / 敌方行）。这类死亡按玩家参与接受，
        // 但不再是玩家击杀，战令战斗证明必须排除它。
        var monster=new LocalDungeonMonster(61175,58,0);
        var playerStatistics=Report(429,ushort.MaxValue,0,(0x0111,2,180,24,0));
        Check.True(LocalDungeonCombatRules.PlayerAssistedKill(playerStatistics,monster,2));
        var mixed=Report(429,ushort.MaxValue,0,(0x0111,2,180,24,0),(0xF111,405,60,8,0));
        Check.True(LocalDungeonCombatRules.PlayerAssistedKill(mixed,monster,2));
        // 首行不是当前玩家的统计行（例如 APC 先手）不接受。
        var apcFirst=Report(429,ushort.MaxValue,0,(0xF111,405,180,24,0));
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(apcFirst,monster,2));
        // 尾字节非 0（非普通死亡）不接受。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(Report(429,ushort.MaxValue,7,(0x0111,2,180,24,0)),monster,2));
        // 有归属的报告不需要走这条通道。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(Report(429,2,0,(0x0111,2,180,24,0)),monster,2));
        // Type3 Boss / 剧情终点的 AIC 击杀（owner=FFFF + 玩家统计行）不能被当成
        // 助手尾刀放行，否则会绕过剧情终点合同。
        Check.True(!LocalDungeonCombatRules.PlayerAssistedKill(playerStatistics,new LocalDungeonMonster(2004,32,3),2));
        // 读回/结算复核路径必须用玩家角色 id 而不是怪物 actor id 放行：owner=FFFF 的
        // 助手尾刀提交成功后，结算死亡复核曾拿 actor 当玩家 uid → 永远拒绝（I-0127，
        // 恐怖的信息地 312 map76918 actor1369）。这里只验证"提交→读回"这条链路：
        // 普通 Type0 房不再自动判通关（评审意见：DungeonClear 不得对普通 Type0 房放行）。
        var room=new LocalDungeonRoom(0,0,901,[new LocalDungeonMonster(65740,90,0)]);
        await using var f=await Seed("dungeon-assisted-kill-settlement",room);
        var owner=f.Account.Selected!.Id;
        var effect=await Combat(f,Report(402,ushort.MaxValue,0,(0x0111,owner,180,24,0)));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.True(!f.Run.DungeonCleared,"An ordinary Type0 room must not auto-clear");
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402).DungeonCleared==false);
        await Task.CompletedTask;
    }
}

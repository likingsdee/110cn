using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 地下城通关用假 Boss(75100，怪物名“地下城通关用_自爆BOSS(假Boss)”): 100 级新副本里
    // 通用的通关占位 Boss，独自占据 Boss 房但 Type 仍是普通怪。客户端不把它当 Boss，
    // 击杀后不发 C117；服务端必须以这次普通击杀的永久收据认定副本清空，并由 Host 用
    // victim=该假 Boss 的 39 字节确认进入结算（实测倒悬的瞭望台 190 map70355）。
    private static async Task DungeonClearFakeBoss()
    {
        var room=new LocalDungeonRoom(0,0,901,[new LocalDungeonMonster(75100,50,0,true){Dummy=true}]);
        await using var f=await Seed("dungeon-clear-fake-boss",room);
        var owner=f.Account.Selected!.Id;
        Check.True((await Execute(f,Confirmation(402,owner))).Result is not LocalDungeonSettlementStatus.Entered);
        await Kill(f,402);
        Check.True(f.Run.DungeonCleared);
        var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402);
        Check.True(death.DungeonCleared);
        // Host 的剧本结算合成目标必须是假 Boss 本人（该房间没有 Type3 Boss，客户端不发 C117）。
        Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal((ushort)402,entered.ConfirmationActor);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        var durable=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.True(durable.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
        Check.True(durable.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
    }

    // 新的主线迷宫（钢铁之臂 192 map70425、能源熔炉 193 map70458）把通关占位怪标成
    // Type3+dummy（模板码 75100/70218 都会出现）：客户端仍不发 C117，服务端必须把
    // “Boss 房阻塞生成物全是 dummy 且已全部死亡”认定为通关，并用该占位怪的击杀收据
    // 合成结算确认；Type0 的非 75100 占位怪走同一规则。
    private static async Task DungeonClearPlaceholderBoss()
    {
        foreach(var monster in new[]
        {
            new LocalDungeonMonster(70218,89,3,true){Dummy=true},
            new LocalDungeonMonster(70001,89,0,true){Dummy=true}
        })
        {
            var room=new LocalDungeonRoom(0,0,901,[monster]);
            await using var f=await Seed("dungeon-clear-placeholder-"+monster.Code,room);
            var owner=f.Account.Selected!.Id;
            await Kill(f,402);
            Check.True(f.Run.DungeonCleared,monster.Code.ToString());
            Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
            var entered=await Execute(f,Confirmation(402,owner));
            Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
            Check.Equal((ushort)402,entered.ConfirmationActor);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        }
    }

    // 光之舞会(194) maze5 Boss 房 map70528：dummy 假 Boss 70205(Type3) + 普通小怪
    // (70314/70320 Type0)。客户端只把 dummy 当场景物，清完小怪也不会发 C117；房间
    // 阻塞生成物全灭且没有真 Type3 Boss 时必须按占位怪房补结算。
    private static async Task DungeonClearPlaceholderMixed()
    {
        var room=new LocalDungeonRoom(0,0,901,[new LocalDungeonMonster(70205,89,3,true){Dummy=true},
            new(70314,89,0,true),new(70320,89,0,true)]);
        await using var f=await Seed("dungeon-clear-placeholder-mixed",room);
        var owner=f.Account.Selected!.Id;
        await Kill(f,403);await Kill(f,404);
        Check.True(!f.Run.DungeonCleared);
        await Kill(f,402);
        Check.True(f.Run.DungeonCleared);
        Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
    }

    // 王的书库(195) maze5：前面房间正常击杀后进入空的舞台 Boss 房（map70575 无固定怪）。
    // 整局 DeadActors 非空不能阻止空房 actor0 合成；只有本房间自身有死亡时才拒绝。
    private static Task DungeonClearEmptyBossAfterEarlierDeaths()
    {
        var start=new LocalDungeonRoom(0,1,901,[new LocalDungeonMonster(11,1,0)]);
        var boss=new LocalDungeonRoom(0,0,902,[]);
        var definition=new LocalDungeonDefinition(9,1,0,0,0,start){Rooms=[start,boss],ResourceHash=new string('B',64)};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,5,[9],definition)
            {Room=boss,RunId=Guid.NewGuid(),DungeonCleared=true,
                InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)0,(byte)1),((byte)0,(byte)0))};
        ushort earlier=LocalDungeonNavigation.ActorBase(run with {Room=start});
        var damaged=run with {DeadActors=System.Collections.Immutable.ImmutableHashSet.Create(earlier)};
        Check.Equal((ushort?)0,LocalDungeonSettlementRules.ScriptedSettlementActor(damaged));
        Check.True(LocalDungeonSettlementRules.ScriptedClearSupported(damaged));
        // 本房间自己有非阻塞生成物且已死亡时不得再用 actor0 合成。
        var quietBoss=new LocalDungeonRoom(0,0,902,[new LocalDungeonMonster(12,1,0,false)]);
        var quietDefinition=new LocalDungeonDefinition(9,1,0,0,0,start){Rooms=[start,quietBoss],ResourceHash=new string('C',64)};
        var quietRun=run with {Definition=quietDefinition,Room=quietBoss};
        ushort own=LocalDungeonNavigation.ActorBase(quietRun with {Room=quietBoss});
        var ownDead=quietRun with {DeadActors=System.Collections.Immutable.ImmutableHashSet.Create(own)};
        Check.True(!LocalDungeonSettlementRules.ScriptedClearSupported(ownDead));
        return Task.CompletedTask;
    }

    // 诞生之圣所(5109) 的 Boss 房是单只 Type0 脚本标记怪（map312116 的74669），
    // 没有真 Type3 Boss：击杀它就是副本通关事实，Host 用它自己的收据补结算确认。
    private static async Task DungeonClearScriptedBossMarker()
    {
        // 只有白名单内的副本/地图/模板码才按脚本标记怪通关（5109 map312116 的 74669）。
        var room=new LocalDungeonRoom(0,0,312116,[new LocalDungeonMonster(74669,90,0,true)]);
        await using var f=await Seed("dungeon-clear-scripted-marker",room,dungeonId:5109);
        var owner=f.Account.Selected!.Id;
        await Kill(f,402);
        Check.True(f.Run.DungeonCleared);
        // 负例：同样的单只 Type0 房间，换到未登记的副本里不得被判通关。
        var ordinary=new LocalDungeonRoom(0,0,901,[new LocalDungeonMonster(74669,90,0,true)]);
        await using var g=await Seed("dungeon-clear-scripted-marker-negative",ordinary);
        await Kill(g,402);
        Check.True(!g.Run.DungeonCleared,"An unlisted Type0 marker room must not count as a clear");
        Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
    }

    // 恐怖的栖息地(312) map76928：唯一 Type3 Boss 74653 由 ACT 剧情 SET HP 0 击杀，
    // 客户端只报零行 owner=FFFF reason7（无第二 Boss 可依赖）。必须按脚本 Boss 死亡
    // 接受（零奖励），房间通关并正常结算。
    private static async Task DungeonScriptedBossKill()
    {
        var room=new LocalDungeonRoom(0,0,76928,[new LocalDungeonMonster(74653,90,3),new(65743,90,0)]);
        await using var f=await Seed("dungeon-scripted-boss-kill",room,dungeonId:312);
        var owner=f.Account.Selected!.Id;
        await Kill(f,403);
        var effect=await Combat(f,Report(402,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"scripted boss death rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }

    // 黑暗都市(291100308) maze3 Boss 房 map59593：唯一 Type3 107002763 由 ACT/剧情
    // 销毁（零行 owner=FFFF reason7），其余为 Type0 小怪；任务5962 是 ClearMap 59593。
    private static async Task DungeonDarkCityCinematicBoss()
    {
        var room=new LocalDungeonRoom(0,0,59593,[
            new(107002762,90,0),new(107002763,90,3),new(107002764,90,0),new(107002765,90,0)]);
        await using var f=await Seed("dungeon-dark-city-cinematic",room,dungeonId:291100308);
        var owner=f.Account.Selected!.Id;
        await Kill(f,402);await Kill(f,404);await Kill(f,405);
        Check.True(!f.Run.DungeonCleared);
        var effect=await Combat(f,Report(403,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"dark city scripted boss rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(403,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }

    // 皇家娱乐(291100317) maze6 Boss 房 map59860：唯一非 dummy Type3 70216 由 ACT
    // 剧情销毁（零行 owner=FFFF reason7），其它为 Type0 小怪 + 一只有人指引 dummy。
    private static async Task DungeonRoyalCasinoScriptedBoss()
    {
        var room=new LocalDungeonRoom(0,0,59860,[new(70216,93,3),new(107001877,93,0)]);
        await using var f=await Seed("dungeon-royal-casino-cinematic",room,dungeonId:291100317);
        var owner=f.Account.Selected!.Id;
        await Kill(f,403);
        Check.True(!f.Run.DungeonCleared);
        var effect=await Combat(f,Report(402,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"royal casino scripted boss rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 混沌王座(100002481) Boss房100003308：最终Boss 109013171由剧情以零行
    // owner=FFFF reason7终结；只放行该生成行，不误放行同房的另一只Type3。
    private static async Task DungeonChaosThroneScriptedBoss()
    {
        var room=new LocalDungeonRoom(0,0,100003308,[new(107002267,100,3),new(109013171,100,3)]);
        await using var f=await Seed("dungeon-chaos-throne-cinematic",room,dungeonId:100002481);
        var owner=f.Account.Selected!.Id;
        await Kill(f,402);
        Check.True(!f.Run.DungeonCleared);
        var wrong=await Combat(f,Report(402,ushort.MaxValue,7));
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)wrong.Outcome!).Result);
        var effect=await Combat(f,Report(403,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"chaos throne scripted boss rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(403,owner));
        Check.True(entered.Result==LocalDungeonSettlementStatus.Entered,entered.Reason??"settlement rejected");
    }
    // 夜之摩天楼中心(291100374) map292106200：Boss 房 [monster team]=0 0，全部生成物
    // 非阻塞；任务目标 dummy Boss 107009977 被上报后房间通关，客户端不发 C117，
    // 服务端用它自己的收据合成确认进入结算。
    private static async Task DungeonNonBlockingDummyBossSettlement()
    {
        var room=new LocalDungeonRoom(0,0,292106200,[new(107009977,94,3,false){Dummy=true},new(107009968,94,0,false)]);
        await using var f=await Seed("dungeon-nonblocking-dummy-settle",room,dungeonId:291100374);
        var owner=f.Account.Selected!.Id;
        var effect=await Combat(f,Report(402,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"nonblocking dummy cleanup rejected");
        Check.True(f.Run.DungeonCleared);
        Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 夜之魔天楼(291100373) map651004：小怪清完后剧情 NPC 嗅猎者凯(107013245) 由
    // ACT 零行 reason7 移除，房间才能开门；非 Boss 房、无依赖、零奖励。
    private static async Task DungeonSniffKStoryRemoval()
    {
        var room=new LocalDungeonRoom(3,0,651004,[new(107013245,95,0),new(107001879,95,0)]);
        await using var f=await Seed("dungeon-sniffk-story",room,dungeonId:291100373);
        f.Run=f.Run with {InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)3,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        await Kill(f,checked((ushort)(first+1)));
        var effect=await Combat(f,Report(first,ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"sniffK story removal rejected");
        Check.True(f.Run.ClearedRooms.Contains(((byte)3,(byte)0)));
        Check.True(!f.Run.DungeonCleared);
    }
    // 夜之魔天楼(291100373) map651006 房间(5,0)：剧情 NPC 62961 与 107013245 都由
    // ACT 零行 reason7 移除，房间才能开门。
    private static async Task DungeonSniffKSecondStoryRoom()
    {
        var room=new LocalDungeonRoom(5,0,651006,[new(62961,95,0),new(107013245,95,0)]);
        await using var f=await Seed("dungeon-sniffk-second",room,dungeonId:291100373);
        f.Run=f.Run with {InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)5,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        foreach(var (actor,tail) in new (ushort,byte)[]{(first,0x51),(checked((ushort)(first+1)),0x62)})
        {
            var bytes=Report(actor,ushort.MaxValue,7).CompleteBody.ToArray();
            bytes[73]=tail;
            var effect=await Combat(f,new LocalDungeonDeathCommand(actor,ushort.MaxValue,ImmutableArray.CreateRange(bytes)));
            var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"second story room removal rejected");
        }
        Check.True(f.Run.ClearedRooms.Contains(((byte)5,(byte)0)));
        Check.True(!f.Run.DungeonCleared);
    }
    // 中央竞技场(9610) Boss 房：结尾电影 dummy 63821 由 catalog 标为非阻塞；真 Boss
    // 死亡后房间即清、DungeonCleared=true（客户端随后播结尾电影并结算）。
    private static async Task DungeonArenaEndingDummyNonBlocking()
    {
        var room=new LocalDungeonRoom(0,0,655507,[
            new(109008526,95,0),new(109008525,95,3),new(63821,95,3,false){Dummy=true}]);
        await using var f=await Seed("dungeon-arena-ending-dummy",room,dungeonId:9610);
        var owner=f.Account.Selected!.Id;
        await Kill(f,402);await Kill(f,403);
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(403,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 中央竞技场 quest6305 的 [clear map] 目标是结尾电影层 655508；房间清理时
    // 同步把层地图记入清图事实，任务才能完成。
    private static Task DungeonArenaCinematicLayerAdvancesClearMap()
    {
        var quest=new LocalQuestDefinition(6305,LocalQuestKind.ClearMap,-1,[655508],new string('D',64),
            0,255,-1,-1,-1,"epic",0,[],[],[],[],[],[],[],[],null){DestinationDungeons=[9610]};
        var bases=TownRouteCatalogTests.Character(95);
        var active=new LocalActiveQuest(quest.Hash,[1],ImmutableHashSet<string>.Empty);
        var character=bases with {Gameplay=bases.Gameplay with {Quests=new LocalQuestState(
            ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(6305,active),ImmutableDictionary<ushort,byte>.Empty)}};
        var layer=new LocalDungeonRoom(1,0,655508,[]);
        var boss=new LocalDungeonRoom(1,0,655507,[]){CinematicLayer=layer};
        var definition=new LocalDungeonDefinition(9610,1,0,1,0,boss){Rooms=[boss],ResourceHash=new('B',64)};
        var run=new LocalDungeonState(Guid.Empty,1,character.Id,LocalDungeonPhase.Ready,151,[9610U],definition)
            {RunId=Guid.NewGuid(),Room=boss};
        var assets=new LocalAssetsSnapshot(Guid.Empty,1,1,0,[]);
        var next=LocalDungeonCombatRules.AdvanceRoom(character,assets,run,boss,new LocalGameplayRulesTests.QuestCatalog(quest));
        Check.Equal(0U,next.Gameplay.Quests.Active[6305].Remaining[0]);
        return Task.CompletedTask;
    }
    // 根特内部(291100420) Boss 房 map292106366：AI 角色 Boss 25007(AiScriptIndex=0)
    // 由剧情 ACT 销毁，客户端报零行 owner=FFFF、tail=0；服务端按零奖励脚本移除放行。
    private static async Task DungeonScriptedAicBoss()
    {
        var room=new LocalDungeonRoom(0,0,292106366,[new(25007,95,3){AiScriptIndex=0}]);
        await using var f=await Seed("dungeon-scripted-aic-boss",room,dungeonId:291100420);
        var owner=f.Account.Selected!.Id;
        var bytes=Report(402,ushort.MaxValue,7).CompleteBody.ToArray();bytes[68]=0;
        var effect=await Combat(f,new LocalDungeonDeathCommand(402,ushort.MaxValue,ImmutableArray.CreateRange(bytes)));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"AIC boss removal rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 被占领的皇宫(291100421) Boss 房 map292106569：剧情 Boss 109010756(Type3) 由
    // ACT 销毁，客户端报零行 owner=FFFF、tail=0；按零奖励脚本移除放行并结算。
    private static async Task DungeonScriptedPalaceBoss()
    {
        var room=new LocalDungeonRoom(0,0,292106569,[new(109010756,95,3),new(109010928,95,0)]);
        await using var f=await Seed("dungeon-scripted-palace-boss",room,dungeonId:291100421);
        var owner=f.Account.Selected!.Id;
        await Kill(f,403);
        var bytes=Report(402,ushort.MaxValue,7).CompleteBody.ToArray();bytes[68]=0;
        var effect=await Combat(f,new LocalDungeonDeathCommand(402,ushort.MaxValue,ImmutableArray.CreateRange(bytes)));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"palace story boss removal rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(402,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 天空之城下层(100000326) 普通房：跨房间移动的剧情 Boss 109011603 在小怪清完后
    // 由 ACT 脚本零行 owner=FFFF reason7 移除；接受为移除后房间才能开门。
    private static async Task DungeonSkyCastleScriptedCleanup()
    {
        var room=new LocalDungeonRoom(0,1,100001160,[new(109011598,99,0),new(109011603,99,0)]);
        await using var f=await Seed("dungeon-sky-castle-scripted-cleanup",room,dungeonId:100000326);
        f.Run=f.Run with {InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var normal=await Combat(f,Report(first,f.Account.Selected!.Id,0));
        var normalOutcome=(LocalDungeonCombatOutcome)f.Apply(normal).Outcome!;
        Check.True(normalOutcome.Result==LocalDungeonCombatStatus.Accepted,normalOutcome.Reason??"sky castle normal kill rejected");
        var cleanup=await Combat(f,Report(checked((ushort)(first+1)),ushort.MaxValue,7));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(cleanup).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"sky castle scripted cleanup rejected");
        Check.True(f.Run.ClearedRooms.Contains(((byte)0,(byte)1)));
    }
    // 复活圣殿(291100434) Boss：剧情 ACT 终结 Type3 剧情 Boss，零参与者 owner=FFFF
    // 尾部 reason0；接受为脚本死亡后房间清空并可进入结算。
    private static async Task DungeonScriptedOculusBoss()
    {
        var room=new LocalDungeonRoom(8,0,292106875,[new(109010745,99,3)]);
        await using var f=await Seed("dungeon-scripted-oculus-boss",room,dungeonId:291100434);
        f.Run=f.Run with {Definition=f.Run.Definition! with {BossX=8,BossY=0},InitializedRooms=ImmutableHashSet.Create(((byte)8,(byte)0))};
        var owner=f.Account.Selected!.Id;
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var bytes=Report(actor,ushort.MaxValue,0).CompleteBody.ToArray();bytes[68]=0;
        var effect=await Combat(f,new LocalDungeonDeathCommand(actor,ushort.MaxValue,ImmutableArray.CreateRange(bytes)));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"oculus story boss removal rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(actor,owner));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
    // 根特收复战(291100423) 非 Boss 房：剧情 ACT 一次性销毁剩余演员（零行 reason7），
    // 同伴段 actor 的移除按空操作接受；占位怪清理后房间开门。
    private static async Task DungeonStoryArcCleanupAndCompanion()
    {
        var room=new LocalDungeonRoom(1,3,292106599,[new(109010761,95,0),new(109010762,95,0)])
            {Companions=[new(11118,95,5,0),new(25556,95,5,1)]};
        await using var f=await Seed("dungeon-story-arc-cleanup",room,dungeonId:291100423);
        f.Run=f.Run with {InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)3))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        foreach(var actor in new ushort[]{first,checked((ushort)(first+1))})
        {
            var effect=await Combat(f,Report(actor,ushort.MaxValue,7));
            var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"story arc cleanup rejected");
        }
        Check.True(f.Run.ClearedRooms.Contains(((byte)1,(byte)3)));
        ushort companion=checked((ushort)(first+2));
        var removal=await Combat(f,Report(companion,ushort.MaxValue,7));
        var removalOutcome=(LocalDungeonCombatOutcome)f.Apply(removal).Outcome!;
        Check.True(removalOutcome.Result==LocalDungeonCombatStatus.Accepted,removalOutcome.Reason??"companion removal rejected");
        Check.True(!f.Run.DeadActors.Contains(companion));
    }
    // 机械王座(5114) 4862/map312205：一阶段卢克 74637 由 ACT 转阶段移除（零行
    // owner=FFFF reason5），二阶段 109009927 正常死亡，dummy 70216 由结尾电影销毁。
    // 74637 必须先记为已移除，dummy 的 cleanup 依赖「每个 Boss 都有更早死亡」才成立。
    private static async Task DungeonTransformedBossRemoval()
    {
        var room=new LocalDungeonRoom(0,0,312205,[
            new(74637,90,3),new(109009927,90,3),new(70216,90,3){Dummy=true}]);
        await using var f=await Seed("dungeon-transformed-boss",room,dungeonId:5114);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run with {Room=room});
        var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report(first,ushort.MaxValue,5))).Outcome!;
        Check.True(removed.Result==LocalDungeonCombatStatus.Accepted,removed.Reason??"transformed boss removal rejected");
        await Kill(f,checked((ushort)(first+1)));
        var cleanup=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report(checked((ushort)(first+2)),ushort.MaxValue,7))).Outcome!;
        Check.True(cleanup.Result==LocalDungeonCombatStatus.Accepted,cleanup.Reason??"dummy cleanup rejected");
        Check.True(f.Run.DungeonCleared);
        var entered=await Execute(f,Confirmation(first,f.Account.Selected!.Id));
        Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
    }
}

using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 第一次觉醒剧情副本(7123) 的绝大多数迷宫没有 ScriptTransfer：房间(3,0) 带剧情层
    // 53663，ACT 播完后客户端发普通 MOVE_MAP 到(3,1)/53545。必须允许离开过场层，
    // 否则角色卡在剧情层，Boss 房与任务结算都到不了（I-0183）。
    private static async Task AwakeningNonTransferLayerExit()
    {
        var layer=new LocalDungeonRoom(3,0,53663,[],0);
        var source=new LocalDungeonRoom(3,0,76437,[],8){CinematicLayer=layer};
        var transit=new LocalDungeonRoom(3,1,53545,[],2|4);
        var boss=new LocalDungeonRoom(2,1,53546,[new(2005,50,3)],1);
        var definition=new LocalDungeonDefinition(7123,50,0,0,0,source)
        {
            Rooms=[source,transit,boss],ResourceHash=new('D',64),
            QuestConnections=ImmutableHashSet.Create((ushort)3390),
            DisableExperience=true,DisableDrops=true,UsesOrdinaryRewards=false
        };
        await using var f=await Seed("awakening-nontransfer",source);
        f.Run=f.Run with {Definition=definition,Room=source,Gate=7,RewardLevel=50,
            InitializedRooms=ImmutableHashSet.Create(((byte)3,(byte)0))};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        var layerMove=await Navigate(new LocalDungeonMoveCommand(3,0){Layer=true,Sequence=100});
        Check.True(layerMove.Result==LocalDungeonStatus.RoomStarted,layerMove.Reason??layerMove.Status);
        Check.True(f.Run.InCinematicLayer);
        var loaded=await Navigate(new LocalDungeonLoadedCommand());
        Check.True(loaded.Result is LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay,loaded.Reason??loaded.Status);
        var exit=await Navigate(new LocalDungeonMoveCommand(3,1){Sequence=101});
        Check.True(exit.Result==LocalDungeonStatus.RoomStarted,exit.Reason??exit.Status);
        Check.True(!f.Run.InCinematicLayer);Check.Equal(53545U,f.Run.Room!.MapId);
        var loadedTransit=await Navigate(new LocalDungeonLoadedCommand());
        Check.True(loadedTransit.Result is LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay,loadedTransit.Reason??loadedTransit.Status);
        var bossMove=await Navigate(new LocalDungeonMoveCommand(2,1){Sequence=102});
        Check.True(bossMove.Result==LocalDungeonStatus.RoomStarted,bossMove.Reason??bossMove.Status);
        Check.Equal(53546U,f.Run.Room!.MapId);
    }
}

using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class KunlunTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>30;
    }

    internal static async Task KunlunTransactions(LocalDungeonDefinition definition,ILocalDungeonCatalog catalog)
    {
        await using var f=await Seed("kunlun-"+definition.Id,dungeonId:definition.Id);
        // Modify only this disposable test character, before the real admission.
        var character=f.Account.Selected!;
        character=character with {Level=84,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
            {Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((byte)84,f.Account.Selected!.Level);
        f.Run=LocalDungeonState.Empty;
        LocalDungeonExecutor Navigation(ILocalAssetsStore assets)=>new(f.Store,new KunlunTowns(),catalog,
            new FoundationExecutor(),assets,f.Quests,true);
        var navigation=Navigation(f.Store);
        async Task<LocalDungeonOutcome> Move(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        var selector=await Move(new LocalDungeonSelectCommand(definition.Id));
        Check.True(selector.Result==LocalDungeonStatus.SelectorOpened,$"Kunlun{definition.Id} selector: {selector.Result}: {selector.Reason}; phase {f.Account.Phase}; level {f.Account.Selected!.Level}");
        var entry=new LocalDungeonEnterCommand(definition.Id,true,0);
        var rejected=(LocalDungeonOutcome)f.Apply(await Navigation(new RollbackStore(f.Store)).ExecuteAsync(entry,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonStatus.Rejected,rejected.Result);Check.Equal((ushort)20,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Move(entry)).Result);
        Check.Equal((ushort)12,f.Account.Selected!.Gameplay.Progression.Fatigue);
        var runId=f.Run.RunId;Check.Equal(LocalDungeonStatus.EntryReplay,(await Move(entry)).Result);
        Check.Equal(runId,f.Run.RunId);Check.Equal((ushort)12,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonStatus.Loaded,(await Move(new LocalDungeonLoadedCommand())).Result);

        // Discover a connected path using the same prepared door graph, then
        // walk it through the formal owner. No room is marked dead by the test.
        var paths=new Queue<ImmutableArray<LocalDungeonRoom>>();paths.Enqueue([definition.Start]);
        var seen=new HashSet<(byte,byte)>{(definition.Start.X,definition.Start.Y)};
        ImmutableArray<LocalDungeonRoom> route=[];
        while(paths.TryDequeue(out var candidate))
        {
            var current=candidate[^1];
            if(current.X==definition.BossX&&current.Y==definition.BossY){route=candidate;break;}
            var probe=f.Run with {Room=current,ClearedRooms=definition.Rooms.Select(r=>(r.X,r.Y)).ToImmutableHashSet()};
            foreach(var next in definition.Rooms)
            {
                if(seen.Contains((next.X,next.Y)))continue;
                try{_=LocalDungeonNavigation.Destination(probe,next.X,next.Y);}
                catch(InvalidDataException){continue;}
                seen.Add((next.X,next.Y));paths.Enqueue(candidate.Add(next));
            }
        }
        Check.True(route.Length>=3,"Kunlun start must reach its actual terminal through the declared doors");
        ushort boss=0;LocalDungeonDeathCommand? lastDeath=null;
        for(int at=0;at<route.Length;at++)
        {
            var room=route[at];Check.Equal(room.MapId,f.Run.Room!.MapId);
            if(at+1<route.Length)
                Check.Equal(LocalDungeonStatus.Rejected,(await Move(new LocalDungeonMoveCommand(route[at+1].X,route[at+1].Y))).Result);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int index=0;index<room.Monsters.Length;index++)
            {
                if(!room.Monsters[index].BlocksRoom)continue;
                ushort actor=checked((ushort)(first+index));
                if(at==route.Length-1&&room.Monsters[index].Type==3)boss=actor;
                lastDeath=Death(actor,f.Account.Selected!.Id);await Kill(f,actor);
            }
            Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
            if(at+1<route.Length)
            {
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Move(new LocalDungeonMoveCommand(route[at+1].X,route[at+1].Y))).Result);
                Check.Equal(LocalDungeonStatus.Loaded,(await Move(new LocalDungeonLoadedCommand())).Result);
                Check.Equal((ushort)12,f.Account.Selected!.Gameplay.Progression.Fatigue);
            }
        }
        Check.True(f.Run.DungeonCleared&&boss!=0);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,lastDeath!)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        var confirmation=Confirmation(boss,f.Account.Selected!.Id);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,confirmation)).Result);
        var rewards=new CardRewards();Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:rewards)).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play(),rewards:rewards)).Result);Check.Equal(1,rewards.Calls.Count);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free())).Result);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.True(cold.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
        Check.True(cold.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Recovery!.Current(f.Account));
    }
}

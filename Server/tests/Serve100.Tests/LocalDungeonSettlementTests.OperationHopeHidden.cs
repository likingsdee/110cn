using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task OperationHopeHiddenForestExit()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var rewards=new LocalOperationHopeRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        rewards.Prepare();
        var definition=catalog.PreparedDefinitions().First(d=>d.Id==8523&&d.MazeIndex!=0&&d.Rooms.Any(r=>r.MapId==550070));
        var room=definition.Rooms.Single(r=>r.MapId==550070);
        var exit=definition.Rooms.Single(r=>r.X==6&&r.Y==2);
        Check.True(definition.Warps.Any(w=>w.SourceX==room.X&&w.SourceY==room.Y&&w.DestinationX==exit.X&&w.DestinationY==exit.Y));
        Check.Equal(109006521U,room.Monsters[19].Code);
        Check.Equal(107001276U,room.Monsters[20].Code);
        Check.Equal(107002931U,room.Monsters[21].Code);
        await using var f=await Seed("operation-hope-hidden-forest");
        f.Run=f.Run with {Definition=definition,Room=room,Gate=77,Permissions=[8523],RewardLevel=95,
            Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
        var entry=new LocalDungeonExecutor(f.Store,new LocalTownRoutes(resources),catalog,new FoundationExecutor(),f.Store,quests,true);
        var battle=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),entry,true,operationHopeRewards:rewards);
        ushort start=LocalDungeonNavigation.ActorBase(f.Run);
        ushort Actor(int index)=>checked((ushort)(start+index));
        async Task<LocalDungeonCombatOutcome> Report(LocalDungeonDeathCommand report)=>
            (LocalDungeonCombatOutcome)f.Apply(await battle.ExecuteAsync(report,f.Context,default)).Outcome!;
        async Task<LocalDungeonOutcome> Move()=>
            (LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(new LocalDungeonMoveCommand(6,2),f.Context,default)).Outcome!;
        var raw=Death(Actor(21),ushort.MaxValue);
        var checker=raw with {CompleteBody=raw.CompleteBody.SetItem(68,7)};
        long before=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(checker)).Result);
        Check.Equal(before,f.Assets.Revision);
        Check.True(!f.Run.DeadActors.Contains(Actor(21)));
        var hidden=await Report(Death(Actor(20),f.Account.Selected!.Id));
        Check.True(hidden.Result==LocalDungeonCombatStatus.Accepted,hidden.Reason??"Hidden monster kill failed");
        Check.Equal(2,hidden.Drops.Length);
        long afterBoss=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(raw)).Result);
        Check.Equal(afterBoss,f.Assets.Revision);
        var cleanup=await Report(checker);
        Check.True(cleanup.Result==LocalDungeonCombatStatus.Accepted,cleanup.Reason??"550070 checker exit failed");
        Check.True(cleanup.ExperienceAward==0&&cleanup.Drops.IsEmpty);
        Check.True(!f.Run.DeadActors.Contains(Actor(19))&&!f.Run.ClearedRooms.Contains((room.X,room.Y)));
        var cold=await f.ColdStoreAsync();
        var restored=await cold.ReadAssetsAsync(f.Account,default);
        var proof=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,restored,f.Run,room,Actor(21));
        Check.True(proof.UnattributedDeath&&proof.ExperienceAward==0&&proof.Drops.IsEmpty&&!proof.RoomCleared);
        string bossKey=LocalDungeonCombatRules.DeathKey(f.Run,room,Actor(20));
        Check.True(restored.Receipts.ContainsKey(bossKey));
        var missingBoss=restored with {Receipts=restored.Receipts.Remove(bossKey)};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,missingBoss,f.Run,room,Actor(21)));
        long checkpoint=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,(await Report(checker)).Result);
        Check.Equal(checkpoint,f.Assets.Revision);
        Check.Equal(LocalDungeonStatus.Rejected,(await Move()).Result);
        var remaining=room.Monsters.Select((monster,index)=>(monster,index))
            .Where(p=>p.monster.BlocksRoom&&!f.Run.DeadActors.Contains(Actor(p.index))).ToArray();
        Check.True(remaining.Length>1&&remaining.All(p=>p.index<19));
        foreach(var (_,index) in remaining)
        {
            var death=await Report(Death(Actor(index),f.Account.Selected!.Id));
            Check.True(death.Result==LocalDungeonCombatStatus.Accepted,death.Reason??"Ordinary monster kill failed");
            Check.Equal(index==remaining[^1].index,death.Run.ClearedRooms.Contains((room.X,room.Y)));
        }
        Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y))&&!f.Run.DungeonCleared);
        var moved=await Move();
        Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??"Death Forest exit failed");
        Check.Equal(exit.MapId,moved.Run.Room!.MapId);
    }
}

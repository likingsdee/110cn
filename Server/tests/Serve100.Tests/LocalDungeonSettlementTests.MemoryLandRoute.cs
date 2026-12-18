using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonDefinition MemoryLandRouteDefinition()
    {
        uint[] named=[107002218,107002220,107002222];
        var rooms=named.Select((code,index)=>new LocalDungeonRoom((byte)index,0,100000200U+(uint)index,
            [new(100,1,0),new(code,1,2)])).ToImmutableArray();
        var boss=new LocalDungeonRoom(3,0,100000203,[new(107002219,1,3),new(107002221,1,3),new(107002223,1,3)]);
        return new(100000177,1,0,3,0,rooms[0])
            {Rooms=rooms.Add(boss),ResourceHash=new('A',64),DisableDrops=true};
    }

    private static Task MemoryLandRouteRules()
    {
        var definition=MemoryLandRouteDefinition();var bossRoom=definition.Rooms[3];
        var initial=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,185,[definition.Id],definition)
            {ActorFirst=402,Room=definition.Start};
        ushort NamedActor(LocalDungeonState run,int index)=>checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=definition.Rooms[index]})+1));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.PrepareMemoryLandBossRoom(initial,bossRoom));
        for(int first=0;first<3;first++)
        for(int second=0;second<3;second++)
        {
            if(first==second)continue;
            var one=initial with {DeadActors=[NamedActor(initial,first)]};
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.PrepareMemoryLandBossRoom(one,bossRoom));
            int remaining=3-first-second;
            var two=one with {DeadActors=one.DeadActors.Add(NamedActor(one,second))};
            var source=definition.Rooms[remaining];
            var projected=LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,source);
            Check.Equal(source.Monsters.Length,projected.Monsters.Length);
            Check.Equal(source.Monsters[0],projected.Monsters[0]);
            Check.True(projected.Monsters[1] is {Code:0,Dummy:true,BlocksRoom:false},"The remaining named must leave its original room after two named kills");
            Check.True(source.Monsters[1].Code!=0,"Projection must preserve the frozen dungeon definition");
            Check.Equal(LocalDungeonNavigation.ActorBase(two with {Room=source}),LocalDungeonNavigation.ActorBase(two with {Room=projected}));
            Check.True(projected.Monsters.SequenceEqual(LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,projected).Monsters));
            var final=LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,bossRoom);
            Check.Equal(3,final.Monsters.Length);
            for(int slot=0;slot<3;slot++)
                if(slot==remaining)Check.Equal(bossRoom.Monsters[slot],final.Monsters[slot]);
                else Check.True(final.Monsters[slot] is {Code:0,Dummy:true,BlocksRoom:false});
            Check.Equal(LocalDungeonNavigation.ActorBase(two with {Room=bossRoom}),LocalDungeonNavigation.ActorBase(two with {Room=final}));
            Check.True(final.Monsters.SequenceEqual(LocalDungeonNavigation.PrepareMemoryLandBossRoom(two,bossRoom).Monsters));
            var unrelated=two with {Definition=definition with {Id=100000178}};
            Check.Equal(source,LocalDungeonNavigation.PrepareMemoryLandBossRoom(unrelated,source));
        }
        return Task.CompletedTask;
    }
    private static async Task MemoryLandRouteTransactions()
    {
        var definition=MemoryLandRouteDefinition();
        await using var f=await Seed("memory-land-named-route",definition.Start,dungeonId:definition.Id);
        f.Run=f.Run with {Definition=definition,Room=definition.Start,Gate=185,Visited=[(0,0)],InitializedRooms=[(0,0)]};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        for(byte x=0;x<2;x++)
        {
            if(x!=0)
            {
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(x,0))).Result);
                Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            }
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            await Kill(f,first);await Kill(f,checked((ushort)(first+1)));
        }
        ushort thirdFirst=LocalDungeonNavigation.ActorBase(f.Run with {Room=definition.Rooms[2]});
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(thirdFirst,LocalDungeonNavigation.ActorBase(f.Run));
        Check.Equal(definition.Rooms[2].Monsters[0],f.Run.Room!.Monsters[0]);
        Check.True(f.Run.Room.Monsters[1] is {Code:0,Dummy:true,BlocksRoom:false});
        ushort hidden=checked((ushort)(thirdFirst+1));
        long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        CombatRejected(await Combat(f,Death(hidden,f.Account.Selected.Id)),"The named reserved for the final room cannot be killed in its former room");
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(!f.Run.DeadActors.Contains(hidden));
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,definition.Rooms[2],hidden)));
        await Kill(f,thirdFirst);
        Check.True(f.Run.ClearedRooms.Contains((2,0)));
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,0))).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.True(f.Run.Room!.Monsters[1] is {Code:0,Dummy:true,BlocksRoom:false});
        Check.Equal(thirdFirst,LocalDungeonNavigation.ActorBase(f.Run));
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(3,0))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(f.Run.Room!.Monsters.Take(2).All(monster=>monster is {Code:0,Dummy:true,BlocksRoom:false}));
        Check.Equal(107002223U,f.Run.Room.Monsters[2].Code);
        ushort boss=checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+2));
        await Kill(f,boss);Check.True(f.Run.DungeonCleared);
        revision=f.Assets.Revision;experience=f.Account.Selected!.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(boss,f.Account.Selected.Id))).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        for(int index=0;index<2;index++)
        {
            var namedRoom=definition.Rooms[index];
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run with {Room=namedRoom})+1));
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,namedRoom,actor).ExperienceAward>0);
        }
        Check.Equal(11U,LocalDungeonSettlementRules.RewardWeight(f.Account,cold,f.Run));
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(260UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
        Check.Equal(260UL,f.Account.Selected!.Gameplay.Progression.Experience);
    }

}

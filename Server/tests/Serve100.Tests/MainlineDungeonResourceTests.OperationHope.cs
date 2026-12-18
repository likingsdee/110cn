using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task OperationHopeRoutes()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var towns=new LocalTownRoutes(resources);
        Check.Equal(77,towns.DungeonGate(54,4)!.Value);
        var character=TownRouteCatalogTests.Character(95,6170);
        character=character with {Gameplay=character.Gameplay with {Initialized=true}};
        Check.True(catalog.AvailableForCharacter(77,character).Contains(8523U));
        Check.True(!catalog.AvailableForCharacter(77,character with {Level=94}).Contains(8523U));
        Check.True(!catalog.AvailableForCharacter(77,character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}).Contains(8523U));
        Check.True(catalog.GetForCharacter(77,8523,character,0,[],1,0) is null);
        var definitions=catalog.PreparedDefinitions().Where(row=>row.Id==8523).OrderBy(row=>row.MazeIndex).ToArray();
        Check.Equal(5,definitions.Length);
        foreach(var maze in definitions)
        {
            Check.Equal((ushort)4,maze.EntryFatigueCost);
            Check.Equal((byte)4,maze.MaximumPartyMembers);
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,77,[8523],maze){Room=maze.Start};
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(run,0,0));
            LocalDungeonState Move(LocalDungeonState state,byte x,byte y)
            {
                var current=state.Room!;
                state=state with {ClearedRooms=state.ClearedRooms.Add((current.X,current.Y))};
                var destination=LocalDungeonNavigation.Destination(state,x,y);
                return state with {Room=destination,Definition=LocalOperationHopeLayout.EnterRoom(state.Definition!,destination)};
            }
            var north=Move(run,0,0);
            Check.Throws<InvalidDataException>(()=>Move(north,2,1));
            var cliff=Move(north,1,1);
            var desert=Move(Move(cliff,1,0),3,1);
            var junkyard=Move(desert,3,0);
            var one=Move(Move(junkyard,6,0),7,0);
            var two=Move(Move(junkyard,6,1),7,1);
            var slum=Move(Move(run,0,2),2,1);
            var tunnel=Move(Move(slum,2,0),5,1);
            var three=Move(Move(Move(tunnel,5,2),6,2),7,2);
            Check.Equal(550059U,one.Room!.MapId);
            Check.Equal(maze.MazeIndex==4?550023U:550061U,two.Room!.MapId);
            Check.Equal(maze.MazeIndex==4?550024U:550063U,three.Room!.MapId);
            Check.Throws<InvalidDataException>(()=>Move(two,8,1));
            foreach(var end in new[]{one,two,three})
            {
                var room=end.Room!;
                Check.Equal((room.X,room.Y),(end.Definition!.BossX,end.Definition.BossY));
                Check.True(maze.MatchesPreparedVariant(end.Definition));
                Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(end,room,false));
                int first=LocalDungeonNavigation.ActorBase(end);
                int boss=room.Monsters.Select((monster,i)=>(monster,i)).Single(row=>row.monster is {Type:3,BlocksRoom:true}).i;
                var defeated=end with {DeadActors=end.DeadActors.Add(checked((ushort)(first+boss)))};
                Check.True(LocalDungeonCombatRules.DungeonClearEvidence(defeated,room,false));
            }
        }
        return Task.CompletedTask;
    }
}

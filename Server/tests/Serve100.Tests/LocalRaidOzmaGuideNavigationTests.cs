using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static class LocalRaidOzmaGuideNavigationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ozma Guide only the actual 553 positive source navigation flag is prepared",()=>
        {
            const string source="[move map even enemy]\n1\n";
            Check.True(LocalRaidOzmaGuideNavigation.ReadSourceFlag(7,LocalRaidMode.Guide,400001553,source));
            Check.True(!LocalRaidOzmaGuideNavigation.ReadSourceFlag(7,LocalRaidMode.Normal,400001553,source));
            Check.True(!LocalRaidOzmaGuideNavigation.ReadSourceFlag(7,LocalRaidMode.Guide,400001555,source));
            foreach(string bad in new[]{"",source+source,"[move map even enemy]\n0\n","[move map even enemy]\n1 2\n"})
                Check.Throws<InvalidDataException>(()=>LocalRaidOzmaGuideNavigation.ReadSourceFlag(7,LocalRaidMode.Guide,400001553,bad));
            return Task.CompletedTask;
        });
        yield return("Ozma Guide occupied navigation requires its source-bound living Ready solo owner without granting any death or clear",()=>
        {
            var p=LocalRaidSharedPartyTests.OzmaGuideProgram();p=p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Dungeons=[p.Stages[0].Dungeons[0] with {Id=new(400001553)}]})};
            var room=new LocalDungeonRoom(2,0,400004360,[new(109012560,135,3){Dummy=true}]);
            var layout=new LocalDungeonDefinition(400001553,100,0,5,0,room){Rooms=[room],ResourceHash=new('8',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            var prepared=new LocalRaidDungeonDefinition(7,0,400001553,new('9',64),layout,LocalRaidOzmaGuideMapSelection.Policy){Mode=LocalRaidMode.Guide,MoveMapEvenEnemy=true};
            var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),prepared,1,402,410,LocalDungeonPhase.Ready,room,1,true,false,[new(null!,0,LocalRaidSharedMemberLife.Ready)],[],[]);
            Check.True(LocalRaidOzmaModeRules.AllowsOccupiedRoomNavigation(p,run));Check.True(run.DeadActors.IsEmpty);Check.True(!run.Cleared);
            foreach(var bad in new[]{run with {Prepared=prepared with {MoveMapEvenEnemy=false}},run with {Prepared=prepared with {Mode=LocalRaidMode.Normal}},run with {Prepared=prepared with {Dungeon=400001555}},
                run with {Phase=LocalDungeonPhase.Loading},run with {Room=room with {MapId=400004357}},run with {GroupNumber=2},run with {Members=[run.Members[0] with {Life=LocalRaidSharedMemberLife.Dead}]},
                run with {Prepared=prepared with {SourceHash=""}},run with {Prepared=prepared with {LocalPlacementPolicy=null}}})
                Check.True(!LocalRaidOzmaModeRules.AllowsOccupiedRoomNavigation(p,bad));
            Check.True(!LocalRaidOzmaModeRules.AllowsOccupiedRoomNavigation(p with {Mode=LocalRaidMode.Normal},run));
            return Task.CompletedTask;
        });
    }
}

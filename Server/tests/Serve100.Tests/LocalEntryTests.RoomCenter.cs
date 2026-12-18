using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task RoomCenterSelection()
    {
        var routes=TownRouteCatalogTests.LoginRegionRoutes();
        var home=new LocalTownPoint(38,1,450,234,5);
        var exit=new LocalTownPoint(11,0,433,311,5);
        var character=TownRouteCatalogTests.Character(100) with
        {
            Town=38,Area=1,X=873,Y=253,Direction=6,State=0,Revision=7,RoomReturnPoint=exit,
            Gameplay=LocalGameplayProfile.Empty with {Tutorial=new(777,new('A',64),home,true)}
        };
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,7,LocalEntryPhase.CharacterList,[character],null);
        var selected=await Execute(account,new LocalSelectCommand(0));
        Check.Equal(home,LocalTownRules.Point(selected.State.Selected!));
        Check.Equal(exit,selected.State.Selected!.RoomReturnPoint);
        Check.Equal(8L,selected.State.Selected.Revision);
        Check.Equal(selected.State.Selected,selected.State.Characters[0]);

        var ready=await Execute(selected.State,new LocalTownSyncCommand());
        Check.Equal(LocalEntryStatus.TownEntered,ready.Status);
        var moved=await Execute(ready.State,new LocalPositionCommand(470,244,6,104));
        Check.Equal(LocalEntryStatus.PositionSaved,moved.Status);
        Check.Equal(new LocalTownPoint(38,1,470,244,5),LocalTownRules.Point(moved.State.Selected!));
        var repeatedSync=await Execute(moved.State,new LocalTownSyncCommand());
        Check.Equal(LocalEntryStatus.AlreadyTownReady,repeatedSync.Status);
        Check.Equal(LocalTownRules.Point(moved.State.Selected!),LocalTownRules.Point(repeatedSync.State.Selected!));

        // Returning to the roster and selecting again uses the same reset as a
        // new connection on another ordinary channel, whose owner/epoch differ.
        var returned=await Execute(moved.State,new LocalReturnCommand());
        var switched=await Execute(returned.State,new LocalSelectCommand(0));
        Check.Equal(home,LocalTownRules.Point(switched.State.Selected!));
        Check.Equal(exit,switched.State.Selected!.RoomReturnPoint);
        var reconnected=returned.State with {OwnerGuid=Guid.NewGuid(),Epoch=8};
        var changedChannel=await Execute(reconnected,new LocalSelectCommand(0));
        Check.Equal(home,LocalTownRules.Point(changedChannel.State.Selected!));
        Check.Equal(exit,changedChannel.State.Selected!.RoomReturnPoint);

        // Selecting an already centered room does not churn character revision.
        var centered=switched.State with {Phase=LocalEntryPhase.CharacterList,Selected=null};
        var unchanged=await Execute(centered,new LocalSelectCommand(0));
        Check.Equal(switched.State.Selected.Revision,unchanged.State.Selected!.Revision);

        async Task<LocalEntryOutcome> Execute(LocalAccountSnapshot state,SessionCommand command)
        {
            var effect=await new LocalEntryExecutor(new PositionStore(state),new NoTemplates(),routes)
                .ExecuteAsync(command,Context(state.OwnerGuid,state),default);
            if(effect.Prepared is not {} prepared)return (LocalEntryOutcome)effect.Outcome!;
            using(prepared)
            {
                Check.True(prepared.Commit() is null);
                return (LocalEntryOutcome)prepared.Success.Outcome!;
            }
        }
    }
}

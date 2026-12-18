using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class RaidPreyReturnHostTests
{
    private static async Task StartLuck(RaidPreyReturnOwnerFixture fixture)
    {
        var result=await fixture.Session.SubmitAsync(new LocalDungeonLuckTickCommand(23,0));
        Check.True(result.Outcome is LocalDungeonLuckTickOutcome {Status:"Started"});
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("return recovery holds current outcome while real minute Luck waits on the same projection gate",async()=>
        {
            await using var f=await RaidPreyReturnOwnerFixture.Ready(LocalDungeonPhase.Ready);await StartLuck(f);
            Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
            using var gate=new SemaphoreSlim(1,1);await gate.WaitAsync();
            var pending=LocalDeathLifecycle.AdvanceLuckAsync(f.Session,f.Time,gate).AsTask();
            LocalTownRecoveryOutcome restored;
            try
            {
                Check.True(!pending.IsCompleted);int writes=f.Store.Prepares;f.Time.Tick+=60;
                var moved=await f.Session.SubmitAsync(new LocalPositionCommand(955,292,5,100));
                Check.True(moved.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.RaidMovementObserved});
                restored=(LocalTownRecoveryOutcome)(await f.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome!;
                Check.True(restored.Restored);Check.Equal(writes,f.Store.Prepares);
                Check.True(LocalRaidPreyReturnRecovery.TryRestoredPoint(f.Session.Id,f.Session.Snapshot,restored,out var point));
                Check.Equal((ushort)59,point.Town);Check.True(!pending.IsCompleted);
            }
            finally{gate.Release();}
            Check.True(await pending is {Status:"Accrued"});Check.Equal(1,gate.CurrentCount);
            Check.True(!LocalRaidPreyReturnRecovery.TryRestoredPoint(f.Session.Id,f.Session.Snapshot,restored,out _));
        });
        yield return("cancelled Luck gate acquisition cannot release another owner's projection or issue a write",async()=>
        {
            await using var f=await RaidPreyReturnOwnerFixture.Ready(LocalDungeonPhase.Ready);await StartLuck(f);f.Time.Tick+=60;
            using var gate=new SemaphoreSlim(1,1);await gate.WaitAsync();using var stop=new CancellationTokenSource();
            int writes=f.Store.Prepares;var old=f.Session.Snapshot.Get<LocalDungeonLuckClock>();
            var pending=LocalDeathLifecycle.AdvanceLuckAsync(f.Session,f.Time,gate,stop.Token).AsTask();stop.Cancel();
            try{await Check.ThrowsAsync<OperationCanceledException>(async()=>await pending);Check.Equal(0,gate.CurrentCount);Check.Equal(writes,f.Store.Prepares);Check.True(ReferenceEquals(old,f.Session.Snapshot.Get<LocalDungeonLuckClock>()));}
            finally{gate.Release();}
        });
        yield return("Luck unknown COMMIT keeps the original retirement exception and releases the shared projection gate",async()=>
        {
            await using var f=await RaidPreyReturnOwnerFixture.Ready(LocalDungeonPhase.Ready);await StartLuck(f);f.Time.Tick+=60;
            using var gate=new SemaphoreSlim(1,1);var old=f.Session.Snapshot;f.Store.CommitFailure="unknown";
            IOException? cause=null;
            try{await LocalDeathLifecycle.AdvanceLuckAsync(f.Session,f.Time,gate);}
            catch(IOException error){cause=error;}
            Check.True(cause is not null&&ReferenceEquals(cause,f.Session.UncertainCommit?.Cause));Check.Equal(1,gate.CurrentCount);
            Check.True(!f.Session.Snapshot.Active);Check.True(ReferenceEquals(old.Get<LocalAccountSnapshot>(),f.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(old.Get<LocalAssetsSnapshot>(),f.Session.Snapshot.Get<LocalAssetsSnapshot>()));
        });
    }
}

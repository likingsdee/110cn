using Serve100.Game;
namespace Serve100.Tests;
internal static partial class RaidSirocoOccupancyTests
{
    private static IEnumerable<(string,Func<Task>)> CallerBoundaryCases()
    {
        yield return("real return pending C35 and confirmed idle private proof permit zero and actual clock",async()=>
        {
            foreach(bool cleared in new[]{false,true})
            {
                await using var f=await At(LocalDungeonPhase.Ready);
                if(cleared)Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {DungeonClearCommitted:true});
                Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
                for(int window=0;window<3;window++)
                {
                    await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Inspect(c=>{var e=c.Snapshot.Get<LocalRaidExecutionState>()!;Check.True(ReferenceEquals(c.Snapshot.Get<LocalDungeonState>(),LocalDungeonState.Empty));Check.True(c.Snapshot.Get<LocalRaidPreyReturnRecovery>() is not null);var cap=LocalRaidSirocoOccupancy.CaptureCurrent(c,f.Catalog.Program,f.Catalog.Prepared);Check.Equal(0,Query(Planner(f.Catalog.Program,e.Stage,e.Mechanics,cap),e.Stage));}));
                    if(window==0)
                    {
                        f.Time.Tick=1099;var command=LocalRaidClockRules.Due(f.Session.Snapshot,f.Time);Check.True(command is not null);
                        var ticked=await f.Session.SubmitAsync(command!);Check.True(ticked.Outcome is LocalRaidClockOutcome {Result:LocalRaidClockStatus.Advanced},(ticked.Outcome as LocalRaidClockOutcome)?.Reason??"Returned actual clock refused");
                        Check.True((await f.Session.SubmitAsync(new LocalPositionCommand(901,261,1))).Outcome is LocalEntryOutcome {Status:LocalEntryStatus.RaidMovementObserved});
                    }
                    else if(window==1)Check.True((await f.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome is LocalTownRecoveryOutcome {Restored:true});
                }
            }
        });
        yield return("returned older-version binding replacement cannot reuse real private recovery proof",async()=>
        {
            await using var f=await At(LocalDungeonPhase.Ready);Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
            await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Edit(s=>[s.Get<LocalRaidDungeonState>()! with {StageVersion=s.Get<LocalRaidDungeonState>()!.StageVersion-1}]));
            await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Inspect(c=>Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancy.CaptureCurrent(c,f.Catalog.Program,f.Catalog.Prepared))));
        });
        yield return("actual clock may close real Selecting while occupancy stays zero and C16 stays closed",async()=>
        {
            await using var f=await At(LocalDungeonPhase.Selecting,true);
            f.Time.Tick=1001;var first=LocalRaidClockRules.Due(f.Session.Snapshot,f.Time);Check.True(first is not null);Check.True((await f.Session.SubmitAsync(first!)).Outcome is LocalRaidClockOutcome {Result:LocalRaidClockStatus.Advanced});
            Check.Equal(StageDungeonState.Closed,f.Session.Snapshot.Get<LocalRaidExecutionState>()!.Stage.Dungeons[new(100000231)]);
            await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Inspect(c=>{var e=c.Snapshot.Get<LocalRaidExecutionState>()!;var cap=LocalRaidSirocoOccupancy.CaptureCurrent(c,f.Catalog.Program,f.Catalog.Prepared);Check.Equal(0,Query(Planner(f.Catalog.Program,e.Stage,e.Mechanics,cap),e.Stage));Check.Throws<InvalidDataException>(()=>LocalRaidOwnerWitness.Capture(c,f.Catalog.Program).CaptureRun(c,f.Catalog.Prepared,LocalDungeonPhase.Selecting));}));
            f.Time.Tick=1002;var second=LocalRaidClockRules.Due(f.Session.Snapshot,f.Time);Check.True(second is not null);Check.True((await f.Session.SubmitAsync(second!)).Outcome is LocalRaidClockOutcome {Result:LocalRaidClockStatus.Advanced});
            Check.True((await f.Session.SubmitAsync(new LocalDungeonEnterCommand(f.Catalog.Dungeon,true,0))).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
        });
    }
}

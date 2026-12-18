using System.Collections.Immutable;
using System.Text;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidSirocoOccupancyActivationTests
{
    private static LocalRaidActivationBlueprint Capture(RaidSirocoOccupancyFixture f,CommandContext context)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var raid=context.Snapshot.Get<LocalRaidState>()!;var program=f.Catalog.Program;
        var scope=new StageExecutionScope(context.SessionId,account.Epoch,raid.RaidId,6,0,1,StageRuntimeKernel.SourceIdentity(program));
        var utc=f.Time.GetUtcNow();var evidence=Guid.NewGuid();
        var init=LocalRaidInitialization.Prepare(program,scope,raid.Members,evidence,1000,utc,1,123);
        var capsule=LocalRaidSirocoOccupancy.CaptureInitial(context,program,init.Before);
        var planner=new LocalRaidMechanicsPlanner(program,init.Before,init.Mechanics,evidence,1,utc.ToUnixTimeSeconds(),null,capsule);
        var deps=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,1),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        var plan=new StageRuntimeKernel().Plan(program,init.Before,new(scope,0,1000,evidence,init.Activation(planner)),deps);
        return new(program,init.Before,plan,deps,utc);
    }
    private static void Unchanged(SessionSnapshot before,SessionSnapshot after)
    {foreach(var type in new[]{typeof(LocalAccountSnapshot),typeof(LocalAssetsSnapshot),typeof(LocalChannelState),typeof(LocalRaidState),typeof(LocalRaidSubpartyState),typeof(LocalDungeonState),typeof(LocalRaidExecutionState)})Check.True(ReferenceEquals(before.Modules?.GetValueOrDefault(type),after.Modules?.GetValueOrDefault(type)),"Partial stale activation "+type.Name);}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("old empty occupancy activation refuses actual leave rejoin and new C12 party before prepare",async()=>
        {
            await using var f=await RaidSirocoOccupancyFixture.Seeded();LocalRaidActivationBlueprint? old=null;
            await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Inspect(c=>old=Capture(f,c)));
            var party=f.Session.Snapshot.Get<LocalRaidSubpartyState>()!;
            Check.True((await f.Session.SubmitAsync(new LocalRaidManageCommand(0,23,0,true))).Outcome is LocalRaidOutcome {Result:LocalRaidStatus.GroupChanged});
            Check.True((await f.Session.SubmitAsync(new LocalRaidManageCommand(0,23,1,true))).Outcome is LocalRaidOutcome {Result:LocalRaidStatus.GroupChanged});
            var create=new LocalRaidPartyCreateCommand(0,0,Encoding.ASCII.GetBytes("Party : 1").ToImmutableArray(),4,uint.MaxValue,5,0,0,0,0,7,true);
            Check.True((await f.Session.SubmitAsync(create)).Outcome is LocalRaidOutcome {Result:LocalRaidStatus.PartyCreated});
            var current=f.Session.Snapshot.Get<LocalRaidSubpartyState>()!;Check.True(current.PartyId!=party.PartyId&&current.Index>party.Index);
            var before=f.Session.Snapshot;int prepares=f.Store.Prepares;
            Check.True((await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.CachedActivate(old!))).Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Rejected});
            Check.Equal(prepares,f.Store.Prepares);Unchanged(before,f.Session.Snapshot);
        });
        yield return("initial occupancy cannot leave its original command even while the same party remains",async()=>
        {
            await using var f=await RaidSirocoOccupancyFixture.Seeded();LocalRaidActivationBlueprint? old=null;
            await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Inspect(c=>old=Capture(f,c)));
            var before=f.Session.Snapshot;int prepares=f.Store.Prepares;
            Check.True((await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.CachedActivate(old!))).Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Rejected});
            Check.Equal(prepares,f.Store.Prepares);Unchanged(before,f.Session.Snapshot);
        });
        yield return("exact committed activation replays its original capsule without recreating an empty roster",async()=>
        {
            await using var f=await RaidSirocoOccupancyFixture.Seeded();
            Check.True((await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.Activate())).Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Activated});
            var before=f.Session.Snapshot;int prepares=f.Store.Prepares;
            Check.True((await f.Session.SubmitAsync(new RaidSirocoOccupancyFixture.CachedActivate(f.LastActivation!))).Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Replay});
            Check.Equal(prepares,f.Store.Prepares);Unchanged(before,f.Session.Snapshot);
        });
    }
}

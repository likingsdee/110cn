using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalRaidSharedPartyTests
{
    private static async Task RuntimeClockIsolation()
    {
        var setup=await RuntimeSetup(1);
        await using var f=setup.F;
        var source=setup.Source;
        source.DelayStart=true;
        var bad=(await RuntimeActivate(f,setup.P[0])).Runtime!;
        var second=(await Roster(f,1,2))[0];
        await Assign(f,second,second,1);
        var good=(await RuntimeActivate(f,await f.Change(second,waiting:true))).Runtime!;
        var attempts=new List<long>();
        source.BeforeClock=id=>
        {
            if(id!=bad.RaidId)return;
            attempts.Add(Environment.TickCount64);
            if(attempts.Count==1)throw new StageRuntimeException("TestDomainRejection","Rejected raid clock fact");
            if(attempts.Count==2)throw new OzmaDomainException("TestDomainFailure","Faulting raid clock plan");
        };
        var memory=new SyntheticRewardClaimStore();
        await using var admission=new LocalRaidSharedAdmissionCoordinator(f.Raids,memory,memory,new SyntheticSharedAdmissionStore(),4);
        await using var revival=new LocalRaidSharedRevivalCoordinator(f.Raids,memory,memory,4);
        await using var players=new LocalPlayerConnections(4);
        await using var delivery=new LocalRaidRecruitDelivery(players,f.Raids,new DummyLifecycle());
        var rewards=new LocalRaidSharedRewardCoordinator(f.Raids,memory,new RaidSyntheticRewardCatalog(source.GetProgram(6)));
        using var clock=new LocalRaidSharedClockService(f.Raids,delivery,admission,revival,rewards,NullLogger<LocalRaidSharedClockService>.Instance);
        source.Clock.Tick=Math.Max(good.Mechanics.SharedSource!.StartAtTick!.Value,bad.Mechanics.SharedSource!.StartAtTick!.Value);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await clock.StartAsync(deadline.Token);
        try
        {
            async Task WaitFor(Func<bool> condition)
            {
                while(!condition())
                {
                    await Task.WhenAny(clock.ExecuteTask!,Task.Delay(25,deadline.Token));
                    if(clock.ExecuteTask!.IsCompleted)await clock.ExecuteTask;
                    deadline.Token.ThrowIfCancellationRequested();
                }
            }
            bool Started(Guid id)=>f.Raids.Snapshot.Runtimes[id].Mechanics.SharedSource!.PreparationStarted;
            await WaitFor(()=>Started(good.RaidId));
            Check.True(!Started(bad.RaidId));
            await WaitFor(()=>Started(bad.RaidId));
            Check.Equal(3,attempts.Count);
            Check.True(attempts[1]-attempts[0]>=1000&&attempts[2]-attempts[1]>=1000);
        }
        finally {await clock.StopAsync(CancellationToken.None);}
    }
}

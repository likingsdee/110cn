using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalCrystalCycleTests
{
    private static async Task ProjectionGate()
    {
        var executor=new Capture();await using var owner=new GameSession(8,executor);var time=new Time();
        var context=new RouteContext(owner,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var gate=LocalSessionProjectionGate.For(owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await gate.WaitAsync(deadline.Token);
        var idle=LocalCrystalCycleModule.AdvanceAsync(context,time,deadline.Token).AsTask();
        try {Check.True(idle.IsCompleted,"An idle crystal tick waited for the foreground projection gate");}
        finally {gate.Release();await idle.WaitAsync(deadline.Token);}
        var c=new LocalCharacter(3,0,"CrystalGate",0,22,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,0,0,0,0,"")
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true){CrystalContractSelection=0}};
        var a=new LocalAccountSnapshot("local",owner.Id,1,LocalEntryPhase.TownReady,[c],c)
            {Premium=LocalAccountPremium.Empty with {CrystalExpiresAt=time.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}};
        var assets=LocalAssetsRules.PlanGrant(a,new(owner.Id,1,c.Id,c.Revision,[]){Premium=a.Premium},new LocalAssetGrant(new Items().Get(3033)!,2,new(0,0)));
        var run=Run(a);var clock=new LocalCrystalCycleClock(LocalCrystalCycleRules.Scene(a,run),time.GetTimestamp(),time.GetUtcNow());
        await owner.SubmitAsync(new Seed(a,assets,run,clock),deadline.Token);time.Advance(29999);
        await gate.WaitAsync(deadline.Token);
        var early=LocalCrystalCycleModule.AdvanceAsync(context,time,deadline.Token).AsTask();
        try {Check.True(early.IsCompleted,"An early crystal tick waited for the foreground projection gate");}
        finally {gate.Release();await early.WaitAsync(deadline.Token);}
        time.Advance(1);await gate.WaitAsync(deadline.Token);
        var due=LocalCrystalCycleModule.AdvanceAsync(context,time,deadline.Token).AsTask();
        try
        {
            Check.True(!due.IsCompleted,"A due crystal tick bypassed the foreground projection gate");
            await owner.SubmitAsync(new Seed(a,assets,LocalDungeonState.Empty),deadline.Token);
        }
        finally {gate.Release();}
        Check.True(await due.WaitAsync(deadline.Token) is null,"A stale due tick was not rechecked inside the gate");
        Check.Equal(0,executor.Ticks);
    }
}

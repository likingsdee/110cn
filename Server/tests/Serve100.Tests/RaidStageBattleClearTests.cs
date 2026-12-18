using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidStageBattleClearTests
{
    private static LocalRaidExecutionState Execution(RaidStageBattleClearFixture f)=>f.Session.Snapshot.Get<LocalRaidExecutionState>()!;
    private static readonly Type[] Modules=[typeof(LocalAccountSnapshot),typeof(LocalAssetsSnapshot),typeof(LocalDungeonState),typeof(LocalRaidExecutionState),typeof(LocalRaidDungeonState),typeof(LocalDungeonActorSpace)];
    private static void Unchanged(SessionSnapshot a,SessionSnapshot b){foreach(var t in Modules)Check.True(ReferenceEquals(a.Modules?.GetValueOrDefault(t),b.Modules?.GetValueOrDefault(t)),"Partial publication "+t.Name);}
    private static void Cleared(RaidStageBattleClearFixture f,long before)
    {
        var e=Execution(f);var run=f.Session.Snapshot.Get<LocalDungeonState>()!;var source=f.Catalog.Program.Stages[0].Dungeons.Single(d=>(uint)d.Id.Value==f.Catalog.Dungeon);
        Check.True(run.DungeonCleared);Check.Equal(f.Catalog.Program.RaidType==7?source.HpBinding!.InitialValueRaw:0,e.Stage.Symbols[source.HpBinding!.Symbol.Key]);
        Check.Equal(StageDungeonState.Closed,e.Stage.Dungeons[source.Id]);Check.True(e.Stage.Version>=before+3);
        Check.True(e.Stage.Timers.ContainsKey(new(StageTimerFamily.Ordinary,500,888)));Check.True(e.Stage.Timers.ContainsKey(new(StageTimerFamily.Ordinary,500,889)));
        var pin=f.Session.Snapshot.Get<LocalRaidDungeonState>()!.CommittedClear;
        Check.True(pin is not null,"Actual stage clear must commit and publish its exact clear receipt pin");
        Check.True(LocalItemRules.SameReceipt(f.Store.Assets.Receipts[$"raid-stage-clear:{run.RunId:N}"],pin!));
        Check.True(e.Mechanics.SirocoSharedHp is null);Check.True(!e.Stage.Cleared);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        for(int n=0;n<4;n++)foreach(bool gm in new[]{false,true})
        {
            int gate=n;bool useGm=gm;
            yield return($"Siroco source gate {gate+1} refuses ordinary {(useGm?"GM":"C39")} terminal before prepare",async()=>
            {
                await using var f=await RaidStageBattleClearFixture.Ready(6,gate:gate);
                var before=f.Session.Snapshot;var run=before.Get<LocalDungeonState>()!;int writes=f.Store.Prepares;
                Check.Equal(100000231U+(uint)gate,run.Definition!.Id);
                SessionCommand command=useGm?new LocalGmKillActorCommand(run.RunId,LocalDungeonNavigation.ActorBase(run)):f.Death();
                var result=await f.Session.SubmitAsync(command);
                Check.True(result.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected},
                    "A source gate HP-threshold/DESTROY lifecycle cannot be completed by ordinary death: "+(result.Outcome as LocalDungeonCombatOutcome)?.Result);
                Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);
                Check.True(!f.Store.Assets.Receipts.ContainsKey(LocalRaidStageBattleClear.Key(run.RunId)));
            });
        }
        for(int n=0;n<4;n++)
        {
            int gate=n;
            yield return($"Siroco source gate {gate+1} active giveup keeps original C42 return path",async()=>
            {
                await using var f=await RaidStageBattleClearFixture.Ready(6,gate:gate);
                int writes=f.Store.Prepares;var run=f.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
                Check.Equal(writes+1,f.Store.Prepares);Check.True(ReferenceEquals(LocalDungeonState.Empty,f.Session.Snapshot.Get<LocalDungeonState>()));
                Check.True(!f.Store.Assets.Receipts.ContainsKey(LocalRaidStageBattleClear.Key(run.RunId)));
            });
        }
        foreach(var control in new[]{new StageSymbol(202,"REVIVAL BOSS MONSTER"),new(203,"GATE1 KILL BOSS MONSTER"),
            new(204,"GATE2 KILL BOSS MONSTER"),new(205,"GATE3 KILL BOSS MONSTER"),new(206,"GATE4 KILL BOSS MONSTER"),new(901,"GATE1 KILL BOSS MONSTER")})
        {
            var symbol=control;
            yield return($"Siroco source gate reader refuses ordinary full pin with control {symbol.Key}",async()=>
            {
                await using var f=await RaidStageBattleClearFixture.Ready(6);
                Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
                var original=f.Catalog.Program;var withGate=original with {Symbols=original.Symbols.Add(symbol.Name,symbol)};
                // Typed declarations are independently checked; the synthetic
                // raw source identity deliberately stays equal for this vector.
                Check.Equal(StageRuntimeKernel.SourceIdentity(original),StageRuntimeKernel.SourceIdentity(withGate));
                int writes=f.Store.Prepares;var before=f.Session.Snapshot;
                await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Inspect(context=>
                {
                    Check.Equal(before.Get<LocalDungeonState>()!.RunId,LocalRaidStageBattleClear.ReadCommitted(context,original,f.Catalog.Prepared,f.Store.Assets).RunId);
                    Check.Throws<InvalidDataException>(()=>LocalRaidStageBattleClear.ReadCommitted(context,withGate,f.Catalog.Prepared,f.Store.Assets));
                }));
                Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);
            });
        }
        foreach(byte type in new byte[]{6,7})
        {
            yield return($"raid {type} actual qualified death commits HP state occurrence in original prepare",async()=>
            {await using var f=await RaidStageBattleClearFixture.Ready(type);long version=Execution(f).Stage.Version;int writes=f.Store.Prepares;var result=await f.Session.SubmitAsync(f.Death());Check.True(result.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,DungeonClearCommitted:true,RaidExecution:not null});Cleared(f,version);Check.Equal(writes+1,f.Store.Prepares);Check.Equal(f.Store.Prepares,f.Store.Commits);var before=f.Session.Snapshot;writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Replay});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
            yield return($"raid {type} original GM qualified clear retains same real owner and transaction",async()=>
            {await using var f=await RaidStageBattleClearFixture.Ready(type);long version=Execution(f).Stage.Version;var run=f.Session.Snapshot.Get<LocalDungeonState>()!;var result=await f.Session.SubmitAsync(new LocalGmKillActorCommand(run.RunId,LocalDungeonNavigation.ActorBase(run)));Check.True(result.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,RaidExecution:not null});Cleared(f,version);});
            yield return($"raid {type} clear known rollback preserves VM binding run assets and retries once",async()=>
            {await using var f=await RaidStageBattleClearFixture.Ready(type);var before=f.Session.Snapshot;long version=Execution(f).Stage.Version;f.Store.CommitFailure="known";Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});Unchanged(before,f.Session.Snapshot);f.Store.CommitFailure=null;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});Cleared(f,version);});
        }
        yield return("source HP zero after real entry does not auto clear and real qualified death still completes",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7,zeroHp:true);var e=Execution(f);var run=f.Session.Snapshot.Get<LocalDungeonState>()!;Check.Equal(100000596U,run.Definition!.Id);Check.Equal(1,e.Stage.Symbols[51]);Check.True(!run.DungeonCleared&&run.DeadActors.IsEmpty);long version=e.Stage.Version;var result=await f.Session.SubmitAsync(f.Death());Check.True(result.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,RaidExecution:not null});Cleared(f,version);var outcome=(LocalDungeonCombatOutcome)result.Outcome!;Check.True(!outcome.RaidPlans.SelectMany(p=>p.OrderedRequests).OfType<StageSymbolChangedRequest>().Any(r=>r.Symbol.Key==51));});
        yield return("stage clear paired due clock and separate zero delay tail are consumed before one publish",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7,zeroTail:true);f.Time.Tick++;long version=Execution(f).Stage.Version;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,RaidExecution:not null});Cleared(f,version);var e=Execution(f);Check.Equal(StageDungeonState.Closed,e.Stage.Dungeons[f.Catalog.Program.Stages[0].Dungeons[1].Id]);Check.Equal(StageDungeonState.Hidden,e.Stage.Dungeons[f.Catalog.Program.Stages[0].Dungeons[2].Id]);Check.True(e.Stage.DeferredStates.IsEmpty);Check.True(!e.Stage.Timers.ContainsKey(new(StageTimerFamily.Ordinary,500,777)));});
        yield return("stage clear refuses source HP aliases before original prepare",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6,alias:true);var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("stage clear refuses unconsumed due phase effect before original prepare",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7,externalClock:true);f.Time.Tick++;var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("stage clear refuses retired binding instead of publishing bare dungeon terminal",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6);await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>[s.Get<LocalRaidDungeonState>()! with {RunId=Guid.NewGuid()}]));var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("stage clear cancelled preparation publishes no partial terminal",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7);var before=f.Session.Snapshot;using var stop=new CancellationTokenSource();f.Store.OnPrepared=stop.Cancel;await Check.ThrowsAsync<OperationCanceledException>(async()=>{await f.Session.SubmitAsync(f.Death(),stop.Token);});await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Inspect(_=>{}));Unchanged(before,f.Session.Snapshot);Check.True(f.Session.Snapshot.Active);});
        yield return("stage clear unknown commit preserves exception and retires owner without partial publish",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6);var before=f.Session.Snapshot;f.Store.CommitFailure="unknown";await Check.ThrowsAsync<IOException>(async()=>{await f.Session.SubmitAsync(f.Death());});Unchanged(before,f.Session.Snapshot);Check.True(!f.Session.Snapshot.Active);Check.True(f.Session.UncertainCommit?.Cause is IOException);});
    }
}

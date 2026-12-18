using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidStageReturnTests
{
    private static LocalRaidExecutionState Execution(RaidStageBattleClearFixture f)=>f.Session.Snapshot.Get<LocalRaidExecutionState>()!;
    private static readonly Type[] Modules=[typeof(LocalAccountSnapshot),typeof(LocalAssetsSnapshot),typeof(LocalDungeonState),typeof(LocalRaidExecutionState),typeof(LocalRaidDungeonState),typeof(LocalDungeonActorSpace),typeof(LocalTownRecovery),typeof(LocalRaidPreyReturnRecovery)];
    private static void Unchanged(SessionSnapshot a,SessionSnapshot b){foreach(var t in Modules)Check.True(ReferenceEquals(a.Modules?.GetValueOrDefault(t),b.Modules?.GetValueOrDefault(t)),"Partial return publication "+t.Name);}
    private static void Returned(RaidStageBattleClearFixture f,Guid runId,bool cleared)
    {
        Check.True(ReferenceEquals(LocalDungeonState.Empty,f.Session.Snapshot.Get<LocalDungeonState>()));
        var binding=f.Session.Snapshot.Get<LocalRaidDungeonState>()!;Check.Equal(Guid.Empty,binding.RunId);Check.True(!binding.Entered&&binding.CommittedEntry is null);
        var proof=f.Session.Snapshot.Get<LocalRaidPreyReturnRecovery>();Check.True(proof is not null&&proof.RunId==runId);Check.Equal(cleared,proof!.ClearReceiptHash is not null);
        Check.True(LocalRaidPreyReturnRecovery.TryReturnedPoint(f.Session.Id,f.Session.Snapshot,out var point));Check.Equal(f.Catalog.Lobby.WaitingPoint.Town,point.Town);
        Check.True(f.Session.Snapshot.Get<LocalTownRecovery>()!.Current(f.Store.Account));
        Check.Equal(100U,f.Store.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(80U,f.Store.Account.Selected.Gameplay.Progression.Mp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(byte type in new byte[]{6,7})
        {
            foreach(bool cleared in new[]{false,true})
            {
                yield return($"raid {type} phase0 {(cleared?"cleared":"giveup")} actual C42 C35 restores own raid point once",async()=>
                {
                    await using var f=await RaidStageBattleClearFixture.Ready(type);
                    if(cleared)Check.True((await f.Session.SubmitAsync(f.Death())).Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
                    var before=f.Session.Snapshot;var run=before.Get<LocalDungeonState>()!;long version=Execution(f).Stage.Version;int writes=f.Store.Prepares;
                    var result=await f.Session.SubmitAsync(new LocalDungeonReturnCommand());Check.True(result.Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});
                    Returned(f,run.RunId,cleared);Check.Equal(writes+1,f.Store.Prepares);
                    Check.Equal(version+(cleared?0:2),Execution(f).Stage.Version);Check.Equal(!cleared,Execution(f).Stage.Timers.ContainsKey(new(StageTimerFamily.Ordinary,500,990)));
                    var returned=f.Session.Snapshot;writes=f.Store.Prepares;
                    Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Replay});Unchanged(returned,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);
                    Check.True((await f.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome is LocalTownRecoveryOutcome {Restored:false});
                    Check.True((await f.Session.SubmitAsync(new LocalPositionCommand(901,261,1))).Outcome is LocalEntryOutcome {Status:LocalEntryStatus.RaidMovementObserved});
                    var confirmed=(LocalTownRecoveryOutcome)(await f.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome!;Check.True(confirmed.Restored);
                    Check.True(LocalRaidPreyReturnRecovery.TryRestoredPoint(f.Session.Id,f.Session.Snapshot,confirmed,out var point));Check.Equal(f.Catalog.Lobby.WaitingPoint.Town,point.Town);Check.Equal((ushort)901,point.X);Check.Equal(writes,f.Store.Prepares);
                });
            }
            yield return($"raid {type} phase0 return known rollback leaves active run and original domain until retry",async()=>
            {await using var f=await RaidStageBattleClearFixture.Ready(type);var before=f.Session.Snapshot;var run=before.Get<LocalDungeonState>()!;f.Store.CommitFailure="known";Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected});Unchanged(before,f.Session.Snapshot);f.Store.CommitFailure=null;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});Returned(f,run.RunId,false);});
        }
        yield return("phase0 return paired due clock precedes GaveUp and explicit zero delay clock tail",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6);var run=f.Session.Snapshot.Get<LocalDungeonState>()!;long version=Execution(f).Stage.Version;f.Time.Tick++;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Returned});Returned(f,run.RunId,false);Check.Equal(version+3,Execution(f).Stage.Version);Check.Equal(StageDungeonState.Closed,Execution(f).Stage.Dungeons[f.Catalog.Program.Stages[0].Dungeons[1].Id]);Check.Equal(StageDungeonState.Hidden,Execution(f).Stage.Dungeons[f.Catalog.Program.Stages[0].Dungeons[3].Id]);Check.True(Execution(f).Stage.DeferredStates.IsEmpty);});
        yield return("phase0 return bare cleared run flag without full committed clear pin refuses before prepare",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7);await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>[s.Get<LocalDungeonState>()! with {DungeonCleared=true}]));var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("phase0 return canonical changed clear receipt cannot replace original full materialized pin",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6);await f.Session.SubmitAsync(f.Death());await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>{var stock=f.Store.Assets;var key=LocalRaidStageBattleClear.Key(s.Get<LocalDungeonState>()!.RunId);var saved=stock.Receipts[key];var proof=JsonSerializer.Deserialize<LocalRaidStageClearProof>(saved.Input)!;var changed=stock with {Receipts=stock.Receipts.SetItem(key,saved with {Input=JsonSerializer.Serialize(proof with {UnixSeconds=proof.UnixSeconds+86400})})};f.Store.Assets=changed;return[changed];}));var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("phase0 return due unconsumed phase effect rejects whole original return",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(7,externalClock:true);f.Time.Tick++;var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);});
        yield return("both phase1 C42 paths reject without ordinary return fallback or prepare",async()=>
        {foreach(byte type in new byte[]{6,7}){await using var f=await RaidStageBattleClearFixture.Ready(type);await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>{var e=s.Get<LocalRaidExecutionState>()!;var scope=e.Stage.Scope with {StageIndex=1,PhaseGeneration=2};return[e with {Stage=e.Stage with {Scope=scope},Mechanics=e.Mechanics with {Scope=scope}},s.Get<LocalRaidDungeonState>()! with {Scope=scope}];}));var before=f.Session.Snapshot;int writes=f.Store.Prepares;Check.True((await f.Session.SubmitAsync(new LocalDungeonReturnCommand())).Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected});Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);}});
        yield return("canonical matching clear pin still refuses a foreign typed terminal fact",async()=>
        {
            await using var f=await RaidStageBattleClearFixture.Ready(6);await f.Session.SubmitAsync(f.Death());
            await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>
            {
                var stock=f.Store.Assets;var key=LocalRaidStageBattleClear.Key(s.Get<LocalDungeonState>()!.RunId);var saved=stock.Receipts[key];var proof=JsonSerializer.Deserialize<LocalRaidStageClearProof>(saved.Input)!;
                int index=Enumerable.Range(0,proof.Steps.Length).Single(n=>proof.Steps[n].Kind=="DungeonState");
                var fact=new StageOwnerDungeonState(new(100000233),StageDungeonState.Cleared);
                var changed=saved with {Input=JsonSerializer.Serialize(proof with {Steps=proof.Steps.SetItem(index,proof.Steps[index] with {Fact=JsonSerializer.SerializeToElement(fact)})})};
                var assets=stock with {Receipts=stock.Receipts.SetItem(key,changed)};f.Store.Assets=assets;return[assets,s.Get<LocalRaidDungeonState>()! with {CommittedClear=changed}];
            }));
            var before=f.Session.Snapshot;int writes=f.Store.Prepares;var result=await f.Session.SubmitAsync(new LocalDungeonReturnCommand());
            Check.True(result.Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected,Reason:{} why}&&why.Contains("fact order",StringComparison.Ordinal));
            Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);
        });
        yield return("committed terminal pair rejects a changed death result while clear pin stays exact",async()=>
        {
            await using var f=await RaidStageBattleClearFixture.Ready(7);await f.Session.SubmitAsync(f.Death());
            await f.Session.SubmitAsync(new RaidStageBattleClearFixture.Edit(s=>
            {
                var stock=f.Store.Assets;var clear=JsonSerializer.Deserialize<LocalRaidStageClearProof>(stock.Receipts[LocalRaidStageBattleClear.Key(s.Get<LocalDungeonState>()!.RunId)].Input)!;
                var saved=stock.Receipts[clear.DeathKey];var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(saved.Result)!;
                var changed=stock with {Receipts=stock.Receipts.SetItem(clear.DeathKey,saved with {Result=JsonSerializer.Serialize(result with {DungeonCleared=false})})};f.Store.Assets=changed;return[changed];
            }));
            var before=f.Session.Snapshot;int writes=f.Store.Prepares;var result=await f.Session.SubmitAsync(new LocalDungeonReturnCommand());
            Check.True(result.Outcome is LocalRaidPreyReturnOutcome {Result:LocalRaidPreyReturnStatus.Rejected,Reason:{} why}&&why.Contains("source entry death",StringComparison.Ordinal));
            Unchanged(before,f.Session.Snapshot);Check.Equal(writes,f.Store.Prepares);
        });
        yield return("phase0 return unknown original commit retains exception and stops owner without partial publication",async()=>
        {await using var f=await RaidStageBattleClearFixture.Ready(6);var before=f.Session.Snapshot;f.Store.CommitFailure="unknown";await Check.ThrowsAsync<IOException>(async()=>{await f.Session.SubmitAsync(new LocalDungeonReturnCommand());});Unchanged(before,f.Session.Snapshot);Check.True(!f.Session.Snapshot.Active);Check.True(f.Session.UncertainCommit?.Cause is IOException);});
    }
}

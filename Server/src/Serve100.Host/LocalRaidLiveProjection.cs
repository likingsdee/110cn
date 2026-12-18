using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public sealed record LocalRaidLiveNotice(ushort Opcode,byte[] Body);
/// <summary>Projects already-published owner plans only. Call sends while holding
/// the existing ProjectionGate. No store, gameplay owner, sent-history registry,
/// retry or extra lock lives here; transport failure propagates to its caller.</summary>
public static class LocalRaidLiveProjection
{
    public static ImmutableArray<LocalRaidLiveNotice> Build(LocalRaidExecutionState? execution,
        ImmutableArray<StageExecutionPlan> plans,SessionSnapshot snapshot)
    {
        if(plans.IsDefaultOrEmpty)return [];
        RequireCurrent(execution,snapshot);
        var committed=execution!;var scope=committed.Stage.Scope;
        var notices=ImmutableArray.CreateBuilder<LocalRaidLiveNotice>();
        var symbols=new List<LocalRaidPairView>(255);var keys=new HashSet<int>();
        void Flush()
        {
            if(symbols.Count==0)return;
            notices.Add(new(LocalRaidStagePackets.SymbolsOpcode,LocalRaidStagePackets.Symbols(symbols)));
            symbols.Clear();keys.Clear();
        }
        long? version=null;
        foreach(var plan in plans)
        {
            if(plan is null||plan.After is null||plan.Scope!=scope||plan.After.Scope!=scope
                ||plan.ExpectedVersion<0||plan.ExpectedVersion==long.MaxValue||plan.After.Version!=plan.ExpectedVersion+1
                ||version is {} expected&&plan.ExpectedVersion!=expected||plan.EvidenceId==Guid.Empty
                ||plan.IgnoredAfterClear||plan.OrderedRequests.IsDefault)
                throw Invalid("Live raid plan chain is not the original strict successful scope/version sequence");
            foreach(var request in plan.OrderedRequests)
            {
                if(request is null)throw Invalid("Live raid plan contains a null typed request");
                switch(request)
                {
                    case StageSymbolChangedRequest value:
                        // A second same-key write receives its own native batch,
                        // preserving the intermediate write even for clients
                        // whose batch consumer refreshes only after the list.
                        if(keys.Contains(value.Symbol.Key))Flush();
                        symbols.Add(new(unchecked((uint)value.Symbol.Key),unchecked((uint)value.After)));
                        keys.Add(value.Symbol.Key);if(symbols.Count==255)Flush();break;
                    case StageDungeonStateChangedRequest value:
                        if(!Enum.IsDefined(value.After))throw Invalid("Live raid state has no verified native enum");
                        Flush();notices.Add(new(LocalRaidStagePackets.DungeonStateOpcode,
                            LocalRaidStagePackets.DungeonState(unchecked((uint)value.Dungeon.Value),0,(byte)value.After)));break;
                    // Domain requests are internal classification/calculation;
                    // their actual ChangedRequest follows in the same plan.
                    // No N571/N572/N583 or other unknown notice is inferred.
                }
            }
            Flush();version=plan.After.Version;
        }
        if(!ReferenceEquals(plans[^1].After,committed.Stage)||version!=committed.Stage.Version)
            throw Invalid("Live raid final After is not the exact published execution Stage");
        return notices.ToImmutable();
    }
    public static ValueTask SendEntryAsync(LocalDungeonOutcome outcome,GameSession session,
        Func<byte[],CancellationToken,ValueTask> send,ushort sequence,CancellationToken token=default)
        =>outcome is {Result:LocalDungeonStatus.EntryStarted,Apply:true}
            ?SendAsync(outcome.RaidExecution,outcome.RaidPlans,session,send,sequence,token):ValueTask.CompletedTask;
    public static ValueTask SendCombatAsync(LocalDungeonCombatOutcome outcome,GameSession session,
        Func<byte[],CancellationToken,ValueTask> send,ushort sequence,CancellationToken token=default)
        =>outcome is {Result:LocalDungeonCombatStatus.Accepted,Apply:true}
            ?SendAsync(outcome.RaidExecution,outcome.RaidPlans,session,send,sequence,token):ValueTask.CompletedTask;
    /// <summary>The result/return owner may reuse this after filtering its own
    /// successful status and while holding the same existing projection gate.</summary>
    public static async ValueTask SendAsync(LocalRaidExecutionState? execution,ImmutableArray<StageExecutionPlan> plans,
        GameSession session,Func<byte[],CancellationToken,ValueTask> send,ushort sequence,CancellationToken token=default)
    {
        if(plans.IsDefaultOrEmpty)return;
        token.ThrowIfCancellationRequested();
        var notices=Build(execution,plans,session.Snapshot);
        // Validate every body and frame before sending any bytes. Existing
        // transport/clock fault handling retires after a send exception.
        var frames=notices.Select(n=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,n.Opcode,sequence,n.Body)).ToArray();
        foreach(var frame in frames)
        {
            token.ThrowIfCancellationRequested();RequireCurrent(execution,session.Snapshot);
            await send(frame,token);
        }
    }
    /// <summary>Called from the existing 250ms clock position, before its later
    /// death/Oculus gate acquisition. Pass LocalRevivalModule.ProjectionGate(session);
    /// do not invoke this while that same semaphore is already held.</summary>
    public static async ValueTask<LocalRaidClockOutcome?> AdvanceClockAsync(GameSession session,TimeProvider time,
        SemaphoreSlim existingGate,Func<byte[],CancellationToken,ValueTask> send,ushort sequence,CancellationToken token=default)
    {
        await existingGate.WaitAsync(token);
        try
        {
            // This is the authoritative due read, after acquiring the same gate
            // as routes. The caller's optional outer due check is only a hint.
            var due=LocalRaidClockRules.Due(session.Snapshot,time);if(due is null)return null;
            var result=await session.SubmitAsync(due,token);
            if(result.Outcome is not LocalRaidClockOutcome outcome)throw Invalid("Raid clock returned no actual owner outcome");
            if(outcome.Result==LocalRaidClockStatus.Advanced)
            {
                if(outcome.Plan is null)throw Invalid("Successful clock lost its actual ordered plan");
                await SendAsync(outcome.Execution,[outcome.Plan],session,send,sequence,token);
            }
            return outcome;
        }
        finally{existingGate.Release();}
    }
    private static void RequireCurrent(LocalRaidExecutionState? execution,SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();var raid=snapshot.Get<LocalRaidState>();
        if(!snapshot.Active||execution?.Stage is null||account is null||channel is null||raid is null
            ||!ReferenceEquals(snapshot.Get<LocalRaidExecutionState>(),execution)||!execution.Current(account,channel,raid))
            throw Invalid("Live raid projection requires the exact currently published successful execution and current owner");
    }
    private static InvalidDataException Invalid(string message)=>new(message);
}

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalSessionProjectionGate
{
    private sealed class PartyGateEntry
    {
        public SemaphoreSlim Gate {get;}=new(1,1);
        public long LastUsedTicks=Environment.TickCount64;
    }

    // Foreground routes and the connection's death clock share one gate by
    // session identity, even when they hold different RouteContext records.
    // This owns projection ordering only; GameSession still owns all state.
    private static readonly ConditionalWeakTable<GameSession,SemaphoreSlim> Gates=new();
    // Shared party dungeons key their projection gate by the immutable party
    // Generation so leader handoff during departure never splits concurrent locks.
    private static readonly ConcurrentDictionary<Guid,PartyGateEntry> PartyGates=new();
    private const long PartyGateIdleMs=600_000;

    internal static SemaphoreSlim For(GameSession session)=>Gates.GetValue(session,static _=>new(1,1));

    internal static SemaphoreSlim ForParty(Guid generation)
    {
        if(generation==Guid.Empty)throw new ArgumentException("Party projection gate requires a nonzero generation",nameof(generation));
        long now=Environment.TickCount64;
        if(PartyGates.Count>256)
        {
            foreach(var kvp in PartyGates)
            {
                if(kvp.Key!=generation&&kvp.Value.Gate.CurrentCount==1&&now-Volatile.Read(ref kvp.Value.LastUsedTicks)>PartyGateIdleMs)
                    PartyGates.TryRemove(kvp);
            }
        }
        var entry=PartyGates.GetOrAdd(generation,static _=>new PartyGateEntry());
        Volatile.Write(ref entry.LastUsedTicks,now);
        return entry.Gate;
    }

    // Hold through the owner command and the admission of its replies. Use
    // this only for handlers that do not acquire this or a paired owner gate.
    internal static IFrameHandler Serialize(IFrameHandler handler)=>handler is SerializedHandler?handler:new SerializedHandler(handler);

    internal static async ValueTask<RouteResult> RunAsync(RouteContext context,CancellationToken token,
        Func<ValueTask<RouteResult>> handle)
    {
        var gate=For(context.Session);
        await gate.WaitAsync(token);
        try{return await handle();}
        finally{gate.Release();}
    }

    private sealed class SerializedHandler(IFrameHandler handler):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var gate=For(context.Session);
            await gate.WaitAsync(token);
            try{return await handler.HandleAsync(packet,context,token);}
            finally{gate.Release();}
        }
    }

    // Never remove or replace a live entry: a pending waiter must not acquire
    // a different gate from its holder. Connection cancellation wakes waiters,
    // and shutdown joins dispatch/owner/clock before releasing their references.
    // No AvailableWaitHandle is used, so these managed-only semaphores and their
    // weak-key entries can be collected with the session without early Dispose.
}

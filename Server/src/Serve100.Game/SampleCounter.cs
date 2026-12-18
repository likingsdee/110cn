using System.Collections.Immutable;

namespace Serve100.Game;

public enum CounterStatus : byte
{
    Opened=1, Committed=2, Duplicate=3, Invalid=4, NotBound=5, RevisionConflict=6,
    DuplicateConflict=7, StaleRequest=8, PersistenceFailure=9, LeaseLost=10, AlreadyBound=11
}
public sealed record CounterCommand(uint CounterId, byte Action, ulong RequestId, ulong ExpectedRevision, int Delta) : SessionCommand;
public sealed record CounterSnapshot(uint CounterId, long Value, long Revision, long LastRequestId, int LastDelta, long Epoch, Guid Owner) : IModuleState
{
    public static CounterSnapshot Empty(uint id) => new(id,0,0,0,0,0,Guid.Empty);
}
public sealed record CounterOutcome(CounterStatus Status, CounterSnapshot State, bool ApplyState=false, string? FailurePhase=null) : IModuleOutcome
{
    string IModuleOutcome.Status => Status.ToString();
    public ImmutableArray<IModuleState> StateChanges => ApplyState ? [State] : [];
}
public interface IPreparedCounterWrite : IDisposable
{
    CounterSnapshot Proposed { get; }
    void Commit();
}
public interface ICounterStore
{
    Task InitializeCounterAsync(CancellationToken token);
    Task<CounterSnapshot?> ReadCounterAsync(uint id, CancellationToken token);
    ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id, Guid owner, CancellationToken token);
    ValueTask<IPreparedCounterWrite> PrepareAddAsync(CounterSnapshot expected, CounterSnapshot next, CancellationToken token);
}
public sealed class CounterPersistenceException(string message, Exception? inner=null) : Exception(message,inner);
public sealed class CounterLeaseException : Exception;

/// <summary>Example-specific semantics; not a global gameplay deduplication policy.</summary>
public static class CounterRules
{
    public const long MaximumValue=1_000_000;
    public static bool ValidShape(CounterCommand c) => c.CounterId is >=1 and <=1_000_000
        && (c.Action==0 ? c.RequestId==0 && c.ExpectedRevision==0 && c.Delta==0
            : c.Action==1 && c.RequestId is >0 and <=long.MaxValue && c.ExpectedRevision<=long.MaxValue
                && c.Delta is >=-100 and <=100 && c.Delta!=0);
    public static CounterStatus? RejectAdd(CounterCommand c, CounterSnapshot s)
    {
        if(c.RequestId==(ulong)s.LastRequestId)
            return c.Delta==s.LastDelta && c.ExpectedRevision==(ulong)(s.Revision-1) ? CounterStatus.Duplicate : CounterStatus.DuplicateConflict;
        if(c.RequestId<(ulong)s.LastRequestId)return CounterStatus.StaleRequest;
        if(c.ExpectedRevision!=(ulong)s.Revision)return CounterStatus.RevisionConflict;
        if(s.Revision==long.MaxValue || s.Value+c.Delta is <0 or >MaximumValue)return CounterStatus.Invalid;
        return null;
    }
}

public sealed class CounterExecutor(ICounterStore store) : ICommandExecutor
{
    private readonly FoundationExecutor _foundation=new();
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if(command is not CounterCommand c)return await _foundation.ExecuteAsync(command,context,token);
        CounterSnapshot? bound=context.Snapshot.Get<CounterSnapshot>();
        CounterSnapshot before=bound ?? CounterSnapshot.Empty(c.CounterId);
        CommandEffect Result(CounterStatus status) => new("TestCounter",new CounterOutcome(status,before));
        if(!CounterRules.ValidShape(c))return Result(CounterStatus.Invalid);
        if(c.Action==0 && bound!=null)return Result(CounterStatus.AlreadyBound);
        if(c.Action==1)
        {
            if(bound==null || before.CounterId!=c.CounterId)return Result(CounterStatus.NotBound);
            if(CounterRules.RejectAdd(c,before) is { } rejection)return Result(rejection);
        }
        token.ThrowIfCancellationRequested();
        try
        {
            IPreparedCounterWrite write=c.Action==0
                ? await store.PrepareOpenAsync(c.CounterId,context.SessionId,token)
                : await store.PrepareAddAsync(before,before with
                    {Value=before.Value+c.Delta,Revision=before.Revision+1,LastRequestId=(long)c.RequestId,LastDelta=c.Delta},token);
            try {return new("TestCounter",Prepared:new Prepared(write,before,c.Action==0?CounterStatus.Opened:CounterStatus.Committed));}
            catch {write.Dispose();throw;}
        }
        catch(CounterLeaseException) {return Result(CounterStatus.LeaseLost);}
        catch(CounterPersistenceException) {return new("TestCounter",new CounterOutcome(CounterStatus.PersistenceFailure,before,FailurePhase:"Prepare"));}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedCounterWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedCounterWrite write, CounterSnapshot before, CounterStatus status)
        {
            _write=write;
            Success=new("TestCounter",new CounterOutcome(status,write.Proposed,ApplyState:true));
            _failure=new("TestCounter",new CounterOutcome(CounterStatus.PersistenceFailure,before,FailurePhase:"Commit"));
        }
        public CommandEffect? Commit()
        {
            try {_write.Commit();return null;}
            catch(CounterPersistenceException) {Dispose();return _failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}

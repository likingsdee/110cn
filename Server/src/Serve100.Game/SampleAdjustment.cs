using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Second TEST_ONLY module. Shares the counter mutation IDs, not a framework-wide replay policy.</summary>
public sealed record AdjustmentCommand(uint CounterId, ulong RequestId, ulong ExpectedRevision, int Delta) : SessionCommand;
public sealed record AdjustmentSnapshot(uint CounterId, long TotalApplied, long Operations, long LastCounterValue, long LastCounterRevision) : IModuleState
{
    public static AdjustmentSnapshot Empty(uint id) => new(id,0,0,0,0);
}
public sealed record AdjustmentOutcome(CounterStatus Status, CounterSnapshot Counter, AdjustmentSnapshot Adjustment,
    bool ApplyState=false, string? FailurePhase=null) : IModuleOutcome
{
    string IModuleOutcome.Status => Status.ToString();
    public ImmutableArray<IModuleState> StateChanges => ApplyState ? [Counter,Adjustment] : [];
}
public interface IPreparedAdjustmentWrite : IDisposable
{
    CounterSnapshot ProposedCounter { get; }
    AdjustmentSnapshot ProposedAdjustment { get; }
    void Commit();
}
public interface IAdjustmentStore
{
    Task InitializeAdjustmentAsync(CancellationToken token);
    Task<AdjustmentSnapshot> ReadAdjustmentAsync(uint id,CancellationToken token);
    ValueTask<IPreparedAdjustmentWrite> PrepareAdjustmentAsync(CounterSnapshot expectedCounter,CounterSnapshot nextCounter,
        AdjustmentSnapshot expectedAdjustment,AdjustmentSnapshot nextAdjustment,CancellationToken token);
}

/// <summary>One session serializes both sample modules. Persistence uses the same fenced counter transaction.</summary>
public sealed class AdjustmentExecutor(ICounterStore counterStore,IAdjustmentStore store) : ICommandExecutor
{
    private readonly CounterExecutor _counter=new(counterStore);
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not AdjustmentCommand c)return await _counter.ExecuteAsync(command,context,token);
        var before=context.Snapshot.Get<CounterSnapshot>() ?? CounterSnapshot.Empty(c.CounterId);
        var previous=context.Snapshot.Get<AdjustmentSnapshot>() ?? await store.ReadAdjustmentAsync(c.CounterId,token);
        CommandEffect Result(CounterStatus status,string? phase=null)=>new("TestAdjustment",new AdjustmentOutcome(status,before,previous,FailurePhase:phase));
        var shape=new CounterCommand(c.CounterId,1,c.RequestId,c.ExpectedRevision,c.Delta);
        if(!CounterRules.ValidShape(shape))return Result(CounterStatus.Invalid);
        if(context.Snapshot.Get<CounterSnapshot>()==null || before.CounterId!=c.CounterId)return Result(CounterStatus.NotBound);
        if(CounterRules.RejectAdd(shape,before) is {} rejected)return Result(rejected);
        if(previous.Operations==long.MaxValue)return Result(CounterStatus.Invalid);
        var next=before with {Value=before.Value+c.Delta,Revision=before.Revision+1,LastRequestId=(long)c.RequestId,LastDelta=c.Delta};
        var adjustment=previous with {TotalApplied=checked(previous.TotalApplied+c.Delta),Operations=previous.Operations+1,
            LastCounterValue=next.Value,LastCounterRevision=next.Revision};
        token.ThrowIfCancellationRequested();
        try
        {
            var write=await store.PrepareAdjustmentAsync(before,next,previous,adjustment,token);
            try {return new("TestAdjustment",Prepared:new Prepared(write,before,previous));}
            catch {write.Dispose();throw;}
        }
        catch(CounterLeaseException){return Result(CounterStatus.LeaseLost);}
        catch(CounterPersistenceException){return Result(CounterStatus.PersistenceFailure,"Prepare");}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedAdjustmentWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedAdjustmentWrite write,CounterSnapshot before,AdjustmentSnapshot previous)
        {
            _write=write;
            Success=new("TestAdjustment",new AdjustmentOutcome(CounterStatus.Committed,write.ProposedCounter,write.ProposedAdjustment,true));
            _failure=new("TestAdjustment",new AdjustmentOutcome(CounterStatus.PersistenceFailure,before,previous,FailurePhase:"Commit"));
        }
        public CommandEffect? Commit()
        {
            try {_write.Commit();return null;}
            catch(CounterPersistenceException){Dispose();return _failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}

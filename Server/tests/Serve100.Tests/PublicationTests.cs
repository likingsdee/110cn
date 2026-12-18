using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

/// <summary>Faults stay in Tests. Durable writes are actual MySQL counter transactions.</summary>
internal static class PublicationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Publication rejects malformed previews before durable commit and releases transactions",PreviewFaults);
        yield return ("Publication reads module material before commit and atomically replaces two immutable states",MaterializeBeforeCommit);
        yield return ("Counter Proposed getter failure releases the prepared MySQL transaction",CounterProposedFailure);
        yield return ("Unknown commit exceptions retire the owner and reconnect recovers actual durable state",UnknownCommit);
        yield return ("A definitely failed commit cannot publish module state changes",FailureCannotPublish);
    }

    private sealed record PublicationCommand : SessionCommand;
    private sealed record CompanionState(long Value) : IModuleState;
    private enum Fault { None,Status,Changes,Duplicate,NullState,Nested,Success,UnknownBeforeCommit,UnknownAfterCommit,FailureWithChanges }
    private sealed class PublicationFault(string message) : InvalidOperationException(message);

    private static CounterCommand Open => new(17,0,0,0,0);
    private static CounterCommand Add => new(17,1,1,0,7);

    private static async Task PreviewFaults()
    {
        foreach(var fault in new[]{Fault.Status,Fault.Changes,Fault.Duplicate,Fault.NullState,Fault.Nested,Fault.Success})
        {
            await using var fixture=await Fixture.CreateAsync();var store=fixture.Store;
            var executor=new PublicationExecutor(store,fault);await using var session=new GameSession(1,executor);
            await session.SubmitAsync(Open);var snapshot=session.Snapshot;var before=await store.ReadCounterAsync(17,default);
            await Check.ThrowsAsync<InvalidOperationException>(async()=>await session.SubmitAsync(new PublicationCommand()));
            Check.Equal(0,executor.Last!.CommitCalls);Check.Equal(1,executor.Last.DisposeCalls);
            Check.Equal(before,await store.ReadCounterAsync(17,default));Check.Equal(before,session.Snapshot.Get<CounterSnapshot>());
            Check.Equal(snapshot.ProcessedCommands,session.Snapshot.ProcessedCommands);
            Check.Equal<CompanionState?>(null,session.Snapshot.Get<CompanionState>());
            Check.Equal(0L,snapshot.Get<CounterSnapshot>()!.Value);await fixture.CheckDurableAsync(0);
        }
    }

    private static async Task MaterializeBeforeCommit()
    {
        await using var fixture=await Fixture.CreateAsync();var store=fixture.Store;
        var executor=new PublicationExecutor(store,Fault.None);await using var session=new GameSession(1,executor);
        await session.SubmitAsync(Open);var old=session.Snapshot;
        var result=await session.SubmitAsync(new PublicationCommand());
        await executor.Last!.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check.Equal("PublicationCommitted",result.Status);Check.Equal(1,executor.Last!.CommitCalls);Check.Equal(1,executor.Last.DisposeCalls);
        Check.True(executor.Last.Outcome.StatusReads>0);Check.True(executor.Last.Outcome.StateReads>0);
        var current=session.Snapshot;Check.Equal(7L,current.Get<CounterSnapshot>()!.Value);Check.Equal(7L,current.Get<CompanionState>()!.Value);
        Check.Equal(await store.ReadCounterAsync(17,default),current.Get<CounterSnapshot>());
        Check.Equal(0L,old.Get<CounterSnapshot>()!.Value);Check.Equal<CompanionState?>(null,old.Get<CompanionState>());
        Check.Equal(old.ProcessedCommands+1,current.ProcessedCommands);await fixture.CheckDurableAsync(1);
    }

    private static async Task CounterProposedFailure()
    {
        await using var fixture=await Fixture.CreateAsync();var actual=fixture.Store;
        var store=new ProposedFaultStore(actual);await using var session=new GameSession(1,new CounterExecutor(store));
        await session.SubmitAsync(Open);var before=await actual.ReadCounterAsync(17,default);var snapshot=session.Snapshot;
        await Check.ThrowsAsync<PublicationFault>(async()=>await session.SubmitAsync(Add));
        Check.Equal(0,store.Last!.CommitCalls);Check.Equal(1,store.Last.DisposeCalls);
        Check.Equal(before,await actual.ReadCounterAsync(17,default));Check.Equal(before,session.Snapshot.Get<CounterSnapshot>());
        Check.Equal(snapshot.ProcessedCommands,session.Snapshot.ProcessedCommands);await fixture.CheckDurableAsync(0);
        // The rolled-back request has not become a duplicate and can still be committed.
        store.ThrowOnProposed=false;var retry=await session.SubmitAsync(Add);
        Check.Equal(CounterStatus.Committed,((CounterOutcome)retry.Outcome!).Status);
        Check.Equal(7L,(await actual.ReadCounterAsync(17,default))!.Value);
        Check.Equal(await actual.ReadCounterAsync(17,default),session.Snapshot.Get<CounterSnapshot>());
    }

    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.UnknownBeforeCommit,Fault.UnknownAfterCommit})
        {
            await using var fixture=await Fixture.CreateAsync();var store=fixture.Store;
            var executor=new PublicationExecutor(store,fault);await using var old=new GameSession(1,executor);await old.SubmitAsync(Open);
            Exception? failure=null;
            try {await old.SubmitAsync(new PublicationCommand());}catch(Exception ex){failure=ex;}
            Check.True(failure is PublicationFault,"Retirement cancellation must preserve the original commit fault");
            await old.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!old.Snapshot.Active);
            Check.True(ReferenceEquals(failure,old.UncertainCommit!.Cause));Check.Equal("Commit",old.UncertainCommit.Phase);
            Check.Equal("Unknown",old.UncertainCommit.Result);Check.Equal(old.Id,old.UncertainCommit.SessionId);
            Check.True(old.UncertainCommit.Command is PublicationCommand);
            Check.Equal(1,executor.Last!.CommitCalls);Check.Equal(1,executor.Last.DisposeCalls);
            Check.Equal(0L,old.Snapshot.Get<CounterSnapshot>()!.Value);Check.Equal<CompanionState?>(null,old.Snapshot.Get<CompanionState>());
            await Check.ThrowsAsync<OperationCanceledException>(async()=>await old.SubmitAsync(new ObserveFrameCommand("must-not-run")));
            long durable=fault==Fault.UnknownAfterCommit?7:0;Check.Equal(durable,(await store.ReadCounterAsync(17,default))!.Value);
            await fixture.CheckDurableAsync(durable==0?0:1);
            await using var replacement=new GameSession(1,new CounterExecutor(store));var recovered=await replacement.SubmitAsync(Open);
            Check.Equal(durable,((CounterOutcome)recovered.Outcome!).State.Value);
            Check.Equal(await store.ReadCounterAsync(17,default),replacement.Snapshot.Get<CounterSnapshot>());
            var next=new CounterCommand(17,1,durable==0?1UL:2UL,durable==0?0UL:1UL,1);
            await replacement.SubmitAsync(next);Check.Equal(durable+1,(await store.ReadCounterAsync(17,default))!.Value);
            Check.Equal(0L,old.Snapshot.Get<CounterSnapshot>()!.Value);
        }
    }

    private static async Task FailureCannotPublish()
    {
        await using var fixture=await Fixture.CreateAsync();var store=fixture.Store;
        var executor=new PublicationExecutor(store,Fault.FailureWithChanges);await using var session=new GameSession(1,executor);
        await session.SubmitAsync(Open);var before=await store.ReadCounterAsync(17,default);
        Exception? failure=null;
        try {await session.SubmitAsync(new PublicationCommand());}catch(Exception ex){failure=ex;}
        Check.True(failure is InvalidOperationException or OperationCanceledException,"Invalid failed publication must not report success");
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check.Equal(1,executor.Last!.CommitCalls);Check.Equal(1,executor.Last.DisposeCalls);
        Check.Equal(before,await store.ReadCounterAsync(17,default));Check.Equal(before,session.Snapshot.Get<CounterSnapshot>());
        Check.Equal<CompanionState?>(null,session.Snapshot.Get<CompanionState>());await fixture.CheckDurableAsync(0);
    }

    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,ICounterStore store) : IAsyncDisposable
    {
        public ICounterStore Store {get;}=store;
        public static async Task<Fixture> CreateAsync()
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var database=await MySqlTestDatabase.CreateAsync(deadline.Token);
            MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlCounterTests.ActivateAsync(database.Factory,["foundation","counter"],deadline.Token);
                ICounterStore store=new MySqlStateStore(lease);
                await store.InitializeCounterAsync(deadline.Token);
                return new(database,lease,store);
            }
            catch
            {
                try {if(lease is not null)await lease.DisposeAsync();}
                finally {await database.DisposeAsync();}
                throw;
            }
        }
        public async Task CheckDurableAsync(long receipts)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token=deadline.Token;
            Check.Equal(receipts,await MySqlCounterTests.ReceiptCountAsync(database.Factory,token));
            await using var db=await database.Factory.OpenAsync(token,dedicated:true);
            await using var tx=await db.BeginTransactionAsync(token);
            using var row=new MySqlCommand("SELECT id FROM test_counter_state WHERE id=17 FOR UPDATE NOWAIT",db,tx);
            Check.Equal(17L,Convert.ToInt64(await row.ExecuteScalarAsync(token)));
            row.CommandText="SELECT singleton FROM s9a1_storage_state WHERE singleton=1 FOR UPDATE NOWAIT";
            Check.Equal(1L,Convert.ToInt64(await row.ExecuteScalarAsync(token)));
            await tx.RollbackAsync(token);
        }
        public async ValueTask DisposeAsync()
        {
            try {await lease.DisposeAsync();}
            finally {await database.DisposeAsync();}
        }
    }

    private sealed class PublicationExecutor(ICounterStore store,Fault fault) : ICommandExecutor
    {
        private readonly CounterExecutor _counter=new(store);
        public PublicationPrepared? Last {get;private set;}
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not PublicationCommand)return await _counter.ExecuteAsync(command,context,token);
            var before=context.Snapshot.Get<CounterSnapshot>()!;
            var next=before with{Value=before.Value+7,Revision=before.Revision+1,LastRequestId=1,LastDelta=7};
            var write=await store.PrepareAddAsync(before,next,token);
            Last=new(write,next,fault);return new("PublicationTest",Prepared:Last);
        }
    }

    private sealed class PublicationPrepared : IPreparedCommandEffect
    {
        private readonly IPreparedCounterWrite _write;
        private readonly Fault _fault;
        private readonly CommandEffect _success;
        public ProbeOutcome Outcome {get;}
        public int CommitCalls,DisposeCalls;
        public TaskCompletionSource Disposed {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PublicationPrepared(IPreparedCounterWrite write,CounterSnapshot next,Fault fault)
        {
            _write=write;_fault=fault;Outcome=new(this,next,fault);
            _success=fault==Fault.Nested?new("NestedPreview",Prepared:new NestedPrepared()):new("PublicationTest",Outcome);
        }
        public CommandEffect Success
        {
            get
            {
                if(CommitCalls!=0)throw new PublicationFault("Success accessed after COMMIT");
                if(_fault==Fault.Success)throw new PublicationFault("Success preview getter fault");
                return _success;
            }
        }
        public CommandEffect? Commit()
        {
            CommitCalls++;
            if(_fault==Fault.UnknownBeforeCommit)throw new PublicationFault("Unknown failure before MySQL COMMIT");
            if(_fault==Fault.FailureWithChanges)return new("FailedMustNotPublish",new FixedOutcome("DefinitelyFailed",Outcome.UncheckedStates));
            _write.Commit();
            if(_fault==Fault.UnknownAfterCommit)throw new PublicationFault("Unknown failure after MySQL COMMIT");
            return null;
        }
        public void Dispose(){DisposeCalls++;_write.Dispose();Disposed.TrySetResult();}
    }

    private sealed class ProbeOutcome(PublicationPrepared prepared,CounterSnapshot next,Fault fault) : IModuleOutcome
    {
        public int StatusReads,StateReads;
        public ImmutableArray<IModuleState> UncheckedStates => [next,new CompanionState(next.Value)];
        public string Status
        {
            get
            {
                StatusReads++;
                if(prepared.CommitCalls!=0)throw new PublicationFault("Status accessed after COMMIT");
                if(fault==Fault.Status)throw new PublicationFault("Status getter fault");
                return "PublicationCommitted";
            }
        }
        public ImmutableArray<IModuleState> StateChanges
        {
            get
            {
                StateReads++;
                if(prepared.CommitCalls!=0)throw new PublicationFault("StateChanges accessed after COMMIT");
                return fault switch
                {
                    Fault.Changes=>throw new PublicationFault("StateChanges getter fault"),
                    Fault.Duplicate=>[next,next],
                    Fault.NullState=>[next,null!],
                    _=>UncheckedStates
                };
            }
        }
    }
    private sealed record FixedOutcome(string Status,ImmutableArray<IModuleState> StateChanges) : IModuleOutcome;
    private sealed class NestedPrepared : IPreparedCommandEffect
    {
        public CommandEffect Success=>new("Noop");
        public CommandEffect? Commit()=>throw new PublicationFault("Nested prepared commit must not execute");
        public void Dispose() { }
    }

    private sealed class ProposedFaultStore(ICounterStore inner) : ICounterStore
    {
        public bool ThrowOnProposed=true;
        public ProposedFaultWrite? Last {get;private set;}
        public Task InitializeCounterAsync(CancellationToken token)=>inner.InitializeCounterAsync(token);
        public Task<CounterSnapshot?> ReadCounterAsync(uint id,CancellationToken token)=>inner.ReadCounterAsync(id,token);
        public ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id,Guid owner,CancellationToken token)=>inner.PrepareOpenAsync(id,owner,token);
        public async ValueTask<IPreparedCounterWrite> PrepareAddAsync(CounterSnapshot expected,CounterSnapshot next,CancellationToken token)
        {
            var write=await inner.PrepareAddAsync(expected,next,token);
            if(!ThrowOnProposed)return write;
            Last=new(write);return Last;
        }
    }
    private sealed class ProposedFaultWrite(IPreparedCounterWrite inner) : IPreparedCounterWrite
    {
        public int CommitCalls,DisposeCalls;
        public CounterSnapshot Proposed=>throw new PublicationFault("Counter Proposed getter fault");
        public void Commit(){CommitCalls++;inner.Commit();}
        public void Dispose(){DisposeCalls++;inner.Dispose();}
    }
}

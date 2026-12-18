using System.Collections.Immutable;
using System.Reflection;
using System.Threading.Channels;
using Serve100.Game;

namespace Serve100.Tests;

// Reuse the real central GameSession from the
// existing LocalRaidSharedPartyTests partial fixture. No socket fixture needed.
internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> CoordinatorRegressionCases()
    {
        yield return("Shared admission rejects invalid proof before commit and preserves uncertain commit",AdmissionCommitBoundary);
        yield return("Shared admission succeeds across character revision drift and reuses planned proof once",AdmissionRevisionDriftAndPlanReuse);
        yield return("Shared revival capacity rejection releases its newly reserved pending claim",RevivalCapacityReleasesClaim);
        yield return("Shared revival caller cancellation preserves registered work and one commit",RevivalCanceledCallerKeepsWork);
        yield return("Shared revival stop joins registered work and its pending-claim cleanup",RevivalStopJoinsClaimCleanup);
        yield return("Shared revival pending replay joins original work across confirmation and registration",RevivalReplayRegistration);
    }
    private static readonly TimeSpan CoordinatorRegressionTimeout=TimeSpan.FromSeconds(5);
    private sealed class CoordinatorAdmissionStore(LocalRaidSharedAdmissionRequest original):ILocalAssetsStore,ILocalRaidSharedAdmissionStore
    {
        public bool InvalidReceipt;public Exception? Failure;public int Commits,Reads,PlanPrepares,RequestPrepares;
        public Func<LocalAccountSnapshot,LocalAssetsSnapshot>? AssetsOverride;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>Task.FromResult(AssetsOverride is not null?AssetsOverride(expected):original.Members.Single(member=>member.Identity.OwnerGuid==expected.OwnerGuid).BeforeAssets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
        {RequestPrepares++;return ValueTask.FromResult<IPreparedLocalRaidSharedAdmissionWrite>(new Write(LocalRaidSharedAdmissionRules.Plan(request,token),this));}
        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionPlan plan,CancellationToken token)
        {PlanPrepares++;return ValueTask.FromResult<IPreparedLocalRaidSharedAdmissionWrite>(new Write(plan,this));}
        public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
        {Reads++;return Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);}
        private sealed class Write:IPreparedLocalRaidSharedAdmissionWrite
        {
            private readonly CoordinatorAdmissionStore owner;
            public Write(LocalRaidSharedAdmissionPlan plan,CoordinatorAdmissionStore owner)
            {this.owner=owner;var receipt=plan.Receipt;Receipt=owner.InvalidReceipt?receipt with {ManifestSha256=new('F',64)}:receipt;}
            public LocalRaidSharedAdmissionReceipt Receipt {get;}
            public bool Replay=>false;
            public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];
            public void Commit(){owner.Commits++;if(owner.Failure is {} error)throw error;}
            public void Dispose() { }
        }
    }
    private static async Task AdmissionRevisionDriftAndPlanReuse()
    {
        var setup=await RuntimeSetup(2);await using var f=setup.F;
        // Advance both members' revisions after recruiting/party setup without changing display attributes.
        foreach(var player in setup.P)
        {
            var oldAccount=player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var bumped=oldAccount.Selected! with {Revision=oldAccount.Selected.Revision+7};
            var nextAccount=oldAccount with {Selected=bumped,Characters=[bumped]};
            f.Store.Accounts[player.OwnerGuid]=nextAccount;
            await player.Session.SubmitAsync(new Seed(nextAccount,player.Session.Snapshot.Get<LocalChannelState>()!));
        }
        var reserved=await f.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,reserved.Result);
        var template=RuntimeRequest(reserved.Reservation!);
        var store=new CoordinatorAdmissionStore(template)
        {
            AssetsOverride=expected=>
            {
                var baseAssets=template.Members.Single(m=>m.Identity.OwnerGuid==expected.OwnerGuid).BeforeAssets;
                return baseAssets with {Revision=expected.Selected!.Revision};
            }
        };
        await using var coordinator=new LocalRaidSharedAdmissionCoordinator(f.Raids,f.Store,store,store,4);
        var result=await coordinator.StartAsync(setup.P[0]);
        Check.Equal(LocalRaidSharedRuntimeStatus.Activated,result.Result);
        Check.Equal(1,store.PlanPrepares);
        Check.Equal(0,store.RequestPrepares);
        Check.Equal(1,store.Commits);
        var admitted=result.Runtime!.Admission!;
        var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(
            LocalRaidSharedAdmissionRules.Plan(template with
            {
                Members=template.Members.Select(m=>
                {
                    var acc=f.Store.Accounts[m.Identity.OwnerGuid];
                    return m with {ExpectedAccount=acc,BeforeAssets=m.BeforeAssets with {Revision=acc.Selected!.Revision}};
                }).ToImmutableArray()
            }).ReceiptInput);
        Check.Equal(admitted.IntentIdentity,decoded.Receipt.IntentIdentity);
        for(int i=0;i<setup.P.Length;i++)
            Check.Equal(f.Store.Accounts[setup.P[i].OwnerGuid].Selected!.Revision,admitted.Members[i].RevisionBefore);
    }
    private static async Task AdmissionCommitBoundary()
    {
        foreach(int scenario in new[]{0,1,2})
        {
            var setup=await RuntimeSetup(1);await using var f=setup.F;
            var reservation=await f.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
            var request=RuntimeRequest(reservation.Reservation!);var failure=new IOException("synthetic uncertain admission COMMIT");
            var store=new CoordinatorAdmissionStore(request){InvalidReceipt=scenario==1,Failure=scenario==2?failure:null};
            var coordinator=new LocalRaidSharedAdmissionCoordinator(f.Raids,f.Store,store,store,4);
            try
            {
                if(scenario==2)
                {
                    try{await coordinator.StartAsync(setup.P[0]);throw new InvalidOperationException("Uncertain commit was accepted");}
                    catch(IOException error){Check.True(ReferenceEquals(failure,error));}
                    Check.Equal(1,store.Commits);Check.Equal(1,store.Reads);
                    Check.Equal(LocalRaidSharedRuntimePhase.DebitPending,f.Raids.Snapshot.Runtimes.Values.Single().Phase);
                }
                else
                {
                    var result=await coordinator.StartAsync(setup.P[0]);
                    Check.Equal(scenario==0?LocalRaidSharedRuntimeStatus.Activated:LocalRaidSharedRuntimeStatus.Aborted,result.Result);
                    Check.Equal(scenario==0?1:0,store.Commits);Check.Equal(0,store.Reads);
                    if(scenario==1){Check.True(f.Raids.Snapshot.Runtimes.IsEmpty);Check.Equal(LocalRaidPhase.Recruiting,f.Raids.Snapshot.Raids.Values.Single().Phase);}
                }
            }
            finally
            {
                try{await coordinator.DisposeAsync();}
                catch(IOException error)when(scenario==2&&ReferenceEquals(failure,error)) { }
            }
        }
    }
    private static async Task<(Fixture F,LocalPlayerIdentity[] Players,LocalRaidSharedRunFence Fence)> CoordinatorDeadRoster(int count)
    {
        var setup=await RuntimeSetup(count);var f=setup.F;
        try
        {
            await RuntimeActivate(f,setup.P[0]);var current=await RuntimeLoad(f,await RuntimeEnter(f,setup.P[0]),3,1);
            for(int index=0;index<count;index++)
            {
                var player=setup.P[index];
                current=await f.Raids.SubmitRuntimeAsync(player,new LocalRaidSharedPlayerDeathInput(
                    RuntimeFence(current.Runtime!,current.Run!),index==0?(ushort)4:(ushort)2));
                Check.Equal(LocalRaidSharedRuntimeStatus.PlayerDied,current.Result);
                var account=player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var character=account.Selected! with
                {
                    Stats=new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),
                    Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}
                };
                account=account with {Selected=character,Characters=[character]};f.Store.Accounts[player.OwnerGuid]=account;
                await player.Session.SubmitAsync(new Seed(account,player.Session.Snapshot.Get<LocalChannelState>()!));
            }
            return(f,setup.P,RuntimeFence(current.Runtime!,current.Run!));
        }
        catch{await f.DisposeAsync();throw;}
    }
    // Storage-boundary substitute: block the accepted work's first asset read.
    // Planning, opaque commit proof and budget publication use production code.
    private sealed class CoordinatorRevivalAssets(LocalRaidRecruiting raids,Guid blockedOwner):ILocalAssetsStore
    {
        public readonly TaskCompletionSource<bool> Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Commits,Disposals;
        public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            if(expected.OwnerGuid==blockedOwner)
            {Entered.TrySetResult(true);await Release.Task.WaitAsync(token);}
            token.ThrowIfCancellationRequested();
            return new(expected.OwnerGuid,expected.Epoch,expected.Selected!.Id,expected.Selected.Revision,[]){Coin=3};
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var claim=raids.Snapshot.Runtimes.Values.SelectMany(runtime=>runtime.Runs.Values)
                .SelectMany(run=>run.RevivalBudget!.Claims.Values)
                .Single(claim=>claim.Identity.OwnerGuid==expected.OwnerGuid&&claim.Status==LocalRaidSharedRevivalClaimStatus.Pending);
            var plan=LocalRaidSharedRevivalRules.Plan(claim,expected,before);
            Check.Equal(plan.Character,character);Check.True(LocalItemRules.SameAssets(plan.Assets,next));
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new CoordinatorRevivalWrite(new RuntimePreparedRevival(plan),this));
        }
    }
    private sealed class CoordinatorRevivalWrite(RuntimePreparedRevival inner,CoordinatorRevivalAssets store):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
        public void Commit(){inner.Commit();Interlocked.Increment(ref store.Commits);}
        public void Dispose(){inner.Dispose();Interlocked.Increment(ref store.Disposals);}
    }
    private static async Task RevivalCapacityReleasesClaim()
    {
        var setup=await CoordinatorDeadRoster(2);await using var f=setup.F;
        var assets=new CoordinatorRevivalAssets(f.Raids,setup.Players[0].OwnerGuid);
        await using var coordinator=new LocalRaidSharedRevivalCoordinator(f.Raids,f.Store,assets,1);
        var first=coordinator.ReviveAsync(setup.Players[0],setup.Fence);
        try
        {
            await assets.Entered.Task.WaitAsync(CoordinatorRegressionTimeout);
            var refused=await coordinator.ReviveAsync(setup.Players[1],setup.Fence).WaitAsync(CoordinatorRegressionTimeout);
            Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,refused.Result);
            var held=(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!;
            Check.Equal(1,held.Pending);Check.Equal(0,held.Used);
            Check.True(held.Claims.Values.Single(claim=>claim.Identity==setup.Players[1]).Status==LocalRaidSharedRevivalClaimStatus.Aborted);
            assets.Release.TrySetResult(true);
            Check.Equal(LocalRaidSharedRuntimeStatus.Revived,(await first.WaitAsync(CoordinatorRegressionTimeout)).Result);
            var done=(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!;
            Check.Equal(0,done.Pending);Check.Equal(1,done.Used);Check.Equal(1,assets.Commits);
        }
        finally{assets.Release.TrySetResult(true);}
    }
    private static async Task RevivalCanceledCallerKeepsWork()
    {
        var setup=await CoordinatorDeadRoster(1);await using var f=setup.F;
        var assets=new CoordinatorRevivalAssets(f.Raids,setup.Players[0].OwnerGuid);
        await using var coordinator=new LocalRaidSharedRevivalCoordinator(f.Raids,f.Store,assets,1);
        using var caller=new CancellationTokenSource();
        var canceled=coordinator.ReviveAsync(setup.Players[0],setup.Fence,caller.Token);
        try
        {
            await assets.Entered.Task.WaitAsync(CoordinatorRegressionTimeout);caller.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(()=>canceled.WaitAsync(CoordinatorRegressionTimeout));
            Check.Equal(1,(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!.Pending);
            assets.Release.TrySetResult(true);
            var completed=await coordinator.ReviveAsync(setup.Players[0],setup.Fence).WaitAsync(CoordinatorRegressionTimeout);
            Check.True(completed.Result is LocalRaidSharedRuntimeStatus.Revived or LocalRaidSharedRuntimeStatus.RevivalReplay,
                $"Unexpected revival result {completed.Result}: {completed.Reason}");
            var budget=(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!;
            Check.Equal(0,budget.Pending);Check.Equal(1,budget.Used);Check.Equal(1,assets.Commits);
            Check.Equal(LocalRaidSharedRuntimeStatus.RevivalReplay,
                (await coordinator.ReviveAsync(setup.Players[0],setup.Fence).WaitAsync(CoordinatorRegressionTimeout)).Result);
            Check.Equal(1,assets.Commits);
        }
        finally{assets.Release.TrySetResult(true);}
    }
    private static async Task RevivalStopJoinsClaimCleanup()
    {
        var setup=await CoordinatorDeadRoster(1);await using var f=setup.F;
        var assets=new CoordinatorRevivalAssets(f.Raids,setup.Players[0].OwnerGuid);
        await using var coordinator=new LocalRaidSharedRevivalCoordinator(f.Raids,f.Store,assets,1);
        var accepted=coordinator.ReviveAsync(setup.Players[0],setup.Fence);
        try
        {
            await assets.Entered.Task.WaitAsync(CoordinatorRegressionTimeout);
            await coordinator.DisposeAsync().AsTask().WaitAsync(CoordinatorRegressionTimeout);
            Check.Equal(LocalRaidSharedRuntimeStatus.RevivalAborted,(await accepted.WaitAsync(CoordinatorRegressionTimeout)).Result);
            var budget=(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!;
            Check.Equal(0,budget.Pending);Check.Equal(0,budget.Used);Check.Equal(0,assets.Commits);
            Check.True(budget.Claims.Values.All(claim=>claim.Status==LocalRaidSharedRevivalClaimStatus.Aborted));
        }
        finally{assets.Release.TrySetResult(true);}
    }
    // Pause only the caller's continuations. The actual shared GameSession keeps
    // processing, so a Pending owner reply can remain in flight while the first
    // operation confirms and attempts to retire its coordinator work.
    private sealed class CoordinatorPumpContext:SynchronizationContext,IDisposable
    {
        private readonly Channel<(SendOrPostCallback Callback,object? State)> _posts=
            Channel.CreateUnbounded<(SendOrPostCallback,object?)>();
        private int _released;
        public override void Post(SendOrPostCallback callback,object? state)
        {
            if(Volatile.Read(ref _released)==0&&_posts.Writer.TryWrite((callback,state)))return;
            ThreadPool.QueueUserWorkItem(_=>callback(state));
        }
        public T Invoke<T>(Func<T> action)
        {
            var previous=Current;SetSynchronizationContext(this);
            try{return action();}finally{SetSynchronizationContext(previous);}
        }
        public async Task WaitForPostAsync()
            =>Check.True(await _posts.Reader.WaitToReadAsync().AsTask().WaitAsync(CoordinatorRegressionTimeout));
        public async Task RunUntilAsync(Func<bool> completed)
        {
            while(!completed())
            {
                var post=await _posts.Reader.ReadAsync().AsTask().WaitAsync(CoordinatorRegressionTimeout);
                Invoke(()=>{post.Callback(post.State);return true;});
            }
        }
        public static async Task DrainUntilAsync(Task completed,params CoordinatorPumpContext[] contexts)
        {
            while(!completed.IsCompleted)
            {
                bool progressed=false;
                foreach(var context in contexts)
                    if(context._posts.Reader.TryRead(out var post))
                    {context.Invoke(()=>{post.Callback(post.State);return true;});progressed=true;}
                if(!progressed)
                    await Task.WhenAny(contexts.Select(context=>(Task)context._posts.Reader.WaitToReadAsync().AsTask())
                        .Append(completed)).WaitAsync(CoordinatorRegressionTimeout);
            }
            await completed;
        }
        public void Dispose()
        {
            // A failing assertion must still let accepted work and StopAsync
            // drain. Further continuations resume on the ordinary thread pool.
            Interlocked.Exchange(ref _released,1);_posts.Writer.TryComplete();
            while(_posts.Reader.TryRead(out var post))ThreadPool.QueueUserWorkItem(_=>post.Callback(post.State));
        }
    }
    private static async Task RevivalReplayRegistration()
    {
        var setup=await CoordinatorDeadRoster(1);await using var f=setup.F;
        var assets=new CoordinatorRevivalAssets(f.Raids,setup.Players[0].OwnerGuid);
        await using var coordinator=new LocalRaidSharedRevivalCoordinator(f.Raids,f.Store,assets,1);
        using var originalContext=new CoordinatorPumpContext();using var replayContext=new CoordinatorPumpContext();
        try
        {
            var original=originalContext.Invoke(()=>coordinator.ReviveAsync(setup.Players[0],setup.Fence));
            await originalContext.RunUntilAsync(()=>assets.Entered.Task.IsCompleted);
            var owner=(GameSession)typeof(LocalRaidRecruiting).GetField("_owner",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.Raids)!;
            Task<LocalRaidSharedRuntimeOutcome> replay;
            await using(var paused=await owner.ReserveAsync())
                replay=replayContext.Invoke(()=>coordinator.ReviveAsync(setup.Players[0],setup.Fence));
            await replayContext.WaitForPostAsync();
            // The second call now holds the registration semaphore and has the
            // original Pending claim. Drive the first through Confirm + Dispose
            // while that reply's continuation remains deliberately paused.
            assets.Release.TrySetResult(true);
            await originalContext.RunUntilAsync(()=>Volatile.Read(ref assets.Disposals)!=0);
            Check.Equal(1,(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!.Used);
            await CoordinatorPumpContext.DrainUntilAsync(Task.WhenAll(original,replay),originalContext,replayContext);
            foreach(var result in new[]{await original,await replay})
                Check.True(result.Result is LocalRaidSharedRuntimeStatus.Revived or LocalRaidSharedRuntimeStatus.RevivalReplay,
                    $"Pending replay rebuilt work after confirmation: {result.Result}, {result.Reason}");
            var budget=(await f.Raids.ReadRuntimeAsync(setup.Players[0])).Run!.RevivalBudget!;
            Check.Equal(0,budget.Pending);Check.Equal(1,budget.Used);Check.Equal(1,assets.Commits);
        }
        finally{assets.Release.TrySetResult(true);}
    }
}

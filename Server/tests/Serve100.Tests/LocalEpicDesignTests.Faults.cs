using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEpicDesignTests
{
    private sealed class FaultStore(LocalAccountSnapshot account,LocalAssetsSnapshot assets,bool after):ILocalAssetsStore,ILocalEpicDesignStore
    {
        public LocalAssetsSnapshot Saved=assets;public int Commits,Disposals;public IOException Cause=new("Synthetic epic-design uncertain COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Saved);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicDesignAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEpicDesignPlan plan,CancellationToken token)
        {
            LocalEpicDesignRules.ValidatePlan(expected,before,plan);
            var next=plan.Assets with {Revision=before.Revision+1,AccountRevision=before.AccountRevision};
            var proposed=LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,next);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,proposed,next,after));
        }
        private sealed class Write(FaultStore store,LocalAccountSnapshot account,LocalAssetsSnapshot assets,bool after):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;private bool _disposed;
            public void Commit(){store.Commits++;if(after)store.Saved=assets;throw store.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;store.Disposals++;}
        }
    }
    private sealed class FaultOwner:ICommandExecutor
    {
        public Boot Initial=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("EpicBoot",Initial)):Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var dispatcher=new FaultOwner();await using var session=new GameSession(8,dispatcher);
            var(a,b,c)=Fixture();a=a with {OwnerGuid=session.Id};b=b with {Owner=session.Id};
            var store=new FaultStore(a,b,after);dispatcher.Initial=new(a,b);dispatcher.Executor=new LocalEpicDesignExecutor(store,store,c,new FoundationExecutor(),()=>Now);
            await session.SubmitAsync(new ObserveFrameCommand("EpicBoot"));
            Exception? observed=null;SessionResult? returned=null;try{returned=await session.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed),observed?.ToString()??"Synthetic commit was not reached: "+System.Text.Json.JsonSerializer.Serialize(returned?.Outcome));await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!session.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,session.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(b,session.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Commits);Check.Equal(1,store.Disposals);
            Check.Equal(after?101u:100u,store.Saved.Items.Single(x=>x.Slot==9).Template.TemplateId);
            Check.Equal(after?1u:2u,store.Saved.Items.Single(x=>x.Slot==65).Count);
        }
    }
}

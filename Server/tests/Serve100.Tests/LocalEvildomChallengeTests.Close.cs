using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static async Task PrepareDeadFollower(Fixture f,int member=1)
    {
        var p=f.Players[member];var before=f.Store.Accounts[p.Account.Account];var assets=before.Assets with {Coin=2};
        f.Store.Accounts[p.Account.Account]=before with {Assets=assets};await p.Publish(assets);
        if(member==1)await f.Enter();
        Check.True((await f.Send(member,new LocalDungeonLoadedCommand())).Accepted);
        Check.True((await f.Send(member,new LocalPlayerDeathCommand(12,24,p.Identity.Character))).Accepted);
        Check.Equal(0U,p.Account.Selected!.Gameplay.Progression.Hp);
    }
    private static async Task CloseRecovery()
    {
        foreach(string path in new[]{"explicit","timeout","leader-loss"})
        {
            await using var f=await Fixture.Create();await PrepareDeadFollower(f);var dead=f.Players[1];
            if(path=="explicit")Check.True((await f.Coordinator.CloseAsync(f.Players[2].Session.Id)).Accepted);
            else
            {
                if(path=="timeout")f.Clock.Advance(TimeSpan.FromSeconds(45));else f.Players[0].Session.Cancel();
                var driver=f.Players[path=="timeout"?0:1];
                var context=new RouteContext(driver.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                    {ChannelId=66,TrySendBatch=(_,guard)=>guard()};
                Check.True(await new LocalEvildomChallengeHost(f.World,f.Coordinator,f.Clock).TickAsync(context,CancellationToken.None));
            }
            Check.Equal(100U,dead.Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(100U,dead.Account.Selected.Gameplay.Progression.Mp);
            Check.Equal(100U,f.Store.Accounts[dead.Account.Account].Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(2L,f.Store.Accounts[dead.Account.Account].Assets.Coin);
            Check.Equal(LocalDungeonPhase.Idle,dead.Run.Phase);Check.True(f.Coordinator.ForSession(dead.Session.Id) is null);
        }
    }
    private static async Task CloseRecoveryFailures()
    {
        await using(var f=await Fixture.Create())
        {
            await PrepareDeadFollower(f);var dead=f.Players[1];var runtime=f.Coordinator.ForSession(dead.Session.Id);int commits=f.Store.Commits;
            f.Store.CommitError=new LocalEntryPersistenceException("CN close rollback",new IOException());
            Check.True(!(await f.Coordinator.CloseAsync(f.Players[2].Session.Id)).Accepted);
            Check.True(ReferenceEquals(runtime,f.Coordinator.ForSession(dead.Session.Id)));Check.Equal(0U,dead.Account.Selected!.Gameplay.Progression.Hp);
            Check.True(dead.Run.Death is not null);Check.Equal(commits,f.Store.Commits);f.Store.CommitError=null;
            Check.True((await f.Coordinator.CloseAsync(f.Players[2].Session.Id)).Accepted);Check.Equal(100U,dead.Account.Selected.Gameplay.Progression.Hp);
        }
        await using(var f=await Fixture.Create())
        {
            await PrepareDeadFollower(f);await PrepareDeadFollower(f,2);var stale=f.Players[1];var saved=f.Store.Accounts[stale.Account.Account];
            var replacementOwner=Guid.NewGuid();
            var replacement=saved with {Account=saved.Account with {OwnerGuid=replacementOwner,Epoch=saved.Account.Epoch+1},
                Assets=saved.Assets with {Owner=replacementOwner,Epoch=saved.Assets.Epoch+1}};
            f.Store.Accounts[stale.Account.Account]=replacement;
            Check.True((await f.Coordinator.CloseAsync(f.Players[3].Session.Id)).Accepted);
            Check.True(ReferenceEquals(replacement,f.Store.Accounts[stale.Account.Account]));
            Check.True(!stale.Session.Snapshot.Active);Check.Equal(100U,f.Players[2].Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(LocalDungeonPhase.Idle,f.Players[2].Run.Phase);Check.Equal(2L,f.Store.Accounts[f.Players[2].Account.Account].Assets.Coin);
        }
        await using(var f=await Fixture.Create())
        {
            await PrepareDeadFollower(f);var error=new IOException("CN close uncertain COMMIT");f.Store.CommitError=error;
            try{await f.Coordinator.CloseAsync(f.Players[2].Session.Id);throw new Exception("CN close swallowed the original uncertain COMMIT");}
            catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
            Check.True(f.Players.All(p=>!p.Session.Snapshot.Active));
        }
    }
}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static Task MemberCardScope()
    {
        for(byte slot=0;slot<4;slot++)
        {
            var manual=LocalDungeonSettlementPackets.ReadMemberCard(new byte[]{0,slot},slot);Check.Equal(slot,manual.Member);Check.True(!manual.Automatic&&!manual.Paid);
            var automatic=LocalDungeonSettlementPackets.ReadMemberCard(new byte[]{slot},slot);Check.Equal(slot,automatic.Member);Check.True(automatic.Automatic);
            Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadMemberCard(new byte[]{0,(byte)((slot+1)%4)},slot));
        }
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadCard(new byte[]{0,1}));
        Check.Equal((byte)0,LocalDungeonSettlementPackets.ReadCard(new byte[]{0,0}).Member);return Task.CompletedTask;
    }
    private static async Task FollowerResultExit()
    {
        await using var f=await Fixture.Create();await f.Enter();await f.Send(0,new LocalDungeonLoadedCommand());await f.Send(1,new LocalDungeonLoadedCommand());
        Check.True((await f.Send(0,new LocalDungeonReturnCommand())).Accepted);Check.Equal(LocalDungeonPhase.Idle,f.Players[0].Run.Phase);
        await f.Send(1,Report(f.Players[1].Run.ActorFirst,f.Players[1].Identity.Character));
        await f.Send(1,new LocalDungeonMoveCommand(1,0));await f.Send(1,new LocalDungeonLoadedCommand());
        var cleared=await f.Send(1,Report(LocalDungeonNavigation.ActorBase(f.Players[1].Run),f.Players[1].Identity.Character));Check.True(cleared.Accepted,cleared.Reason??"follower clear rejected");
        Check.True((await f.Send(1,new LocalDungeonPlayResultCommand(0,new byte[42].ToImmutableArray()))).Accepted);
        Check.True((await f.Send(1,new LocalDungeonFreeCardCommand(1,false,[0,1]))).Accepted);
        int writes=f.Store.Commits;var exited=await f.Send(1,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]));
        Check.True(exited.Accepted,exited.Reason??"actual completed follower could not exit");Check.Equal(writes,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle));await f.Enter();
        foreach(var p in f.Players)Check.Equal(3L,LocalItemRules.All(f.Store.Accounts[p.Account.Account].Assets).Where(i=>i.Template.TemplateId==490014021).Sum(i=>(long)i.Count));
    }
    private static async Task CompletedClock()
    {
        await using var f=await Fixture.Create();await f.Enter();foreach(int member in Enumerable.Range(0,4))await f.Send(member,new LocalDungeonLoadedCommand());
        await f.Send(1,new LocalPlayerDeathCommand(10,20,f.Players[1].Identity.Character));await f.Send(0,Report(f.Players[0].Run.ActorFirst,f.Players[0].Identity.Character));
        await f.Send(0,new LocalDungeonMoveCommand(1,0));await f.Send(0,new LocalDungeonLoadedCommand());
        Check.True((await f.Send(0,Report(LocalDungeonNavigation.ActorBase(f.Players[0].Run),f.Players[0].Identity.Character))).Accepted);
        var runtime=f.Coordinator.ForSession(f.Players[0].Session.Id);int writes=f.Store.Commits,reads=f.Store.Validations;f.Clock.Advance(TimeSpan.FromSeconds(10));
        var context=new RouteContext(f.Players[0].Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=66,TrySendBatch=(_,guard)=>guard()};var host=new LocalEvildomChallengeHost(f.World,f.Coordinator,f.Clock);
        for(int tick=0;tick<3;tick++)Check.True(await host.TickAsync(context,CancellationToken.None));
        Check.Equal(reads,f.Store.Validations);Check.Equal(writes,f.Store.Commits);Check.True(ReferenceEquals(runtime,f.Coordinator.ForSession(f.Players[0].Session.Id)));
        Check.True(f.Players[1].Run.DungeonCleared&&f.Players[1].Run.Death is not null);Check.Equal(0U,f.Players[1].Account.Selected!.Gameplay.Progression.Hp);
    }
    private static async Task RosterDrift()
    {
        foreach(string change in new[]{"settings","kick","queued-settings"})
        {
            await using var f=await Fixture.Create();await PrepareDeadFollower(f);await f.Send(0,new LocalDungeonLoadedCommand());
            Check.True((await f.Send(0,new LocalDungeonReturnCommand())).Accepted);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if(change=="queued-settings")
            {
                var owner=(GameSession)typeof(LocalPartyWorld).GetProperty("Owner",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(f.World)!;
                var barrier=await owner.ReserveAsync(deadline.Token);Task<LocalPartyChange> changed;Task<LocalEvildomChallengeResult> executing;
                try
                {
                    var current=f.World.For(f.Players[0].Identity)!;
                    changed=f.World.SetAsync(f.Players[0].Identity,current.Settings with {Difficulty=2},deadline.Token);
                    executing=f.Coordinator.ExecuteAsync(f.Players[2].Identity,new LocalDungeonLoadedCommand(),deadline.Token);
                    await Check.Eventually(()=>owner.QueuedCommands>=2);
                }
                finally{await barrier.DisposeAsync();}
                Check.True((await changed.WaitAsync(TimeSpan.FromSeconds(4))).Accepted);
                Check.True(!(await executing.WaitAsync(TimeSpan.FromSeconds(4))).Accepted);
            }
            else
            {
                if(change=="kick")
                {
                    Check.True((await f.World.KickAsync(f.Players[0].Identity,3)).Accepted);
                    var context=new RouteContext(f.Players[2].Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                        {ChannelId=66,TrySendBatch=(_,guard)=>guard()};
                    Check.True(await new LocalEvildomChallengeHost(f.World,f.Coordinator,f.Clock).TickAsync(context,deadline.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(4)));
                }
                else
                {
                    var current=f.World.For(f.Players[0].Identity)!;
                    Check.True((await f.World.SetAsync(f.Players[0].Identity,current.Settings with {Difficulty=2},deadline.Token)).Accepted);
                    var result=await f.Coordinator.ExecuteAsync(f.Players[2].Identity,new LocalDungeonLoadedCommand(),deadline.Token).WaitAsync(TimeSpan.FromSeconds(4));
                    Check.True(!result.Accepted);
                }
            }
            Check.True(f.Coordinator.ForSession(f.Players[1].Session.Id) is null);
            Check.Equal(100U,f.Players[1].Account.Selected!.Gameplay.Progression.Hp);Check.Equal(2L,f.Store.Accounts[f.Players[1].Account.Account].Assets.Coin);
            Check.True(f.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle));
        }
    }
}

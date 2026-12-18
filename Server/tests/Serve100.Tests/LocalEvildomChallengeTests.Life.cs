using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static async Task PersonalLife()
    {
        await using var f=await Fixture.Create();
        var subject=f.Players[0];var before=f.Store.Accounts[subject.Account.Account];
        var assets=before.Assets with {Coin=2};f.Store.Accounts[subject.Account.Account]=before with {Assets=assets};await subject.Publish(assets);
        await f.Enter();await f.Send(0,new LocalDungeonLoadedCommand());await f.Send(1,new LocalDungeonLoadedCommand());
        f.Store.CommitError=new LocalEntryPersistenceException("CN life rollback",new IOException());
        Check.True(!(await f.Send(0,new LocalPlayerDeathCommand(10,20,subject.Identity.Character))).Accepted);
        Check.True(subject.Run.Death is null);Check.Equal(100U,subject.Account.Selected!.Gameplay.Progression.Hp);f.Store.CommitError=null;
        var dead=await f.Send(0,new LocalPlayerDeathCommand(10,20,subject.Identity.Character));Check.True(dead.Accepted,dead.Reason??"CN death rejected");
        Check.Equal(0U,subject.Account.Selected!.Gameplay.Progression.Hp);Check.True(subject.Run.Death is not null);
        int writes=f.Store.Commits;Check.True((await f.Send(0,new LocalPlayerDeathCommand(10,20,subject.Identity.Character))).Accepted);Check.Equal(writes,f.Store.Commits);
        var killed=await f.Send(1,Report(f.Players[1].Run.ActorFirst,f.Players[1].Identity.Character));Check.True(killed.Accepted,killed.Reason??"living peer blocked by another death");
        Check.Equal(0U,subject.Account.Selected.Gameplay.Progression.Hp);Check.True(subject.Run.Death is not null);
        Check.True((await f.Send(0,new LocalCoinRevivalCommand(subject.Identity.Character))).Accepted);
        Check.Equal(100U,subject.Account.Selected.Gameplay.Progression.Hp);Check.Equal(1L,f.Store.Accounts[subject.Account.Account].Assets.Coin);
        writes=f.Store.Commits;Check.True((await f.Send(0,new LocalCoinRevivalCommand(subject.Identity.Character))).Accepted);Check.Equal(writes,f.Store.Commits);
        Check.True((await f.Send(0,new LocalPlayerDeathCommand(10,20,subject.Identity.Character))).Accepted);
        f.Clock.Advance(TimeSpan.FromSeconds(10));var frames=new List<WirePacket>();
        var context=new RouteContext(subject.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=66,TrySendBatch=(batch,guard)=>{if(guard())frames.AddRange(batch.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));return true;}};
        Check.True(await new LocalEvildomChallengeHost(f.World,f.Coordinator,f.Clock).TickAsync(context,CancellationToken.None));
        Check.True(frames.All(p=>p.Opcode!=24));
        Check.Equal(LocalDungeonPhase.Ready,subject.Run.Phase);Check.Equal(0U,subject.Account.Selected.Gameplay.Progression.Hp);
        Check.True(!(await f.Send(0,new LocalCoinRevivalCommand(subject.Identity.Character))).Accepted);
        Check.True(!(await f.Send(0,new LocalDungeonReturnCommand())).Accepted);
        Check.Equal(LocalDungeonPhase.Ready,f.Players[1].Run.Phase);
        Check.True((await f.Send(1,new LocalDungeonMoveCommand(1,0))).Accepted);await f.Send(1,new LocalDungeonLoadedCommand());
        var clear=await f.Send(1,Report(LocalDungeonNavigation.ActorBase(f.Players[1].Run),f.Players[1].Identity.Character));Check.True(clear.Accepted,clear.Reason??"expired recipient changed peer combat");
        Check.Equal(LocalDungeonPhase.Ready,subject.Run.Phase);Check.Equal(3L,LocalItemRules.All(f.Store.Accounts[subject.Account.Account].Assets).Where(i=>i.Template.TemplateId==490014021).Sum(i=>(long)i.Count));
        await using var wipe=await Fixture.Create();await wipe.Enter();
        for(int i=0;i<4;i++)await wipe.Send(i,new LocalDungeonLoadedCommand());
        for(int i=0;i<3;i++)Check.True((await wipe.Send(i,new LocalPlayerDeathCommand(1,2,wipe.Players[i].Identity.Character))).Accepted);
        wipe.Clock.Advance(TimeSpan.FromSeconds(10));var first=wipe.Players[0].Run;
        Check.True((await wipe.Send(3,new LocalPlayerDeathCommand(1,2,wipe.Players[3].Identity.Character))).Accepted);
        await wipe.Send(0,new LocalDeathExpiryCommand(first.RunId,first.DeathCycle));
        Check.True(wipe.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Ready));
        wipe.Clock.Advance(TimeSpan.FromSeconds(10));
        frames.Clear();
        Check.True(await new LocalEvildomChallengeHost(wipe.World,wipe.Coordinator,wipe.Clock)
            .TickAsync(context with {Session=wipe.Players[0].Session},CancellationToken.None));
        Check.True(frames.Any(p=>p.Opcode==37)&&frames.Count(p=>p.Opcode==24)==1);
        Check.True(wipe.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle&&p.Account.Selected!.Gameplay.Progression.Hp==100));
        await using var retreat=await Fixture.Create();await retreat.Enter();await retreat.Send(0,new LocalDungeonLoadedCommand());await retreat.Send(1,new LocalDungeonLoadedCommand());
        Check.True((await retreat.Send(1,new LocalPlayerDeathCommand(1,2,retreat.Players[1].Identity.Character))).Accepted);
        Check.True(!(await retreat.Send(1,new LocalDungeonMoveCommand(1,0))).Accepted);
        Check.True((await retreat.Send(0,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]))).Accepted);
        Check.True(retreat.Players.All(p=>p.Run.Phase==LocalDungeonPhase.Idle&&p.Account.Selected!.Gameplay.Progression.Hp==100));
    }
}

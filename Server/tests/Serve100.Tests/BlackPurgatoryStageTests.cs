using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BlackPurgatoryEntryTests
{
    private static async Task RepeatedDeathStatistics()
    {
        await using var f=await RuntimeFixture.Create(1,6);
        var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId));
        await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonLoadedCommand());
        var run=f.Coordinator.For(f.Base.Leader)!.Run;
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Base.Leader.Character);body[30]=1;
        var first=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonDeathCommand(actor,f.Base.Leader.Character,body.ToImmutableArray()));
        Check.True(first.Accepted,first.Reason??"first kill rejected");
        var saved=f.Base.Store.Accounts[f.Base.Players[0].Account.Account];int commits=f.Store.Commits;
        foreach(byte statistic in new byte[]{1,2})
        {
            body[18]=statistic;body[53]=statistic;
            var replay=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonDeathCommand(actor,f.Base.Leader.Character,body.ToImmutableArray()));
            Check.True(replay.Accepted,replay.Reason??"native statistics replay rejected");
            var outcome=(LocalDungeonCombatOutcome)replay.Members.Single().Outcome;
            Check.Equal(LocalDungeonCombatStatus.Replay,outcome.Result);Check.True(outcome.Drops.IsEmpty);
            Check.Equal(commits,f.Store.Commits);Check.Equal(saved,f.Base.Store.Accounts[f.Base.Players[0].Account.Account]);
            Check.Equal(first.State!.Stage,replay.State!.Stage);
        }
        body[4]=99;
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalDungeonDeathCommand(actor,99,body.ToImmutableArray()))).Accepted);
        Check.Equal(commits,f.Store.Commits);
    }
    private static async Task StageMembers()
    {
        await using var f=await RuntimeFixture.Create(4,0);
        var armed=await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryStartCommand());
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        Check.True((await f.Coordinator.ExecuteAsync(f.Base.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId))).Accepted);
        foreach(var player in f.Base.Players)Check.True((await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        int writes=f.Store.Commits;var before=f.Coordinator.For(f.Base.Leader)!;
        var scenes=f.Base.Players.Select(player=>player.Session.Snapshot.Get<LocalDungeonState>()).ToArray();
        foreach(byte state in new byte[]{0,1})
        {
            var result=await f.Coordinator.ExecuteAsync(f.Base.Players[1].Identity,new LocalDungeonSceneControlCommand(state,1));
            Check.True(result.Accepted,result.Reason??"Actual follower scene report rejected");Check.Equal(4,result.Members.Length);
            foreach(var member in result.Members)
            {
                var outcome=(LocalDungeonOutcome)member.Outcome;Check.Equal(LocalDungeonStatus.SceneControl,outcome.Result);
                Check.Equal(state,outcome.SceneControlState);Check.Equal((byte)1,outcome.SceneControlKind);
                Check.Equal(member.Identity.Character,outcome.Account.Selected!.Id);
            }
        }
        Check.Equal(writes,f.Store.Commits);Check.Equal(before,f.Coordinator.For(f.Base.Leader));
        Check.True(scenes.SequenceEqual(f.Base.Players.Select(player=>player.Session.Snapshot.Get<LocalDungeonState>())));
    }
    private static Task StageCounts()=>StageClient(async(f,client)=>
    {
        var before=f.Coordinator.For(f.Base.Leader)!;int writes=f.Store.Commits;
        await LocalEntryTests.Send(client,707,new PacketWriter().U32(100000610).Bytes(),251);
        Check.Bytes([0,0,0],(await BlackExileHostTests.Until(client,1,707)).Body);
        await LocalEntryTests.Send(client,37,new byte[8],252);
        Check.Bytes([1],(await BlackExileHostTests.Until(client,1,37)).Body);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal(writes,f.Store.Commits);Check.Equal(before.Run.RunId,f.Coordinator.For(f.Base.Leader)!.Run.RunId);
        Check.True(f.Base.Players[0].Session.Snapshot.Active);
    });
    private static Task StageCinematic()=>StageClient(async(f,client)=>
    {
        var before=f.Coordinator.For(f.Base.Leader)!;int writes=f.Store.Commits;
        foreach(byte state in new byte[]{0,1})
        {
            await LocalEntryTests.Send(client,191,[state,1],(ushort)(309+state));
            await LocalEntryTests.Send(client,37,new byte[8],(ushort)(409+state));
            var projected=await BlackExileHostTests.CollectUntil(client,1,37);await BlackExileHostTests.Until(client,0,2002);
            Check.True(projected.Any(packet=>packet.Class==0&&packet.Opcode==170),"Native Black Purgatory kind1 requires its actor scene notification");
            Check.Bytes([(byte)f.Base.Leader.Character,(byte)(f.Base.Leader.Character>>8),state,1],projected.Single(packet=>packet.Opcode==170).Body);
            Check.True(!projected.Any(packet=>packet.Opcode==488||packet.Class==1&&packet.Opcode==191));
        }
        foreach(byte[] invalid in new byte[][]{[2,1],[0,2]})
        {
            await LocalEntryTests.Send(client,191,invalid,311);
            await LocalEntryTests.Send(client,37,new byte[8],411);
            var rejected=await BlackExileHostTests.CollectUntil(client,1,37);await BlackExileHostTests.Until(client,0,2002);
            Check.True(rejected.Any(packet=>packet.Opcode==488)&&!rejected.Any(packet=>packet.Opcode==170));
        }
        Check.Equal(writes,f.Store.Commits);var after=f.Coordinator.For(f.Base.Leader)!;
        Check.Equal(before.Run.RunId,after.Run.RunId);Check.Equal(before.Run.Room,after.Run.Room);
        Check.Equal(before.Stage,after.Stage);Check.True(before.Run.DeadActors.SetEquals(after.Run.DeadActors));
        await LocalEntryTests.Send(client,37,new byte[8],314);Check.Bytes([1],(await BlackExileHostTests.Until(client,1,37)).Body);
        await BlackExileHostTests.Until(client,0,2002);
    });
    private static Task MovieClaimProjection()=>StageClient(async(f,client)=>
    {
        var run=f.Coordinator.For(f.Base.Leader)!.Run;
        byte[] death=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(death,LocalDungeonNavigation.ActorBase(run));
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Base.Leader.Character);death[30]=1;
        await LocalEntryTests.Send(client,39,death,6);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal(LocalBlackPurgatoryPhase.Cleared,f.Coordinator.For(f.Base.Leader)!.Phase);
        int commits=f.Store.Commits;
        foreach(ushort sequence in new ushort[]{7,8})
        {
            await LocalEntryTests.Send(client,1645,[1],sequence);
            var packets=await BlackExileHostTests.CollectUntil(client,0,1661);
            var assets=f.Base.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var bag=LocalAssetsModule.BagPacket(assets);
            Check.Equal(1,packets.Count(p=>p.Class==0&&p.Opcode==13&&p.Body.SequenceEqual(bag)));
            Check.Equal(1,packets.Count(p=>p.Class==0&&p.Opcode==53));
            Check.True(assets.Receipts.ContainsKey(LocalBlackExileRewardRules.ClaimKey(f.Coordinator.For(f.Base.Leader)!.ChallengeId)));
            Check.Equal(commits+1,f.Store.Commits);
        }
    });

    private static async Task StageClient(Func<RuntimeFixture,Socket,Task> action)
    {
        await using var f=await RuntimeFixture.Create(1,2,stageClient:true);
        await BlackExileHostTests.WirePlayer(f.Base.Players[0],f.Base.Store);
        var exileCatalog=ExileResourceTests.Catalog();
        var exile=new LocalExileCoordinator(f.Base.World,f.Base.Store,f.Base.Store,new ExileCoordinatorTests.AtomicStore(f.Base.Store),
            exileCatalog,_=>throw new NotSupportedException());
        var module=new LocalBlackExileModule(f.Base.World,exile,f.Coordinator,exileCatalog,f.Catalog,new BlackExileHostTests.Quests(),f.Base.Store,f.Base.Clock);
        var sink=new MemorySink();await using var server=BlackExileHostTests.Server(73,f.Base.Players[0].Session,f.Base.World,module,sink);
        await server.StartAsync();using var client=await BlackExileHostTests.Connect(server.GameChannelPort(73));
        await LocalEntryTests.Send(client,1851,[],1);await BlackExileHostTests.Until(client,0,2002);
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));await module.TickAsync(server.OnlineGameContexts().Single(),CancellationToken.None);
        await BlackExileHostTests.Until(client,0,2002);
        await LocalEntryTests.Send(client,37,new byte[8],2);await BlackExileHostTests.Until(client,0,2002);
        var run=f.Coordinator.For(f.Base.Leader)!.Run;ushort actor=LocalDungeonNavigation.ActorBase(run);
        Check.Equal((byte)3,run.Room!.Monsters[0].Type);
        byte[] death=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Base.Leader.Character);death[30]=1;
        await LocalEntryTests.Send(client,39,death,3);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal(1,f.Coordinator.For(f.Base.Leader)!.Stage);
        byte[] move=new byte[64];move[0]=1;
        await LocalEntryTests.Send(client,45,move,4);await BlackExileHostTests.Until(client,0,2002);
        await LocalEntryTests.Send(client,37,new byte[8],5);await BlackExileHostTests.Until(client,0,2002);
        Check.Equal((byte)1,f.Coordinator.For(f.Base.Leader)!.Run.Room!.X);
        await action(f,client);Check.Equal(0,sink.Count("ConnectionFailure"));await server.StopAsync();
    }
    private sealed class StageItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class ClosedStageCommerce:ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException("No stage merchant");
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No cash merchant");
        public uint SalePrice(uint template)=>throw new InvalidDataException("No sale");
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>ImmutableDictionary<uint,uint>.Empty;
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException("No stage merchant");
    }
}

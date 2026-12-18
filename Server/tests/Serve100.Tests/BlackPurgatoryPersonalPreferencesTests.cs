using System.Buffers.Binary;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BlackPurgatoryEntryTests
{
    private static async Task SharedPreference(int count,ushort mode)
    {
        await using var f=await RuntimeFixture.Create(count,mode,stageClient:true);
        var leader=f.Base.Leader;var member=f.Base.Players[^1];
        async Task Load()
        {
            foreach(var player in f.Base.Players)
                Check.True((await f.Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        }
        LocalDungeonDeathCommand Death()
        {
            ushort actor=LocalDungeonNavigation.ActorBase(f.Coordinator.For(leader)!.Run);
            byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),leader.Character);body[30]=1;
            return new(actor,leader.Character,[..body]);
        }
        async Task CheckPreferences()
        {
            foreach(var player in f.Base.Players)
            {
                var saved=await f.Base.Store.ReadLocalEntryAsync(player.Session.Id,player.Account.Epoch,default);
                ushort[] expected=player==member?[3158]:[];
                Check.True((saved.Selected!.Gameplay.QuestNotifications??[]).SequenceEqual(expected));
                Check.True((player.Account.Selected!.Gameplay.QuestNotifications??[]).SequenceEqual(expected));
            }
        }

        var start=await f.Coordinator.ExecuteAsync(leader,new LocalBlackPurgatoryStartCommand());
        Check.True(start.Accepted);
        var selector=member.Session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Selecting,selector.Phase);
        Check.True((await member.Session.SubmitAsync(new LocalQuestNotificationsCommand([3157]))).Outcome
            is LocalGameplayOutcome {Result:LocalGameplayStatus.ClientPreferenceSaved});
        var savedAtSelection=await f.Base.Store.ReadLocalEntryAsync(member.Session.Id,member.Account.Epoch,default);
        Check.True((savedAtSelection.Selected!.Gameplay.QuestNotifications??[]).SequenceEqual(new ushort[]{3157}));
        Check.True(ReferenceEquals(selector,member.Session.Snapshot.Get<LocalDungeonState>()));
        f.Base.Clock.Advance(TimeSpan.FromSeconds(5));
        Check.True((await f.Coordinator.ExecuteAsync(leader,new LocalBlackPurgatoryClockCommand(start.State!.ChallengeId))).Accepted);
        await Load();
        var scene=f.Coordinator.For(leader)!.Run;
        Check.Equal(mode==6?100002663U:100000521U,scene.Definition!.Id);
        var peers=f.Base.Players.Where(p=>p!=member).Select(p=>(Player:p,Modules:p.Session.Snapshot.Modules!)).ToArray();
        int writes=f.Store.Commits;long revision=member.Account.Selected!.Revision;
        using var entry=new LocalEntryModule(f.Base.Store,[],()=>0);
        var routes=LocalFateModule.Routes(entry.Routes(),new StageFateCatalog());
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){{73,0}}};
        var sink=new MemorySink();
        await using var server=new TcpServer(options,new RouteRegistry(routes),sink,NullLogger.Instance,()=>member.Session,nativeChannelInformation:true);
        await server.StartAsync();using var client=await BlackExileHostTests.Connect(server.GameChannelPort(73));
        // C498 has no ACK. The following C18 response is a barrier on the same socket.
        for(ushort seq=1;seq<=2;seq++)
        {
            await LocalEntryTests.Send(client,498,[1,0x56,0x0C,0,0],seq);
            await LocalEntryTests.Send(client,18,Convert.FromHexString("040000001000200000"),(ushort)(seq+2));
            Check.Bytes(Convert.FromHexString("0000000400000008001800"),
                (await LocalEntryTests.ReadExpected(client,1,18,(ushort)(seq+2))).Body);
            Check.Equal(revision+1,member.Account.Selected!.Revision);
            await CheckPreferences();
        }

        foreach(var command in new SessionCommand[]{new LocalDungeonMoveCommand(1,0),Death(),new LocalDungeonCinematicClearCommand(),new LocalDungeonFreeCardCommand()})
        {
            var refused=await member.Session.SubmitAsync(command);
            Check.Equal("Rejected",refused.Outcome!.Status);Check.True(refused.Outcome.StateChanges.IsEmpty);
        }
        Check.Equal(writes,f.Store.Commits);Check.Equal(0,f.Rewards.Draws);
        Check.Equal(scene,f.Coordinator.For(leader)!.Run);Check.Equal(revision+1,member.Account.Selected!.Revision);
        foreach(var peer in peers)Check.True(peer.Modules.SequenceEqual(peer.Player.Session.Snapshot.Modules!));

        Check.True((await f.Coordinator.ExecuteAsync(leader,Death())).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(leader,new LocalDungeonMoveCommand(1,0))).Accepted);
        await Load();await CheckPreferences();
        Check.Equal(LocalBlackPurgatoryPhase.Cleared,(await f.Coordinator.ExecuteAsync(leader,Death())).State!.Phase);
        int beforeClaim=f.Store.Commits;
        await Check.ThrowsAsync<LocalSharedDungeonCommandRejectedException>(()=>member.Session.SubmitAsync(new LocalOculusMovieCompletedCommand()));
        Check.Equal(beforeClaim,f.Store.Commits);Check.Equal(0,f.Rewards.Draws);
        Check.Equal(LocalBlackPurgatoryPhase.Cleared,f.Coordinator.For(leader)!.Phase);
        Check.Equal("RewardGranted",(await f.Coordinator.ExecuteAsync(leader,new LocalOculusMovieCompletedCommand())).Status);
        Check.Equal(count,f.Rewards.Draws);await CheckPreferences();
        foreach(var player in f.Base.Players)
        {
            var assets=f.Base.Store.Accounts[player.Account.Account].Assets;
            Check.True(assets.Receipts.ContainsKey(LocalBlackExileRewardRules.ClaimKey(start.State.ChallengeId)));
        }
    }

    // The personal owner and the party coordinator read the same synthetic member records.
    // Keep this adapter restricted to the preference transaction so shared-plan tests still catch solo writes.
    private sealed class PreferenceStore(LocalPartyDungeonCoordinatorTests.MemoryStore source):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>source.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Expected a personal gameplay change");
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            Check.True(LocalItemRules.SameAssets(await ReadAssetsAsync(expected,token),before));
            Check.True(LocalItemRules.SameAssets(before,next));
            var assets=next with {Revision=checked(before.Revision+1)};
            var account=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,assets);
            return new Write(source,expected,account,assets);
        }

        private sealed class Write(LocalPartyDungeonCoordinatorTests.MemoryStore source,LocalAccountSnapshot expected,
            LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;
            public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit()
            {
                Check.True(LocalAssetsRules.SameAccountFacts(expected,source.Accounts[expected.Account].Account));
                source.Accounts[expected.Account]=new(account,assets);
            }
            public void Dispose(){}
        }
    }
}

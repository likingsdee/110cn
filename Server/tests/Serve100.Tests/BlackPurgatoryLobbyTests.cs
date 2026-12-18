using Serve100.Game;
using Serve100.Protocol;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class BlackPurgatoryEntryTests
{
    internal static async Task DepartureRoom(bool active,ILocalTownRoutes? routes=null,bool automatic=false)
    {
        await using var f=await RuntimeFixture.Create(4,0);
        var party=f.Base;var leaving=party.Players[^1];var identity=leaving.Identity;
        if(active||automatic)foreach(var player in party.Players)await BlackExileHostTests.WirePlayer(player,party.Store);
        LocalTownRecovery? pending=null;LocalDungeonState? newer=null;
        if(active)
        {
            var start=await f.Coordinator.ExecuteAsync(party.Leader,new LocalBlackPurgatoryStartCommand());
            party.Clock.Advance(TimeSpan.FromSeconds(5));
            Check.True((await f.Coordinator.ExecuteAsync(party.Leader,new LocalBlackPurgatoryClockCommand(start.State!.ChallengeId))).Accepted);
            var original=party.Players[2].Session.Snapshot.Get<LocalDungeonState>()!;
            var nextRun=Guid.NewGuid();var generation=Guid.NewGuid();
            newer=original with {RunId=nextRun,SharedPartyGeneration=generation,
                BlackPurgatoryEntry=original.BlackPurgatoryEntry! with {ChallengeId=Guid.NewGuid(),SceneRunId=nextRun,PartyGeneration=generation}};
            Check.True(newer.BlackPurgatoryEntry!.Matches(newer));
            var failed=await f.Coordinator.ExecuteAsync(party.Leader,new LocalBlackPurgatoryFailCommand());
            Check.True(failed.Accepted);
            pending=party.Players[1].Session.Snapshot.Get<LocalTownRecovery>();
            Check.True(pending?.Current(party.Players[1].Account)==true);
            foreach(var player in party.Players.Where(p=>p!=party.Players[1]))await player.Publish(LocalTownRecovery.Empty);
        }
        var leave=automatic?await party.World.KickAsync(party.Leader,party.World.For(identity)!.Members.Single(m=>m.Identity==identity).Slot)
            :await party.World.LeaveAsync(identity);
        Check.True(leave.Accepted&&party.World.For(identity) is null);
        var recruit=new LocalTownPoint(85,1,680,130,5);
        var waiting=new LocalTownPoint(85,2,350,220,5);
        if(active||automatic)
        {
            var exileCatalog=ExileResourceTests.Catalog();
            var exile=new LocalExileCoordinator(party.World,party.Store,party.Store,new ExileCoordinatorTests.AtomicStore(party.Store),
                exileCatalog,_=>throw new NotSupportedException());
            var host=new LocalBlackExileModule(party.World,exile,f.Coordinator,exileCatalog,f.Catalog,new BlackExileHostTests.Quests(),party.Store,party.Clock);
            var frames=new List<(Guid Session,WirePacket Frame)>();
            RouteContext[] peers=[];
            peers=party.Players.Select(p=>new RouteContext(p.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                {ChannelId=73,OnlinePeers=()=>peers,TrySendBatch=(batch,current)=>
                {
                    if(!current())return false;
                    frames.AddRange(batch.Select(b=>(p.Session.Id,PacketCodec.Decode(b,TransportKind.Game,PacketDirection.ServerToClient))));
                    return true;
                }}).ToArray();
            if(newer is not null)await party.Players[2].Publish(newer);
            int beforeClose=f.Store.Commits;
            await host.PartyChangedAsync(leave,peers[0],default);
            Check.Equal(beforeClose,f.Store.Commits);
            if(active)
            {
                Check.True(ReferenceEquals(newer,party.Players[2].Session.Snapshot.Get<LocalDungeonState>()));
                Check.True(frames.All(e=>e.Session!=party.Players[2].Session.Id));
                Check.True(ReferenceEquals(pending,party.Players[1].Session.Snapshot.Get<LocalTownRecovery>()));
                foreach(var player in party.Players.Where(p=>p!=party.Players[1]))
                    Check.True(player.Session.Snapshot.Get<LocalTownRecovery>()?.Current(player.Account)!=true);
            }
            Check.Equal(recruit,leaving.Session.Snapshot.Get<LocalChannelState>()!.Position);
            var area=frames.Single(e=>e.Session==identity.Session.Id&&e.Frame.Opcode==23).Frame;
            Check.Bytes(LocalEntryPackets.Area(identity.Character,85,1,680,130,5,0),area.Body);
            if(automatic)Check.True(frames.All(e=>e.Session==identity.Session.Id)&&frames.Count==2);
            frames.Clear();await host.PartyChangedAsync(leave,peers[0],default);Check.Equal(0,frames.Count);
        }
        foreach(var other in party.Players.SkipLast(1))
            Check.Equal(waiting,other.Session.Snapshot.Get<LocalChannelState>()!.Position);

        var lobby=new LocalRaidLobbyExecutor(party.Store,party.World,routes??new LobbyWithoutRoad(),
            ExileResourceTests.Catalog(),f.Catalog,new FoundationExecutor());
        var frame=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString("5500000001A8028200055500000002000000000000"));
        var move=new LocalTownChangeCommand(frame.Town,frame.Area,frame.X,frame.Y,frame.Direction,frame.PreviousTown,frame.PreviousArea);
        var saved=party.Store.Accounts[identity.Account];var writes=party.Store.Commits;
        async Task<LocalEntryOutcome> Move(LocalTownChangeCommand command)
        {
            var effect=await lobby.ExecuteAsync(command,new(leaving.Session.Id,leaving.Session.Snapshot),default);
            return (LocalEntryOutcome)effect.Outcome!;
        }
        var wrong=await Move(move with {PreviousTown=93});
        Check.True(wrong.Channel is null);
        if(routes is null)
        {
            var unplaced=await Move(move with {X=700,Y=199});
            Check.True(unplaced.Channel is null&&unplaced.Status!=LocalEntryStatus.SpecialLobbyAreaChanged);
        }
        var arrival=await Move(move);Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,arrival.Status);
        Check.Equal(recruit,arrival.Channel!.Position);await leaving.Publish(arrival.Channel);
        var replay=await Move(move);Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,replay.Status);
        Check.Equal(arrival.Channel,replay.Channel);
        var enter=await Move(move with {Area=2,PreviousArea=1,X=350,Y=220});
        Check.True(enter.Channel is null&&enter.Status!=LocalEntryStatus.SpecialLobbyAreaChanged);
        Check.Equal(saved,party.Store.Accounts[identity.Account]);Check.Equal(writes,party.Store.Commits);
    }
    private static async Task SoloLobbyRecovery()
    {
        await using var f=await RuntimeFixture.Create(1,6);
        var party=f.Base;var player=party.Players[0];
        var start=await f.Coordinator.ExecuteAsync(party.Leader,new LocalBlackPurgatoryStartCommand());
        party.Clock.Advance(TimeSpan.FromSeconds(5));
        Check.True((await f.Coordinator.ExecuteAsync(party.Leader,new LocalBlackPurgatoryClockCommand(start.State!.ChallengeId))).Accepted);
        var run=player.Session.Snapshot.Get<LocalDungeonState>()!;int writes=f.Store.Commits;
        Check.True((await f.Coordinator.CloseAsync(player.Session.Id)).Accepted);
        var recovery=player.Session.Snapshot.Get<LocalTownRecovery>();
        Check.True(recovery?.Current(player.Account)==true&&recovery.RunId==run.RunId);
        Check.Equal(writes+1,f.Store.Commits);
        Check.True((await f.Coordinator.CloseAsync(player.Session.Id)).Accepted);
        Check.Equal(writes+1,f.Store.Commits);
    }

    private sealed class LobbyWithoutRoad:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==85&&area is 1 or 2;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private sealed class PersonalPillarDrops:ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>LocalWisdomRules.PhaseRewards(run.Definition!.WisdomReward!,run.Definition.Difficulty,monster.HellPhase);
    }

    private static async Task PartyAdmissionFeedback()
    {
        var setup=await LocalPartyDungeonCoordinatorTests.CreateWisdomParty();
        await using var party=setup.Party;
        var leader=party.Leader;
        var follower=party.Players[1];
        var source=party.Store.Accounts[follower.Account.Account];
        var empty=source.Assets with {Items=[]};
        party.Store.Accounts[follower.Account.Account]=source with {Assets=empty};
        await follower.Publish(empty);
        Check.True((await setup.Coordinator.ExecuteAsync(leader,new LocalDungeonSelectCommand(0))).Accepted);
        await using var host=new LocalPartyDungeonHost(party.World,setup.Coordinator);
        var packets=party.Players.ToDictionary(p=>p.Session.Id,_=>new List<WirePacket>());
        RouteContext[] peers=[];
        peers=party.Players.Select(p=>new RouteContext(p.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=p.Identity.Channel,OnlinePeers=()=>peers,TrySendBatch=(frames,current)=>
            {
                Check.True(current());
                packets[p.Session.Id].AddRange(frames.Select(frame=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient)));
                return true;
            }}).ToArray();
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,16,18,Convert.FromHexString("97E1F5050100000100FFFF00000000000000000000"));
        var result=await host.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),peers[0],default);
        Check.Equal("LocalPartyDungeonRejected",result!.Outcome);
        Check.True(packets[leader.Session.Id].Select(p=>(int)p.Opcode).SequenceEqual(new[]{16,488}));
        Check.True(packets[follower.Session.Id].Select(p=>(int)p.Opcode).SequenceEqual(new[]{488}));
        Check.Equal((ushort)18,packets[leader.Session.Id][0].Sequence);
        Check.Equal(0,party.Store.Commits);
    }

    private static async Task PartyPillar()
    {
        var quests=new LocalGuildPartyDungeonTests.Quests();
        LocalPartyDungeonCoordinatorTests.Fixture fixture=null!;
        ICommandExecutor Plan(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
        {
            var entry=new LocalDungeonExecutor(fixture.Store,new LocalPartyDungeonCoordinatorTests.PartyWisdomTowns(),
                new LocalPartyDungeonCoordinatorTests.PartyWisdomCatalog(),new FoundationExecutor(),assets,quests,true);
            var combat=new LocalDungeonCombatExecutor(assets,quests,new LocalGuildPartyDungeonTests.Progression(),
                new LocalGuildPartyDungeonTests.Experience(),entry,true,new PersonalPillarDrops());
            return new LocalDungeonSettlementExecutor(fixture.Store,assets,new LocalRevivalExecutor(assets,new LocalDungeonPickupExecutor(assets,combat)));
        }
        var setup=await LocalPartyDungeonCoordinatorTests.CreateWisdomParty(2,Plan);
        await using var party=fixture=setup.Party;
        var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
        foreach(var player in party.Players)
            await player.Change(character=>character with {Stats=stats},party.Store);
        var coordinator=setup.Coordinator;
        async Task<LocalPartyDungeonResult> Execute(LocalPartyIdentity member,SessionCommand command)
        {
            var result=await coordinator.ExecuteAsync(member,command);
            Check.True(result.Accepted,result.Reason??result.Status);
            return result;
        }
        var leader=party.Leader;
        var follower=party.Players[1].Identity;
        var payer=party.Players[0];
        var before=party.Store.Accounts[payer.Account.Account];
        var funded=before.Assets with {Items=[before.Assets.Items.Single() with {Count=36}],Coin=1};
        party.Store.Accounts[payer.Account.Account]=before with {Assets=funded};
        await payer.Publish(funded);
        await Execute(leader,new LocalDungeonSelectCommand(0));
        await Execute(leader,new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0){Difficulty=1});
        var plans=party.Players.Select(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Definition!.WisdomReward!).ToArray();
        Check.True(!LocalWisdomRules.Same(plans[0],plans[1]));
        await Execute(leader,new LocalDungeonLoadedCommand());
        Check.True(!(await coordinator.ExecuteAsync(leader,new LocalDungeonMoveCommand(1,0))).Accepted);
        await Execute(follower,new LocalDungeonLoadedCommand());
        Check.True(!(await coordinator.ExecuteAsync(follower,new LocalDungeonMoveCommand(1,0))).Accepted);
        await Execute(leader,new LocalDungeonMoveCommand(1,0));
        await Execute(follower,new LocalDungeonLoadedCommand());
        ushort loadingActor=LocalDungeonNavigation.ActorBase(coordinator.For(leader)!.Run);
        Check.True(!(await coordinator.ExecuteAsync(follower,LocalGuildPartyDungeonTests.Death(loadingActor,follower.Character))).Accepted);
        await Execute(leader,new LocalDungeonLoadedCommand());
        var run=coordinator.For(leader)!.Run;
        Check.True(!(await coordinator.ExecuteAsync(leader,new LocalDungeonMoveCommand(1,0){Layer=true})).Accepted);
        var module=new LocalGuildDungeonModule(coordinator,new LocalGuildPartyDungeonTests.Store(party.Store),
            new LocalGuildPartyDungeonTests.Catalog(),quests);
        var handler=module.Routes(LocalDungeonCombatModule.Routes([],quests)).Single().Value;
        var packets=party.Players.ToDictionary(p=>p.Session.Id,_=>new List<WirePacket>());
        RouteContext[] peers=[];
        peers=party.Players.Select(p=>new RouteContext(p.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=p.Identity.Channel,OnlinePeers=()=>peers,TrySendBatch=(frames,current)=>
            {
                Check.True(current());
                packets[p.Session.Id].AddRange(frames.Select(frame=>PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient)));
                return true;
            }}).ToArray();
        async Task Report(LocalDungeonDeathCommand death)
        {
            var frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,12,death.CompleteBody.ToArray());
            var result=await handler.HandleAsync(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ClientToServer),peers[1],default);
            Check.True(!result.Outcome.EndsWith("Rejected"),result.Detail??result.Outcome);
        }
        ushort At(int phase)=>checked((ushort)(LocalDungeonNavigation.ActorBase(run)+
            run.Room!.Monsters.Select((m,i)=>(m,i)).Single(row=>row.m.HellPhase==phase).i));
        LocalDungeonDeathCommand Kill(int phase)=>LocalGuildPartyDungeonTests.Death(At(phase),follower.Character);
        Check.True(!(await coordinator.ExecuteAsync(follower,Kill(1))).Accepted);
        await Report(Kill(0));
        Check.True(!(await coordinator.ExecuteAsync(follower,Kill(3))).Accepted);
        await Report(Kill(1));
        await Report(Kill(2));
        await Execute(leader,new LocalPlayerDeathCommand(1,1,leader.Character));
        byte[] cleanup=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(cleanup,At(8));
        BinaryPrimitives.WriteUInt16LittleEndian(cleanup.AsSpan(4),ushort.MaxValue);
        var marker=new LocalDungeonDeathCommand(At(8),ushort.MaxValue,cleanup.ToImmutableArray());
        await Report(marker);
        Check.True(party.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.PendingBossCleanup.ContainsKey(At(8))));
        await Report(Kill(3));
        Check.True(payer.Session.Snapshot.Get<LocalDungeonState>() is {DungeonCleared:true,Death:not null});
        await Execute(leader,new LocalCoinRevivalCommand(leader.Character));
        Check.Equal(0L,payer.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        uint objectKey=LocalDungeonDropRules.ObjectKey(At(8),0);
        var pickupBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,objectKey);
        var pickup=new LocalDungeonPickupCommand(objectKey,pickupBody.ToImmutableArray());
        for(int i=0;i<party.Players.Count;i++)
        {
            var member=party.Players[i];
            var view=member.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(view.PendingBossCleanup.IsEmpty&&view.DungeonCleared);
            var assets=member.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(At(3),LocalWisdomRules.RequireClear(member.Account,assets,view));
            Check.True(LocalWisdomRules.Same(plans[i],view.Definition!.WisdomReward!));
            var death=LocalDungeonCombatRules.ReadCommittedDeath(member.Account,assets,view,view.Room!,At(8));
            var expected=LocalWisdomRules.PhaseRewards(plans[i],1,8);
            Check.True(death.Drops.Select(d=>d.Reward).SequenceEqual(expected));
            var notices=packets[member.Session.Id];
            var kills=notices.Where(p=>p.Opcode==38).ToList();
            Check.True(kills.Select(p=>BitConverter.ToUInt16(p.Body)).SequenceEqual(new[]{At(0),At(1),At(2),At(3),At(8)}));
            Check.Bytes(LocalDungeonDropPackets.DeathNotice(At(8),death.Drops.Select(LocalDungeonDropsModule.Wire).ToArray(),member.Identity.Character),kills[^1].Body);
            Check.Equal(1,notices.Count(p=>p.Opcode==31));
        }
        int beforeReplay=party.Store.Commits;
        await Report(marker);
        Check.Equal(beforeReplay,party.Store.Commits);
        Check.True(packets.Values.All(frames=>frames.Count(p=>p.Opcode==31)==1));
        var result=await Execute(follower,pickup);
        Check.Equal(follower,result.Members.Single().Identity);
        Check.True(party.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.GroundDrops.ContainsKey(objectKey));
        int afterPickup=party.Store.Commits;
        await Execute(follower,pickup);
        Check.Equal(afterPickup,party.Store.Commits);
        await Execute(leader,pickup);
        var confirmation=new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation,follower.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),At(3));
        var confirmed=await Execute(follower,new LocalDungeonBossConfirmationCommand(At(3),follower.Character,confirmation.ToImmutableArray()));
        Check.Equal(follower,confirmed.Members.Single().Identity);
        var play=new LocalDungeonPlayResultCommand(0,new byte[42].ToImmutableArray());
        int settledCommits=party.Store.Commits;
        var finished=await Execute(follower,play);
        Check.True(finished.Members.Length==2&&finished.Members.All(m=>m.Outcome is LocalDungeonSettlementOutcome
            {Result:LocalDungeonSettlementStatus.NoResult,Apply:true}));
        var repeated=await Execute(leader,play);
        Check.True(repeated.Members.All(m=>m.Outcome is LocalDungeonSettlementOutcome {Result:LocalDungeonSettlementStatus.NoResult,Apply:false}));
        Check.Equal(settledCommits,party.Store.Commits);
        var exitHandler=module.Routes(LocalDungeonSettlementModule.Routes([])).Single(route=>route.Key.Opcode==72).Value;
        var exit=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,72,19,[1,0]);
        var exited=await exitHandler.HandleAsync(PacketCodec.Decode(exit,TransportKind.Game,PacketDirection.ClientToServer),peers[0],default);
        Check.Equal("LocalWisdomPartyExited",exited.Outcome);
        foreach(var member in party.Players)
        {
            Check.True(coordinator.For(member.Identity) is null&&member.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle);
            Check.True(packets[member.Session.Id].TakeLast(3).Select(p=>(int)p.Opcode).SequenceEqual(new[]{72,23,24}));
        }
        await Execute(leader,new LocalDungeonSelectCommand(0));
        await Execute(leader,new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0){Difficulty=1});
        foreach(var member in party.Players)
        {
            var retry=member.Session.Snapshot.Get<LocalDungeonState>()!;
            var assets=member.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(retry.RunId!=run.RunId&&retry.Phase==LocalDungeonPhase.Loading);
            LocalWisdomRules.RequireEntry(assets,retry);
            Check.True(assets.Receipts.ContainsKey(LocalWisdomRules.EntryKey(run.RunId)));
            Check.Equal(member==payer?0U:6U,LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==LocalWisdomRules.Ticket)
                .Aggregate(0U,(sum,item)=>sum+item.Count));
        }
    }
}

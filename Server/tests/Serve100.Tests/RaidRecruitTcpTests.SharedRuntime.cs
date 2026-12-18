using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    // Explicit Synthetic source: this verifies the composed Host/owner/store/TCP
    // contract, never PVF compatibility, native UI or peer-to-peer gameplay.
    private static IEnumerable<(string,Func<Task>)> SharedRuntimeTcpCases()
    {
        yield return("Raid Siroco split weekly tickets report stock and debit once over TCP",()=>SplitWeeklyTickets(6,10316036));
        yield return("Raid Ozma split weekly tickets report stock and debit once over TCP",()=>SplitWeeklyTickets(7,490021188));
        yield return("Raid Prey waiting NPC start accepts an assigned leader with a weekly ticket",PreyAssignedWeeklyTicket);
        yield return("Raid Prey waiting NPC start assigns the lone leader and debits once",()=>LoneLeader(3));
        yield return("Raid Siroco waiting NPC start assigns the lone normal leader and debits once",()=>LoneLeader(6));
        yield return("Raid Prey waiting NPC start explains an incomplete multiplayer roster before debit",()=>UnassignedMembers(3));
        yield return("Raid Siroco waiting NPC start rejects an incomplete multiplayer roster before debit",()=>UnassignedMembers(6));
        yield return("Raid Ozma waiting NPC start rejects an incomplete multiplayer roster before debit",()=>UnassignedMembers(7));
        yield return("Raid shared actual TLS TCP four accounts debit once share scene barrier death and surviving leader",SharedTcpFour);
        yield return("Raid shared actual TLS TCP two parties isolate actual scenes barriers actors and death notices",SharedTcpTwoParties);
    }

    private static async Task SplitWeeklyTickets(byte raidType,uint ticketId)
    {
        await using var source=new SharedTcpSource(raidType,ticketId);
        await using var f=await Fixture.Create(raidType,sharedTcp:source);
        var peers=await ReadyParty(f,1);var leader=peers[0];
        await PrepareSharedTcp(f,peers,split:false);
        var uid=f.Uid(PartyAccounts[0]);
        async Task AssertStock(ushort count,ushort sequence)
        {
            int mark=leader.Mark;await leader.Send(650,[0],sequence);
            var ack=await leader.Wait(p=>p.Class==1&&p.Opcode==650&&p.Sequence==sequence,mark);
            Check.Bytes([1],ack.Packet.Body);
            var rows=await leader.Wait(p=>p.Class==0&&p.Opcode==585&&p.Sequence==sequence,mark);
            Check.Bytes(LocalRaidPackets.Costs([new(uid,1,count)]),rows.Packet.Body);
        }
        await AssertStock(3,90);
        await SharedTcpStart(leader,91,true);
        await SharedTcpStart(leader,92,true);
        await AssertStock(2,93);
        await SharedTcpStock(f,1,2,1);
    }

    private static async Task PreyAssignedWeeklyTicket()
    {
        await using var source=new SharedTcpSource(3);
        await using var f=await Fixture.Create(3,sharedTcp:source);
        var peers=await ReadyParty(f,1);
        await RecruitParty(f,peers,"PREY");
        await Manage(peers[0],2,f.Uid(PartyAccounts[0]),11,60,true);
        await Waiting(f,peers[0],80);
        await SharedTcpStart(peers[0],81,true);
        await SharedTcpStart(peers[0],82,true);
        await SharedTcpStock(f,1,2,1);
    }

    private static async Task LoneLeader(byte raidType)
    {
        await using var source=new SharedTcpSource(raidType);
        await using var f=await Fixture.Create(raidType,sharedTcp:source);
        var peers=await ReadyParty(f,1);var leader=peers[0];
        await RecruitParty(f,peers,"RAID");
        await Waiting(f,leader,80);
        int mark=leader.Mark;
        await SharedTcpStart(leader,81,true);
        var runtime=SharedTcpRuntime(f);var member=runtime.Reservation.Raid.Members.Single();
        Check.Equal(f.Uid(PartyAccounts[0]),member.Identity.Uid);Check.Equal(raidType==3?(byte)11:(byte)0,member.PreySlotCode);Check.Equal((byte)1,member.GroupNumber);
        if(raidType==3)
        {
            AssertNoCombatParty(leader);
            await CheckRunningLobbyMotion(f,leader);
        }
        else
        {
            var party=runtime.Reservation.Parties.Single();
            var wire=await SamePartyNotices(f,peers,[member.Identity.Uid],[mark],party.Index,"Party : 1",uint.MaxValue,5);
            Check.Equal((byte)0,wire.Members.Single().Slot);
        }
        await SharedTcpStart(leader,82,true);
        Check.Equal(runtime.Generation,SharedTcpRuntime(f).Generation);
        await SharedTcpStock(f,1,2,1);
    }

    private static async Task UnassignedMembers(byte raidType)
    {
        await using var source=new SharedTcpSource(raidType);
        await using var f=await Fixture.Create(raidType,sharedTcp:source);
        var peers=await ReadyParty(f,2);var leader=peers[0];
        await RecruitParty(f,peers,"RAID");
        foreach(var peer in peers)await Waiting(f,peer,80);
        int mark=leader.Mark;
        await SharedTcpStart(leader,81,false);
        // The following C650 reply fences delivery of the complete preceding refusal.
        await leader.Send(650,[0],82);
        await leader.Wait(p=>p.Class==1&&p.Opcode==650&&p.Sequence==82,mark);
        var response=leader.History().Where(row=>row.Index>=mark&&row.Packet.Sequence==81).Select(row=>row.Packet).ToArray();
        Check.Equal(2,response.Length);Check.Equal((ushort)658,response[0].Opcode);Check.Bytes([0,0,0],response[0].Body);
        Check.Equal((byte)0,response[1].Class);Check.Equal((ushort)488,response[1].Opcode);
        Check.Bytes(LocalServerNoticePackets.Announcement("请先为每名攻坚队员分配一个分队位置，包括团长自己，再找等待区的NPC开始攻坚。"),response[1].Body);
        await SharedTcpStock(f,2,3,0);Check.Equal(0,f.Recruiting.Snapshot.Runtimes.Count);
        Check.Equal(0,f.Recruiting.Snapshot.Parties.Count);
    }

    private static async Task SharedTcpFour()
    {
        await using var source=new SharedTcpSource();
        await using var f=await Fixture.Create(6,sharedTcp:source);
        // Seed the saved cumulative value before any TCP owner selects this character.
        using(var db=OpenDatabase(f.Database))
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),
                    '$.Progression.Experience',7598421438) WHERE account='cloud:201'
                """;
            Check.Equal(1,seed.ExecuteNonQuery());
        }
        var peers=await ReadyParty(f,4);
        await PrepareSharedTcp(f,peers,split:false);
        foreach(var peer in peers)AssertNoCombatParty(peer);
        // Late endpoint registration cannot block admission or charge a second ticket.
        await SharedTcpStart(peers[0],100,true);
        await RegisterSharedTcpPeers(f,peers);
        await AssertSharedTcpPeers(f,peers);
        await SharedTcpStock(f,4,2,1);var activated=SharedTcpRuntime(f);
        Guid raid=activated.RaidId;long generation=activated.Generation;
        await SharedTcpStart(peers[0],102,true);await SharedTcpStock(f,4,2,1);
        Check.Equal(raid,SharedTcpRuntime(f).RaidId);Check.Equal(generation,SharedTcpRuntime(f).Generation);
        Check.Equal(4L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts WHERE state=0"));

        await CheckRunningLobbyMotion(f,peers[0]);
        int[] marks=peers.Select(peer=>peer.Mark).ToArray();
        var run=await SharedTcpEnter(f,peers[0],101,110);
        var scenes=await ReadSharedTcpScenes(peers,marks,run.Prepared.Dungeon);
        AssertSharedTcpScenes(run,scenes,[0,1,2,3]);
        foreach(string account in PartyAccounts.Take(4))
        {
            await f.Until(()=>f.Owner(account).Snapshot.Get<LocalRaidSharedPlayerProjection>()?.Run?.RunId==run.RunId);
            var own=f.Owner(account).Snapshot.Get<LocalRaidSharedPlayerProjection>();
            Check.Equal(run.RunId,own!.Run!.RunId);Check.Equal(run.Seed,own.Run.Seed);Check.Equal(run.ActorFirst,own.Run.ActorFirst);
        }
        for(int i=0;i<3;i++)
        {
            await SharedTcpLoad(peers[i],checked((ushort)(120+i)));
            Check.Equal(LocalDungeonPhase.Loading,SharedTcpRuntime(f).Runs[run.PartyId].Phase);
            foreach(var peer in peers)Check.Equal(0,peer.History().Count(item=>item.Index>=marks[Array.IndexOf(peers,peer)]&&item.Packet.Class==0&&item.Packet.Opcode==37));
        }
        await SharedTcpLoad(peers[3],123);
        var leaderState=(await peers[0].Wait(p=>p.Class==0&&p.Opcode==37,marks[0])).Packet.Body;
        Check.Equal(5317313722UL,BinaryPrimitives.ReadUInt64LittleEndian(leaderState.AsSpan(1)));
        // The fixture's mastery costs are 1,000,000, 1,040,000, then 1,081,600 per level.
        Check.Equal(2109U,BinaryPrimitives.ReadUInt32LittleEndian(leaderState.AsSpan(59)));
        Check.Equal(136516UL,BinaryPrimitives.ReadUInt64LittleEndian(leaderState.AsSpan(63)));
        for(int i=1;i<peers.Length;i++)await peers[i].Wait(p=>p.Class==0&&p.Opcode==37,marks[i]);
        Check.Equal(LocalDungeonPhase.Ready,SharedTcpRuntime(f).Runs[run.PartyId].Phase);

        await f.Until(()=>f.Owner(PartyAccounts[0]).Snapshot.Get<LocalDungeonState>()?.Phase==LocalDungeonPhase.Ready);
        await NativeApcPotionTests.RejectSharedProjection(f.Owner(PartyAccounts[0]));

        ushort dead=scenes[0].Actors[0];int[] deathMarks=peers.Select(peer=>peer.Mark).ToArray();
        await SharedTcpDeath(peers[2],dead,f.Uid(PartyAccounts[2]),130);
        foreach(var pair in peers.Select((peer,index)=>(peer,index)))
            await pair.peer.Wait(p=>SharedTcpDeathNotice(p,dead),deathMarks[pair.index]);
        var after=SharedTcpRuntime(f);long cursor=after.NextCursor;
        Check.Equal(1,after.History.Count(row=>row.Kind==LocalRaidSharedRuntimeEventKind.MonsterDeath&&row.Monster==dead&&row.RunId==run.RunId));
        Check.True(after.Runs[run.PartyId].DeadActors.SetEquals([dead]));
        // A second real member reports the same native actor. Its following
        // real C37 ACK is a same-connection dispatch barrier for the no-ACK C39.
        await SharedTcpDeath(peers[1],dead,f.Uid(PartyAccounts[1]),131);await SharedTcpLoad(peers[1],132);
        Check.Equal(cursor,SharedTcpRuntime(f).NextCursor);
        foreach(var pair in peers.Select((peer,index)=>(peer,index)))
            Check.Equal(1,pair.peer.History().Count(item=>item.Index>=deathMarks[pair.index]&&SharedTcpDeathNotice(item.Packet,dead)));
        Check.Equal(7598421438L,f.Scalar("""
            SELECT JSON_VALUE(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Experience' RETURNING UNSIGNED)
            FROM local_entry_characters WHERE account='cloud:201'
            """));

        int returnMark=peers[0].Mark;await peers[0].Send(42,[],140);
        await peers[0].Wait(p=>p.Class==0&&p.Opcode==23,returnMark);await peers[0].Wait(p=>p.Class==0&&p.Opcode==24,returnMark);
        var remaining=SharedTcpRuntime(f).Runs[run.PartyId];
        Check.Equal(LocalRaidSharedMemberLife.Exited,remaining.Members.Single(member=>member.Identity.Uid==f.Uid(PartyAccounts[0])).Life);
        Check.Equal(f.Uid(PartyAccounts[1]),remaining.Leader.Uid);Check.Equal(run.RunId,remaining.RunId);Check.Equal(run.Seed,remaining.Seed);
        Check.Equal(LocalDungeonPhase.Ready,remaining.Phase);Check.Equal(3,remaining.Members.Count(member=>member.Life==LocalRaidSharedMemberLife.Ready));
        await SharedTcpLoad(peers[1],141);await SharedTcpStock(f,4,2,1);
        await f.AssertNoOrphanedCharactersAsync();
    }

    private static async Task SharedTcpTwoParties()
    {
        await using var source=new SharedTcpSource();
        await using var f=await Fixture.Create(6,sharedTcp:source);var peers=await ReadyParty(f,4);
        await PrepareSharedTcp(f,peers,split:true);await RegisterSharedTcpPeers(f,peers);
        foreach(var peer in peers)AssertNoCombatParty(peer);
        await SharedTcpStart(peers[0],100,true);
        await AssertSharedTcpPeers(f,peers);
        int[] marks=peers.Select(peer=>peer.Mark).ToArray();
        var first=await SharedTcpEnter(f,peers[0],101,110);
        var firstScenes=await ReadSharedTcpScenes(peers[..2],marks[..2],101);AssertSharedTcpScenes(first,firstScenes,[0,1]);
        var second=await SharedTcpEnter(f,peers[2],102,110);
        var secondScenes=await ReadSharedTcpScenes(peers[2..],marks[2..],102);AssertSharedTcpScenes(second,secondScenes,[0,1]);
        Check.True(first.RunId!=second.RunId&&first.PartyId!=second.PartyId);
        Check.True(!firstScenes[0].Actors.Intersect(secondScenes[0].Actors).Any(),"Two actual parties must reserve disjoint native actors");
        await SharedTcpLoad(peers[0],120);await SharedTcpLoad(peers[1],121);
        foreach(int i in new[]{0,1})await peers[i].Wait(p=>p.Class==0&&p.Opcode==37,marks[i]);
        Check.Equal(LocalDungeonPhase.Ready,SharedTcpRuntime(f).Runs[first.PartyId].Phase);
        Check.Equal(LocalDungeonPhase.Loading,SharedTcpRuntime(f).Runs[second.PartyId].Phase);
        foreach(int i in new[]{2,3})Check.Equal(0,peers[i].History().Count(item=>item.Index>=marks[i]&&item.Packet.Class==0&&item.Packet.Opcode==37));
        await SharedTcpLoad(peers[2],120);await SharedTcpLoad(peers[3],121);
        foreach(int i in new[]{2,3})await peers[i].Wait(p=>p.Class==0&&p.Opcode==37,marks[i]);
        ushort dead=firstScenes[0].Actors[0];int[] deaths=peers.Select(peer=>peer.Mark).ToArray();
        await SharedTcpDeath(peers[1],dead,f.Uid(PartyAccounts[1]),130);
        foreach(int i in new[]{0,1})await peers[i].Wait(p=>SharedTcpDeathNotice(p,dead),deaths[i]);
        await SharedTcpLoad(peers[1],131);
        Check.True(SharedTcpRuntime(f).Runs[first.PartyId].DeadActors.SetEquals([dead]));
        Check.Equal(0,SharedTcpRuntime(f).Runs[second.PartyId].DeadActors.Count);
        // Each unaffected party receives its own later death publication. That
        // delivery cursor proves the earlier other-party event was consumed.
        ushort otherDead=secondScenes[0].Actors[0];
        await SharedTcpDeath(peers[3],otherDead,f.Uid(PartyAccounts[3]),132);
        foreach(int i in new[]{2,3})await peers[i].Wait(p=>SharedTcpDeathNotice(p,otherDead),deaths[i]);
        ushort nextDead=firstScenes[0].Actors[1];
        await SharedTcpDeath(peers[1],nextDead,f.Uid(PartyAccounts[1]),133);
        foreach(int i in new[]{0,1})await peers[i].Wait(p=>SharedTcpDeathNotice(p,nextDead),deaths[i]);
        foreach(int i in new[]{0,1})Check.Equal(0,peers[i].History().Count(item=>item.Index>=deaths[i]&&SharedTcpDeathNotice(item.Packet,otherDead)));
        foreach(int i in new[]{2,3})Check.Equal(0,peers[i].History().Count(item=>item.Index>=deaths[i]&&SharedTcpDeathNotice(item.Packet,dead)));
        foreach(int i in Enumerable.Range(0,4))
            Check.True(peers[i].History().Where(item=>item.Index>=marks[i]&&item.Packet.Class==0&&item.Packet.Opcode==29)
                .Select(item=>ReadSharedTcpScene(item.Packet.Body).Map).All(map=>map==(i<2?first.Room.MapId:second.Room.MapId)));
        await SharedTcpStock(f,4,2,1);await f.AssertNoOrphanedCharactersAsync();
    }

    private static async Task PrepareSharedTcp(Fixture f,Peer[] peers,bool split)
    {
        await RecruitParty(f,peers,split?"SHARED2":"SHARED4");
        for(int i=0;i<peers.Length;i++)await Manage(peers[0],0,f.Uid(PartyAccounts[i]),split&&i>=2?2U:1U,checked((ushort)(60+i)),true);
        foreach(var peer in peers)await Waiting(f,peer,80);
    }
    private static async Task RegisterSharedTcpPeers(Fixture f,Peer[] peers)
    {
        for(int i=0;i<peers.Length;i++)
        {
            byte[] body=new byte[19];body[0]=0;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),0x0100007F);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),0x0100007F);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(9),checked((ushort)(32000+i)));BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11),1500);
            int mark=peers[i].Mark;await peers[i].Send(2,body,90);
            Check.Bytes([1],(await peers[i].Wait(p=>p.Class==1&&p.Opcode==2&&p.Sequence==90,mark)).Packet.Body);
            Check.True(f.Owner(PartyAccounts[i]).Snapshot.Get<LocalPartyPeerState>()?.Endpoint.Valid==true);
        }
        Check.Equal(peers.Length,PartyAccounts.Take(peers.Length).Select(account=>f.Players.NativePeerKey(f.Owner(account))).Where(key=>key>0).Distinct().Count());
    }

    private static async Task AssertSharedTcpPeers(Fixture f,Peer[] peers)
    {
        foreach(var peer in peers)
        {
            int own=Array.IndexOf(peers,peer);var party=SharedParty(f,f.Uid(PartyAccounts[own]));
            Check.True(LocalRaidP2pModule.PeersReady(party,f.Players));
            var notice=await peer.Wait(p=>p.Class==0&&p.Opcode==11&&p.Body.Length==1+22*party.Members.Length);
            var reader=new PacketReader(notice.Packet.Body);Check.Equal((byte)party.Members.Length,reader.U8());
            foreach(var member in party.Members)
            {
                Check.Equal(member.Identity.Uid,reader.U16());Check.Equal(0x0100007FU,reader.U32());Check.Equal(0x0100007FU,reader.U32());
                byte hi=reader.U8(),lo=reader.U8();Check.Equal(32000+Array.IndexOf(PartyAccounts,member.Identity.Account),(hi<<8)|lo);
                Check.Equal(f.Players.NativePeerKey(member.Identity.Session),reader.U32());Check.Equal((byte)0,reader.U8());Check.Equal(1500U,reader.U32());reader.U8();
            }
            reader.End();await peer.Wait(p=>p.Class==0&&p.Opcode==26&&p.Body.SequenceEqual(new byte[]{0}),notice.Index);
        }
    }
    private static async Task CheckRunningLobbyMotion(Fixture f,Peer leader)
    {
        var owner=f.Owner(PartyAccounts[0]);
        var waiting=owner.Snapshot.Get<LocalChannelState>()!.Position!;
        var account=f.Account(PartyAccounts[0]);
        var before=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,f.Token);
        int mark=leader.Mark;
        await leader.Send(623,new PacketWriter().U16(65535).U16(271).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),83);
        await leader.Send(35,new PacketWriter().U16(65535).U16(271).U8(5).U16(135).Bytes(),84);
        await leader.Send(1715,new byte[17],85);
        await leader.Wait(p=>p.Class==1&&p.Opcode==1715&&p.Sequence==85,mark);
        Check.Equal(waiting,owner.Snapshot.Get<LocalChannelState>()!.Position!);
        Check.True(!leader.History().Skip(mark).Any(row=>row.Packet.Class==1&&row.Packet.Opcode is 35 or 623));
        await leader.Send(623,new PacketWriter().U16(753).U16(271).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),86);
        await f.Until(()=>owner.Snapshot.Get<LocalChannelState>()!.Position==waiting with {X=753,Y=271});
        await leader.Send(35,new PacketWriter().U16(753).U16(216).U8(5).U16(135).Bytes(),87);
        await f.Until(()=>owner.Snapshot.Get<LocalChannelState>()!.Position==waiting with {X=753,Y=216});
        var after=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,f.Token);
        Check.Equal(LocalTownRules.Point(before.Selected!),LocalTownRules.Point(after.Selected!));
        Check.Equal(before.Selected!.Revision,after.Selected!.Revision);
    }
    private static async Task SharedTcpStart(Peer peer,ushort sequence,bool accepted)
    {
        int mark=peer.Mark;await peer.Send(658,[],sequence);
        var result=(await peer.Wait(p=>p.Class==1&&p.Opcode==658&&p.Sequence==sequence,mark)).Packet;
        Check.Equal(accepted?(byte)1:(byte)0,result.Body[0]);if(accepted)Check.Equal(1,result.Body.Length);
    }
    private static LocalRaidSharedRuntime SharedTcpRuntime(Fixture f)=>f.Recruiting.Snapshot.Runtimes.Values.Single();
    private static async Task SharedTcpStock(Fixture f,int members,uint count,int receipts)
    {
        foreach(string name in PartyAccounts.Take(members))
        {
            var identity=f.Account(name);var durable=await f.Store.ReadLocalEntryAsync(identity.OwnerGuid,identity.Epoch,f.Token);
            var assets=await f.Store.ReadAssetsAsync(durable,f.Token);
            Check.Equal((long)count,assets.Items.Where(item=>item.Template.TemplateId==f.SharedTcp!.TicketId).Sum(item=>(long)item.Count));
            Check.Equal(receipts,assets.Receipts.Count(row=>row.Key.StartsWith("raid-shared-entry:",StringComparison.Ordinal)));
        }
    }
    private static async Task<LocalRaidSharedRun> SharedTcpEnter(Fixture f,Peer peer,uint dungeon,ushort sequence,byte difficulty=0,Action? afterSelect=null)
    {
        byte[] selector=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(selector,dungeon);int mark=peer.Mark;
        await peer.Send(15,selector,sequence);Check.Bytes([1],(await peer.Wait(p=>p.Class==1&&p.Opcode==15&&p.Sequence==sequence,mark)).Packet.Body);
        afterSelect?.Invoke();
        byte[] enter=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(enter,dungeon);enter[4]=difficulty;mark=peer.Mark;
        await peer.Send(16,enter,checked((ushort)(sequence+1)));
        var reply=(await peer.Wait(p=>p.Class==1&&p.Opcode==16&&p.Sequence==sequence+1,mark)).Packet;
        if(reply.Body[0]!=1)await f.Until(()=>f.Log.EntryRejection is not null);
        Check.True(reply.Body[0]==1,$"C16 rejected dungeon {dungeon} at difficulty {difficulty}: {f.Log.EntryRejection}");
        Check.Equal((byte)3,reply.Body[1]);Check.Equal(4,reply.Body.Length);
        var run=SharedTcpRuntime(f).Runs.Values.Single(run=>run.Prepared.Dungeon==dungeon);
        Check.Equal(run.Leader.Uid,BinaryPrimitives.ReadUInt16LittleEndian(reply.Body.AsSpan(2)));return run;
    }
    private static async Task SharedTcpLoad(Peer peer,ushort sequence)
    {
        int mark=peer.Mark;await peer.Send(37,new byte[8],sequence);
        Check.Bytes([1],(await peer.Wait(p=>p.Class==1&&p.Opcode==37&&p.Sequence==sequence,mark)).Packet.Body);
    }
    private static Task SharedTcpDeath(Peer peer,ushort actor,ushort owner,ushort sequence)
    {
        byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
        return peer.Send(39,body,sequence);
    }
    private static bool SharedTcpDeathNotice(WirePacket packet,ushort actor)=>packet.Class==0&&packet.Opcode==38
        &&packet.Body.Length>=2&&BinaryPrimitives.ReadUInt16LittleEndian(packet.Body)==actor;
    private sealed record SharedTcpScene(byte X,byte Y,uint Seed,uint Map,ushort[] Actors,uint[] Codes,byte Slot);
    private static SharedTcpScene ReadSharedTcpScene(byte[] body)
    {
        var r=new PacketReader(body);byte x=r.U8(),y=r.U8();Check.Equal((byte)0,r.U8());uint seed=r.U32();
        Check.Equal((byte)2,r.U8());Check.Equal((byte)0,r.U8());Check.Equal(1U,r.U32());Check.Equal((byte)1,r.U8());uint map=r.U32();
        byte count=r.U8();var actors=new ushort[count];var codes=new uint[count];
        for(int i=0;i<count;i++)
        {
            Check.Equal((ushort)0,r.U16());Check.Equal((uint)i,r.U32());actors[i]=r.U16();codes[i]=r.U32();
            Check.Equal((byte)100,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((byte)0,r.U8());Check.Equal(0U,r.U32());Check.Equal((byte)0,r.U8());
        }
        Check.Bytes(new byte[3],r.Raw(3).ToArray());byte slot=r.U8();r.End();return new(x,y,seed,map,actors,codes,slot);
    }
    private static async Task<SharedTcpScene[]> ReadSharedTcpScenes(Peer[] peers,int[] marks,uint dungeon)
    {
        var scenes=new SharedTcpScene[peers.Length];
        for(int i=0;i<peers.Length;i++)
        {
            var info=await peers[i].Wait(p=>p.Class==0&&p.Opcode==28,marks[i]);Check.Equal(36,info.Packet.Body.Length);
            Check.Equal(dungeon,BinaryPrimitives.ReadUInt32LittleEndian(info.Packet.Body));
            var scene=await peers[i].Wait(p=>p.Class==0&&p.Opcode==29,info.Index);scenes[i]=ReadSharedTcpScene(scene.Packet.Body);
        }
        return scenes;
    }
    private static void AssertSharedTcpScenes(LocalRaidSharedRun run,SharedTcpScene[] scenes,byte[] slots)
    {
        Check.Equal(scenes.Length,slots.Length);
        for(int i=0;i<scenes.Length;i++)
        {
            var scene=scenes[i];Check.Equal(run.Room.X,scene.X);Check.Equal(run.Room.Y,scene.Y);Check.Equal(run.Seed,scene.Seed);
            Check.Equal(run.Room.MapId,scene.Map);Check.Equal(slots[i],scene.Slot);
            Check.True(scene.Actors.SequenceEqual(new ushort[]{run.ActorFirst,checked((ushort)(run.ActorFirst+1))}));
            Check.True(scene.Codes.SequenceEqual(new uint[]{2001,2002}));
        }
    }

    private sealed class SharedTcpSource(byte raidType=6,uint ticketId=501,bool combatDungeons=false):ILocalRaidSharedRuntimeServices,IAsyncDisposable
    {
        public LocalRaidSharedSourceServices? ActualSource {get;init;}
        public ILocalRaidLobbyCatalog? ActualLobbies {get;init;}
        public ILocalTownRoutes? ActualTowns {get;init;}
        public ILocalRaidSourceRewardCatalog? ActualRewards {get;init;}
        public bool SeedRevivalCoin {get;init;}
        public uint TicketId {get;}=ticketId;
        public TimeProvider Clock {get;init;}=TimeProvider.System;
        public StageProgram Program {get;}=raidType==6||combatDungeons?MakeProgram(raidType):RaidInitializationFactoryTests.Fixture(raidType);public TimeProvider Time=>Clock;
        private readonly Dictionary<uint,LocalRaidDungeonDefinition> _dungeons=[];
        private LocalRaidSharedAdmissionCoordinator? _admission;private LocalRaidSharedRevivalCoordinator? _revival;
        public async Task PrepareAsync(MySqlStateStore store)
        {
            store.BindRaidRewardCatalog(ActualRewards??new TcpRewards(Program,TicketId));
            await store.RecoverSharedRaidAttemptsAsync();
        }
        public async Task<LocalAccountSnapshot> SeedAsync(MySqlStateStore store,LocalAccountSnapshot state,bool bidding=false)
        {
            // Fixture preparation only, before TCP server or network owner exists.
            using(var selected=await store.PrepareSaveAsync(state,state with {Selected=state.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
            {selected.Commit();state=selected.Proposed;}
            var assets=await store.ReadAssetsAsync(state,default);
            // Cap this synthetic template at two so a normal weekly grant produces two valid inventory stacks.
            var ticket=Ticket with {TemplateId=TicketId,StackLimit=TicketId==501?Ticket.StackLimit:2u};
            var grant=Program.RaidType==3||TicketId!=501
                ?LocalGiftBoxRules.Grant(ticket with {PvfGiftItem=true,WeeklyDeletionDay=6},3,Time.GetUtcNow())
                :new LocalAssetGrant(Ticket,3,new(0,0));
            var granted=LocalAssetsRules.PlanGrant(state,assets,grant);
            if(SeedRevivalCoin)granted=LocalAssetMutations.PlanChange(state,granted,[],[],new(Coin:1));
            if(bidding)granted=LocalAssetMutations.PlanChange(state,granted,[],[],new(Gold:50000));
            using var write=await store.PrepareGameplayChangeAsync(state,assets,state.Selected!,granted,default);write.Commit();return write.ProposedAccount;
        }
        public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(MySqlStateStore store,LocalRaidRecruiting recruiting,
            LocalRaidRecruitDelivery delivery,IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
        {
            _admission=new(recruiting,store,store,store,8);_revival=new(recruiting,store,store,8);
            var settlementRoutes=LocalDungeonSettlementModule.Routes(inner);
            return new LocalRaidSharedModule(recruiting,delivery,_admission,_revival).Routes(LocalRevivalModule.Routes(settlementRoutes,new EmptyQuests(),new EmptyOculusCatalog()));
        }
        public LocalRaidSharedClockService CreateClock(LocalRaidRecruiting recruiting,LocalRaidRecruitDelivery delivery,
            MySqlStateStore store,ILocalRaidSourceRewardCatalog rewards)
            =>new(recruiting,delivery,_admission!,_revival!,new(recruiting,store,rewards),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalRaidSharedClockService>.Instance);
        public StageProgram GetProgram(byte type)=>type==Program.RaidType?Program:throw new InvalidDataException("Synthetic TCP source type differs");
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint dungeon)
        {
            if(type!=Program.RaidType||stage!=0||dungeon is not (101 or 102))throw new InvalidDataException("Unknown Synthetic TCP dungeon");
            if(_dungeons.TryGetValue(dungeon,out var value))return value;
            var room=new LocalDungeonRoom(0,0,1000+dungeon,[new(2001,100,0),new(2002,100,0)]);
            value=new(type,stage,dungeon,new('9',64),new(dungeon,95,0,0,0,room){Rooms=[room],ResourceHash=new('8',64),
                UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableExperience=true,EntryFatigueCost=0,RoomFatigueCost=0},null);
            _dungeons.Add(dungeon,value);return value;
        }
        public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram program,LocalRaidDungeonDefinition? dungeon)
            =>program==Program&&kind!=LocalRaidSharedRuntimeEventKind.SourceSymbol;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)=>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds());
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.Clear=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.MapEntered=>[new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
            _=>[]
        };
        public bool Consumes(StageRuntimeRequest r)=>r is StageInitializedRequest or StageSymbolChangedRequest or StageSymbolPresenceRecordedRequest
            or StageStorageOnlySymbolRequest or StageDomainSymbolValueRequest or StageDungeonStateChangedRequest or StageDomainDungeonStateValueRequest;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
            =>new(p.After,m,c.Runtime?.Runs??ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,LocalRaidSharedRuntimePhase.Running,[]);
        public long? NextDue(LocalRaidSharedRuntime runtime)=>null;
        private static StageProgram MakeProgram(byte raidType)
        {
            var at=new StageSourceSpan("synthetic-shared-tcp.etc",1,2,new('E',64));var hp=new StageSymbol(2,"Synthetic TCP HP");
            var dungeons=new[]{101,102}.Select(id=>new StageDungeonDefinition(new(id),null,new(hp,10),StageDungeonState.Open,2,null,null,null,null,at)).ToImmutableArray();
            var stage=new StageDefinition(0,"Synthetic TCP",new("synthetic.img",0),null,dungeons,[],[],[],[],[],[],at);
            var resource=new StageResourceIdentity(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),123)};
            return new(raidType,resource,ImmutableDictionary<string,StageSymbol>.Empty.Add(hp.Name,hp),
                new(2,[1800,1800],null,300,3,[0,0,0,0],null,16,8,1,[83,2],300,[]),new(null,[],[],[],[],[]),[stage,stage with {WireIndex=1}],[]);
        }
        private static LocalItemTemplate Ticket=>new(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        private sealed class TcpRewards(StageProgram program,uint ticketId):ILocalRaidSourceRewardCatalog
        {
            public LocalRaidRewardSource Get(byte type)=>new(type,program.Source,new('E',64),
                new("Synthetic TCP policy","Synthetic TCP source evidence",1,2,6,DayOfWeek.Saturday,true,false),
                [new(0,1,LocalRaidRewardCountScope.Cumulative,[],[],
                    [new("Synthetic TCP normal",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"squad_item",-1,1,999,[],"Synthetic TCP")])],"Synthetic TCP evidence")],null){Retry=new(ticketId,1)};
            public LocalGiftBoxDefinition GetBooster(uint template)=>throw new InvalidDataException("This Synthetic TCP flow does not settle rewards");
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                if(_admission is {} admission){_admission=null;await admission.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));}
            }
            finally {if(_revival is {} revival){_revival=null;await revival.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));}}
        }
    }
}

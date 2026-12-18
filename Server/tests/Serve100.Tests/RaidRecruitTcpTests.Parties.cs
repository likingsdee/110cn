using System.Buffers.Binary;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidRecruitTcpTests
{
    // Shared real MySQL/TLS/TCP fixture above; the catalog is synthetic and
    // the N9 reader below never calls a production packet/view builder.
    public static IEnumerable<(string,Func<Task>)> PartyCases()
    {
        yield return("Actual Prey cross-group ship-side members alone get the peer list after boarding",()=>ActualPreyClearMode(LocalRaidMode.Normal,boardingParty:true));
        foreach(byte type in new byte[]{3,6,7})
        {
            byte selected=type;
            yield return($"Raid party actual TLS TCP type{selected} retains four formation slots without sending a combat party while recruiting",()=>FourRealParty(selected));
        }
        yield return("Raid party actual TLS TCP native single C12 strictly confirms waiting group and preserves party identity",SinglePartyConfirm);
        yield return("Raid party actual TLS TCP old epoch cleanup cannot delete replacement party",PartyReplacement);
        yield return("Raid party actual TLS TCP auto C11 rejects retired first UID and follows current roster order",RetiredFirstPartyUid);
        yield return("Raid party actual TLS TCP first parties in separate raids never alias channel index",SeparatePartyIndices);
    }

    private static readonly string[] PartyAccounts=["cloud:201","cloud:202","cloud:203","cloud:204","cloud:205"];

    private static async Task<Peer[]> ReadyParty(Fixture f,int count)
    {
        var peers=new Peer[count];
        for(int i=0;i<count;i++)peers[i]=await f.OpenReady(PartyAccounts[i]);
        Check.Equal(count,PartyAccounts.Take(count).Select(f.Uid).Distinct().Count());return peers;
    }

    private static async Task<uint> RecruitParty(Fixture f,Peer[] peers,string title,LocalRaidMode mode=LocalRaidMode.Normal)
    {
        ushort leader=f.Uid(PartyAccounts[0]);var made=await Create(peers[0],f,leader,title,20,mode);
        await peers[0].OwnRaid(made.Id,1,made.Mark,mode==LocalRaidMode.Guide);
        for(int i=1;i<peers.Length;i++)await JoinRaid(f,peers[0],peers[i],PartyAccounts[i],made.Id,leader,checked((ushort)(30+i*2)),i+1);
        AssertShared(f,made.Id,PartyAccounts.Take(peers.Length).Select(f.Uid).ToArray());return made.Id;
    }

    private static async Task JoinRaid(Fixture f,Peer leader,Peer member,string account,uint raidId,ushort leaderUid,ushort sequence,int count)
    {
        int mark=leader.Mark;await Apply(member,leaderUid,sequence,true);
        var requested=await leader.Wait(p=>p.Class==0&&p.Opcode==7,mark);AssertRequested(requested.Packet.Body,f.Type,f.Uid(account));
        await Approve(leader,f.Uid(account),checked((ushort)(sequence+1)),true);await member.OwnRaid(raidId,count);
        await leader.OwnRaid(raidId,count,mark);
    }

    private static async Task FourRealParty(byte type)
    {
        await using var f=await Fixture.Create(type);var peers=await ReadyParty(f,5);string durable=f.CharacterRows();
        uint raidId=await RecruitParty(f,peers,"FOUR");ushort[] uids=PartyAccounts.Take(4).Select(f.Uid).ToArray();
        int[] marks=peers.Take(4).Select(peer=>peer.Mark).ToArray();
        for(int i=0;i<4;i++)await Manage(peers[0],type==3?2U:0U,uids[i],type==3?(uint)(11+i):1U,checked((ushort)(60+i)),true);
        var assignment=await peers[0].Wait(p=>p.Class==0&&p.Opcode==578&&ReadModification(p.Body) is {Action:0 or 3} update
            &&update.Id==raidId&&update.Members.Length==5&&uids.All(uid=>update.Members.Any(member=>member.Uid==uid
                &&(type==3?member.Slot==(byte)(11+Array.IndexOf(uids,uid)):member.Group==1))),marks[0]);
        var assigned=ReadModification(assignment.Packet.Body);
        for(int i=0;i<4;i++)
        {
            var member=assigned.Members.Single(member=>member.Uid==uids[i]);
            Check.Equal(type==3?(byte)0:(byte)1,member.Group);Check.Equal(type==3?(byte)(11+i):(byte)0,member.Slot);
        }

        // The fifth real raid member cannot overflow a four-member party or
        // displace the occupant of a Prey slot. Rejected requests have an ACK
        // barrier; the shared immutable fact must remain exactly unchanged.
        var published=f.Recruiting.Snapshot;long version=published.Version;
        await Manage(peers[0],type==3?2U:0U,f.Uid(PartyAccounts[4]),type==3?14U:1U,70,false);
        await Manage(peers[1],type==3?2U:0U,uids[0],type==3?11U:1U,71,false);
        await Manage(peers[0],type==3?2U:0U,(uint)uids[0]+65536,type==3?11U:1U,72,false);
        Check.Equal(version,f.Recruiting.Snapshot.Version);Check.True(ReferenceEquals(published.Parties,f.Recruiting.Snapshot.Parties));
        await Manage(peers[0],type==3?2U:0U,uids[0],type==3?11U:1U,73,true);
        Check.Equal(version,f.Recruiting.Snapshot.Version);Check.True(ReferenceEquals(published.Parties,f.Recruiting.Snapshot.Parties));

        if(type is 6 or 7)
        {
            await Manage(peers[0],0,f.Uid(PartyAccounts[4]),2,74,true);published=f.Recruiting.Snapshot;version=published.Version;
            foreach(var peer in peers)await Waiting(f,peer,80);
            // Exact native C11 is U16 firstCollectedUID/U8(0)/U32(0).
            // This only confirms an already published party.
            await AutoConfirm(peers[1],uids[0],81,true);await AutoConfirm(peers[1],uids[0],82,true);
            await AutoConfirm(peers[0],uids[0],83,false);await AutoConfirm(peers[1],uids[2],84,false);
            await AutoConfirm(peers[1],ushort.MaxValue,85,false);await AutoConfirm(peers[4],uids[0],86,false);
            await AutoConfirm(peers[1],f.Uid(PartyAccounts[4]),89,false);
            await NativePartyCreate(peers[0],1,87,false);await NativePartyCreate(peers[0],1,88,false);
            Check.Equal(version,f.Recruiting.Snapshot.Version);Check.True(ReferenceEquals(published.Parties,f.Recruiting.Snapshot.Parties));
        }

        if(type==3)
        {
            await Manage(peers[0],2,uids[1],0,90,true);
            Check.Equal(0,f.Recruiting.Snapshot.Parties.Count);
        }
        else
        {
            await LeaveParty(peers[1],90);
            var remaining=SharedParty(f,uids[0]);
            Check.True(remaining.Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,2,3}));
        }
        foreach(var peer in peers)AssertNoCombatParty(peer);
        AssertShared(f,raidId,PartyAccounts.Select(f.Uid).ToArray());
        Check.True(f.Recruiting.Snapshot.Memberships.ContainsKey(PartyAccounts[1]),"C13 leaves the real raid membership intact");
        Check.Equal(durable,f.CharacterRows());await f.AssertNoOrphanedCharactersAsync();
    }

    private static async Task CheckPreyBoardingParty(Fixture f,LocalRaidSharedSourceServices source,PreyClock clock)
    {
        var peers=await ReadyParty(f,3);
        await RecruitParty(f,peers,"DECK");
        await RegisterSharedTcpPeers(f,peers);
        uint[] seats=[11,21,12];
        for(int i=0;i<peers.Length;i++)
        {
            await Manage(peers[0],2,f.Uid(PartyAccounts[i]),seats[i],(ushort)(60+i),true);
            await Waiting(f,peers[i],80);
        }
        await SharedTcpStart(peers[0],85,true);
        foreach(var peer in peers)AssertNoCombatParty(peer);
        ushort seq=90;
        foreach(var peer in peers)
        {
            int mark=peer.Mark;
            await peer.Send(36,Convert.FromHexString("3B000000038C04B000053B00000002000000000000"),++seq);
            await peer.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==59&&p.Body[1]==3,mark);
        }
        var runtime=SharedTcpRuntime(f);
        long start=runtime.Mechanics.SharedSource!.StartAtTick!.Value;
        while(clock.Tick<start)
        {
            clock.Tick=Math.Min(start,source.NextDue(SharedTcpRuntime(f))!.Value);
            await f.Recruiting.AdvanceRuntimeClockAsync(runtime.RaidId,f.Token);
        }
        f.Delivery.Publish();
        await Cross(2,3,5,1480,1240);
        await Cross(0,3,4,790,1070);
        await Cross(1,3,4,790,1070);
        await peers[0].Wait(packet=>packet is {Class:0,Opcode:11}&&packet.Body.Length==45);
        await AssertSharedTcpPeers(f,peers[..2]);
        AssertNoCombatParty(peers[2]);
        int left=peers[1].Mark;
        await Cross(1,4,3,1070,790);
        await peers[1].Wait(p=>p.Class==0&&p.Opcode==9&&ReadParty(p.Body).Kind==3,left);
        await Cross(1,3,5,1480,1240);
        var updated=await peers[2].Wait(p=>p.Class==0&&p.Opcode==11&&p.Body.Length==45);
        var party=ReadParty((await peers[2].Wait(p=>p.Class==0&&p.Opcode==9,updated.Index+1)).Packet.Body);
        Check.True(party.Members.Select(m=>m.Uid).ToHashSet().SetEquals([f.Uid(PartyAccounts[1]),f.Uid(PartyAccounts[2])]));
        await peers[1].Wait(p=>p.Class==0&&p.Opcode==26,left);
        await SharedTcpStock(f,3,2,1);

        async Task Cross(int index,byte from,byte to,ushort gateX,ushort arrivalX)
        {
            var peer=peers[index];var session=f.Owner(PartyAccounts[index]);
            await peer.Send(623,new PacketWriter().U16(gateX).U16(160).U8(8).U16(135).U8(3).U16(0).U8(0).U16(0).Bytes(),++seq);
            await f.Until(()=>session.Snapshot.Get<LocalChannelState>()?.Position is {Town:59} pt&&pt.Area==from&&pt.X==gateX);
            int mark=peer.Mark;
            await peer.Send(36,new PacketWriter().U32(59).U8(to).U16(arrivalX).U16(160).U8(5).U32(59).U8(from).Raw(new byte[6]).Bytes(),++seq);
            await peer.Wait(p=>p.Class==0&&p.Opcode==24&&p.Body[0]==59&&p.Body[1]==to,mark);
        }
    }

    private static void AssertNoCombatParty(Peer peer)
        =>Check.True(!peer.History().Any(row=>row.Packet is {Class:0,Opcode:9 or 11 or 26}),
            "Editing the formation must not install a native party, peer addresses or a host");

    private static async Task SinglePartyConfirm()
    {
        foreach(byte type in new byte[]{6,7})
        {
            await using var f=await Fixture.Create(type);var peer=await f.OpenReady(PartyAccounts[0]);ushort uid=f.Uid(PartyAccounts[0]);
            string durable=f.CharacterRows();var created=await Create(peer,f,uid,"SINGLE",20);await peer.OwnRaid(created.Id,1,created.Mark);
            byte group=new Catalog().Get(type)!.MaximumParties;Check.Equal(type==6?(byte)8:(byte)3,group);
            await NativePartyCreate(peer,group,21,false);await Manage(peer,0,uid,group,22,true);
            var original=SharedParty(f,uid);Check.Equal((byte)0,original.Members.Single().Slot);Check.Equal(group,original.GroupNumber);
            AssertNoCombatParty(peer);
            await NativePartyCreate(peer,group,23,false);await Waiting(f,peer,24);
            // All native fixed fields belong to the accepted shape. Each
            // complete altered envelope must reject without replacing party.
            byte[] valid=NativePartyBody(group);
            foreach(int offset in new[]{0,6,15,16,20,21,23,24,25,27})
            {
                byte[] invalid=valid.ToArray();invalid[offset]^=1;int mark=peer.Mark;
                await peer.Send(12,invalid,30);Check.Bytes([0,0,0],(await peer.Wait(p=>p.Class==1&&p.Opcode==12&&p.Sequence==30,mark)).Packet.Body);
                Check.True(ReferenceEquals(original,SharedParty(f,uid)));
            }
            byte[] preset=Convert.FromHexString("000104ffffffff0500000000000007");int presetMark=peer.Mark;
            await peer.Send(12,preset,30);Check.Bytes([0,0,0],(await peer.Wait(p=>p.Class==1&&p.Opcode==12&&p.Sequence==30,presetMark)).Packet.Body);
            await NativePartyCreate(peer,group,31,true);await NativePartyCreate(peer,group,32,true);
            Check.True(ReferenceEquals(original,SharedParty(f,uid)));await AutoConfirm(peer,uid,33,false);
            Check.Equal(durable,f.CharacterRows());
        }
    }

    private static async Task PartyReplacement()
    {
        await using var f=await Fixture.Create(7);var peers=await ReadyParty(f,4);uint raid=await RecruitParty(f,peers,"EPOCHPARTY");
        ushort[] uids=PartyAccounts.Take(4).Select(f.Uid).ToArray();
        for(int i=0;i<4;i++)await Manage(peers[0],0,uids[i],1,checked((ushort)(60+i)),true);
        var oldParty=SharedParty(f,uids[0]);var retired=f.Owner(PartyAccounts[1]);Check.True(f.Players.TryGetIdentity(retired,out var oldIdentity));
        long epoch=f.Account(PartyAccounts[1]).Epoch;
        var replacement=await f.OpenReady(PartyAccounts[1]);await retired.Completion.WaitAsync(f.Token);await peers[1].Closed();
        await f.Until(()=>!f.Recruiting.Snapshot.Memberships.ContainsKey(PartyAccounts[1]));
        Check.True(f.Account(PartyAccounts[1]).Epoch>epoch);Check.Equal(uids[1],f.Uid(PartyAccounts[1]));
        Check.True(SharedParty(f,uids[0]).Members.Select(member=>member.Slot).SequenceEqual(new byte[]{0,2,3}));
        AssertNoCombatParty(peers[0]);
        Check.Equal(oldParty.PartyId,SharedParty(f,uids[0]).PartyId);
        await JoinRaid(f,peers[0],replacement,PartyAccounts[1],raid,uids[0],80,4);
        await Manage(peers[0],0,uids[1],1,82,true);var current=SharedParty(f,uids[1]);
        Check.Equal(oldParty.PartyId,current.PartyId);Check.Equal(oldParty.Index,current.Index);Check.Equal(4,current.Members.Length);
        var binding=current.Members.Single(member=>member.Identity.Uid==uids[1]).Identity;Check.True(binding!=oldIdentity);
        long version=f.Recruiting.Snapshot.Version;await f.Recruiting.RetireAsync(oldIdentity,f.Token);
        await Manage(peers[0],0,uids[1],1,83,true); // ACK is a post-retirement barrier.
        Check.Equal(version,f.Recruiting.Snapshot.Version);Check.True(ReferenceEquals(current,SharedParty(f,uids[1])));
        Check.True(f.Players.IsCurrent(binding));AssertShared(f,raid,uids[0],uids[2],uids[3],uids[1]);
    }

    private static async Task SeparatePartyIndices()
    {
        await using var f=await Fixture.Create(7);var a=await f.OpenReady(PartyAccounts[0]);var b=await f.OpenReady(PartyAccounts[1]);
        ushort aid=f.Uid(PartyAccounts[0]),bid=f.Uid(PartyAccounts[1]);var first=await Create(a,f,aid,"FIRST",20);await a.OwnRaid(first.Id,1,first.Mark);
        await Manage(a,0,aid,1,21,true);var one=SharedParty(f,aid);var second=await Create(b,f,bid,"SECOND",22);await b.OwnRaid(second.Id,1,second.Mark);
        await Manage(b,0,bid,1,23,true);var two=SharedParty(f,bid);
        Check.True(first.Id!=second.Id&&one.RaidId!=two.RaidId&&one.PartyId!=two.PartyId);
        Check.True(one.Index!=two.Index,"Each channel must allocate party indices across raids, not restart each raid at one");
        AssertNoCombatParty(a);AssertNoCombatParty(b);Check.Equal(one.PartyId,SharedParty(f,aid).PartyId);
    }

    private static async Task RetiredFirstPartyUid()
    {
        await using var f=await Fixture.Create(6);var peers=await ReadyParty(f,4);uint raid=await RecruitParty(f,peers,"FIRSTUID");
        ushort[] uids=PartyAccounts.Take(4).Select(f.Uid).ToArray();
        await Manage(peers[0],0,uids[0],1,60,true);
        for(int i=1;i<4;i++)await Manage(peers[0],0,uids[i],2,checked((ushort)(60+i)),true);
        foreach(var peer in peers[1..])await Waiting(f,peer,70);
        await AutoConfirm(peers[3],uids[1],71,true);var original=SharedParty(f,uids[3]);
        var retired=f.Owner(PartyAccounts[1]);Check.True(f.Players.TryGetIdentity(retired,out var stale));
        var replacement=await f.OpenReady(PartyAccounts[1]);await retired.Completion.WaitAsync(f.Token);await peers[1].Closed();
        await f.Until(()=>!f.Recruiting.Snapshot.Memberships.ContainsKey(PartyAccounts[1]));
        var remaining=SharedParty(f,uids[3]);Check.Equal(original.PartyId,remaining.PartyId);Check.Equal(original.Index,remaining.Index);
        Check.True(remaining.Members.Select(member=>member.Slot).SequenceEqual(new byte[]{1,2}));
        await AutoConfirm(peers[3],uids[1],72,false);await AutoConfirm(peers[3],uids[2],73,true);
        await AutoConfirm(replacement,uids[2],74,false);
        await JoinRaid(f,peers[0],replacement,PartyAccounts[1],raid,uids[0],80,4);
        await Manage(peers[0],0,uids[1],2,82,true);await Waiting(f,replacement,83);
        var current=SharedParty(f,uids[1]);Check.Equal(original.PartyId,current.PartyId);Check.Equal((byte)0,current.Members.Single(member=>member.Identity.Uid==uids[1]).Slot);
        // Reusing a vacated slot does not restore the retired UID's old
        // firstCollected position: the actual current raid roster orders it last.
        await AutoConfirm(peers[3],uids[1],84,false);await AutoConfirm(peers[3],uids[2],85,true);
        await AutoConfirm(replacement,uids[2],86,true);long version=f.Recruiting.Snapshot.Version;
        await f.Recruiting.RetireAsync(stale,f.Token);await AutoConfirm(peers[3],uids[2],87,true);
        Check.Equal(version,f.Recruiting.Snapshot.Version);Check.True(ReferenceEquals(current,SharedParty(f,uids[1])));
    }

    private static LocalSharedRaidParty SharedParty(Fixture f,ushort uid)=>f.Recruiting.Snapshot.Parties.Values.Single(party=>party.Members.Any(member=>member.Identity.Uid==uid));

    private static async Task Manage(Peer peer,uint action,uint uid,uint value,ushort sequence,bool accepted)
    {
        byte[] body=new byte[12];BinaryPrimitives.WriteUInt32LittleEndian(body,action);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),uid);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),value);int mark=peer.Mark;await peer.Send(661,body,sequence);
        Check.Bytes(accepted?[1]:[0,0,0],(await peer.Wait(p=>p.Class==1&&p.Opcode==661&&p.Sequence==sequence,mark)).Packet.Body);
    }
    private static async Task Waiting(Fixture f,Peer peer,ushort sequence)
    {
        var rule=(f.SharedTcp?.ActualLobbies??new Catalog()).Get(f.Type)!;var point=rule.WaitingPoint;byte[] body=new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(body,point.Town);body[4]=checked((byte)point.Area);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5),point.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),point.Y);body[9]=point.Direction;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10),rule.RecruitingPoint.Town);body[14]=checked((byte)rule.RecruitingPoint.Area);
        int mark=peer.Mark;await peer.Send(36,body,sequence);await peer.Wait(p=>p.Class==0&&p.Opcode==23&&p.Sequence==sequence,mark);
        await peer.Wait(p=>p.Class==0&&p.Opcode==24&&p.Sequence==sequence,mark);
    }
    private static byte[] NativePartyBody(byte group)
    {
        byte[] title=Encoding.ASCII.GetBytes($"Party : {group}"),body=new byte[19+title.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),(uint)title.Length);title.CopyTo(body,6);int at=6+title.Length;
        body[at++]=4;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at),uint.MaxValue);at+=4;body[at]=5;body[^1]=7;return body;
    }
    private static async Task NativePartyCreate(Peer peer,byte group,ushort sequence,bool accepted)
    {
        int mark=peer.Mark;await peer.Send(12,NativePartyBody(group),sequence);
        Check.Bytes(accepted?[1]:[0,0,0],(await peer.Wait(p=>p.Class==1&&p.Opcode==12&&p.Sequence==sequence,mark)).Packet.Body);
    }
    private static async Task AutoConfirm(Peer peer,ushort target,ushort sequence,bool accepted)
    {
        byte[] body=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(body,target);int mark=peer.Mark;await peer.Send(11,body,sequence);
        var packet=(await peer.Wait(p=>p.Class==1&&p.Opcode==11&&p.Sequence==sequence,mark)).Packet;Check.Equal(4,packet.Body.Length);
        var reader=new PacketReader(packet.Body);Check.Equal(accepted?(byte)1:(byte)0,reader.U8());
        Check.Equal(accepted?target:(ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());reader.End();
    }
    private static async Task LeaveParty(Peer peer,ushort sequence)
    {
        int mark=peer.Mark;await peer.Send(13,new byte[4],sequence);
        Check.Bytes([1],(await peer.Wait(p=>p.Class==1&&p.Opcode==13&&p.Sequence==sequence,mark)).Packet.Body);
    }

    private sealed record PartyMember(byte Slot,ushort Uid);
    private sealed record PartyNotice(ushort Index,byte Group,byte Channel,byte Kind,string Title,byte Capacity,uint Dungeon,byte Difficulty,PartyMember[] Members)
    {public byte LeaderSlot {get;init;}}
    private static PartyNotice ReadParty(byte[] body)
    {
        var reader=new PacketReader(body);Check.Equal((ushort)1,reader.U16());Check.Equal((ushort)9999,reader.U16());ushort index=reader.U16();
        Check.True(index>0);byte group=reader.U8(),channel=reader.U8();Check.Equal((byte)0,reader.U8());byte kind=reader.U8();
        Check.Equal((byte)0,reader.U8());Check.Equal((byte)0,reader.U8());
        if(kind==3){reader.End();return new(index,group,channel,kind,"",0,0,0,[]);}
        Check.Equal((byte)0,kind);Check.Equal((byte)0,reader.U8());byte style=reader.U8();Check.Equal((byte)0,style);
        string title=Encoding.ASCII.GetString(reader.Block(255));Check.Equal((byte)0,reader.U8());byte capacity=reader.U8();
        uint dungeon=reader.U32();byte difficulty=reader.U8();Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());
        Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Bytes(new byte[4],reader.Raw(4).ToArray());
        Check.Equal(0U,reader.U32());Check.Bytes(new byte[5],reader.Raw(5).ToArray());int count=reader.U8();Check.True(count is >0 and <=4);
        var members=new PartyMember[count];
        for(int i=0;i<count;i++)
        {
            byte slot=reader.U8();ushort uid=reader.U16();Check.True(slot<4&&uid>0);
            // All members belong to the already known same-channel branch.
            Check.Bytes(new byte[6],reader.Raw(6).ToArray());Check.Equal(0U,reader.U32());members[i]=new(slot,uid);
        }
        Check.Equal(count,members.Select(member=>member.Slot).Distinct().Count());Check.Equal(count,members.Select(member=>member.Uid).Distinct().Count());
        Check.Equal((byte)0,reader.U8()); // no foreign-channel member section
        Check.Equal((byte)0,reader.U8());byte leaderSlot=reader.U8();
        Check.True(members.Any(member=>member.Slot==leaderSlot),"Native party leader must name a surviving actual physical slot");
        Check.Bytes(new byte[8],reader.Raw(8).ToArray()); // remaining common post fields and semiRaidType
        Check.Equal(0U,reader.U32()); // pair count
        Check.Equal((byte)0,reader.U8()); // extra-member count
        reader.End();Check.Equal(74+13*(count-1)+Encoding.ASCII.GetByteCount(title),body.Length);
        return new(index,group,channel,kind,title,capacity,dungeon,difficulty,members){LeaderSlot=leaderSlot};
    }
    private static void AssertParty(PartyNotice actual,ushort index,int channel,string title,uint dungeon,byte difficulty,(byte Slot,ushort Uid)[] expected)
    {
        Check.Equal(index,actual.Index);Check.Equal((byte)0,actual.Group);Check.Equal(checked((byte)channel),actual.Channel);Check.Equal((byte)0,actual.Kind);
        Check.Equal(title,actual.Title);Check.Equal((byte)4,actual.Capacity);Check.Equal(dungeon,actual.Dungeon);Check.Equal(difficulty,actual.Difficulty);
        Check.Equal(expected.Length,actual.Members.Length);
        for(int i=0;i<expected.Length;i++){Check.Equal(expected[i].Slot,actual.Members[i].Slot);Check.Equal(expected[i].Uid,actual.Members[i].Uid);}
    }
    private static async Task<PartyNotice> SamePartyNotices(Fixture f,Peer[] peers,ushort[] uids,int[] marks,ushort index,string title,uint dungeon,byte difficulty)
    {
        byte[]? bytes=null;PartyNotice? result=null;
        for(int i=0;i<peers.Length;i++)
        {
            var received=await peers[i].Wait(p=>p.Class==0&&p.Opcode==9&&ReadParty(p.Body) is {Kind:0} party&&party.Index==index&&party.Members.Length==uids.Length,marks[i]);
            result=ReadParty(received.Packet.Body);if(bytes is null)bytes=received.Packet.Body;else Check.Bytes(bytes,received.Packet.Body);
            Check.True(result.Members.Select(member=>member.Uid).SequenceEqual(uids));
            AssertParty(result,index,f.Channel,title,dungeon,difficulty,result.Members.Select(member=>(member.Slot,member.Uid)).ToArray());
            ushort self=uids[i];foreach(ushort uid in uids.Where(uid=>uid!=self))
            {
                var cached=peers[i].History().Where(item=>item.Index<received.Index&&IsMode0(item.Packet,uid)).LastOrDefault();
                Check.True(cached is not null,$"Real peer {self} needs cached same-channel UID {uid} before complete N9");Check.Equal(uid,ReadMode0(cached!.Packet.Body).Uid);
            }
        }
        return result!;
    }
}

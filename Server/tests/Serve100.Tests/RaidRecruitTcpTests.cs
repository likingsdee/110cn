using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Isolated MySQL, signed launch admission and loopback TLS. ActualPreyClear uses the configured
// PVF for stage, dungeon and reward rules; the other recruit cases use synthetic catalog inputs.
internal static partial class RaidRecruitTcpTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        foreach(var test in BiddingCases())yield return test;
        yield return("Prey recruitment search answers native C825 with the live N743 page",RecruitSearch);
        yield return("Actual Prey normal lone leader advances both phases and claims the final reward once",ActualPreyClear);
        yield return("Actual Prey Guide native create single ticket two phases and one permanent reward",()=>ActualPreyClearMode(LocalRaidMode.Guide));
        yield return("Actual Siroco Guide single leader advances both phases and claims each reward once",()=>ActualRaidRun(6,67,LocalRaidMode.Guide));
        yield return("Siroco guide switches the same character from native channel 67 to 68, starts once and clears both phases",()=>ActualRaidRun(6,68,LocalRaidMode.Guide));
        yield return("Ozma guide switches the same character from native channel 76 to 78, starts once and enters its first dungeon",()=>ActualRaidRun(7,78,LocalRaidMode.Guide));
        yield return("Ozma Guide active reconnect can enter the waiting room and leave to start a new raid",
            ()=>ActualRaidRun(7,78,LocalRaidMode.Guide,reconnectFromDungeon:true));
        yield return("Ozma guide wounded throne solo retreat returns once without clearing",()=>ActualRaidRun(7,78,LocalRaidMode.Guide,(f,leader,clock,_)=>CheckOzmaThroneReturn(f,leader,clock,wipe:false)));
        yield return("Ozma guide wounded throne solo wipe returns once at its twenty second deadline",()=>ActualRaidRun(7,78,LocalRaidMode.Guide,(f,leader,clock,_)=>CheckOzmaThroneReturn(f,leader,clock,wipe:true)));
        yield return("Ozma Guide throne portal TCP crosses both source-backed rooms",()=>ActualRaidRun(7,78,LocalRaidMode.Guide,(f,leader,_,sequence)=>ActualOzmaGuideWarpTcp(f,leader,sequence)));
        yield return("Ozma Guide reconnect restores a pending final result without another grant",()=>ActualRaidRun(7,78,LocalRaidMode.Guide,(f,leader,_,sequence)=>ActualOzmaGuideWarpTcp(f,leader,sequence),reconnectAtFinal:true));
        yield return("Siroco normal stage timeout notifies waiting player and restores recruiting town",()=>ActualRaidRun(6,67,LocalRaidMode.Normal,timeoutAfterReturn:true));
        yield return("Ozma normal stage timeout notifies fighting player and restores recruiting town",()=>ActualRaidRun(7,76,LocalRaidMode.Normal,timeoutAfterReturn:false));
        yield return("Ozma normal starts once on native channel 76 and enters its first dungeon",()=>ActualRaidRun(7,76,LocalRaidMode.Normal));
        yield return("Ozma normal solo dead leader can explicitly retreat to town",()=>ActualRaidRun(7,76,LocalRaidMode.Normal,firstRoomExit:OzmaFirstRoomExit.FallenRetreat));
        yield return("Ozma normal solo dead leader returns to town at the source deadline",()=>ActualRaidRun(7,76,LocalRaidMode.Normal,firstRoomExit:OzmaFirstRoomExit.Wipe));
        yield return("Raid native relay routes live UDP and TCP only within the current Siroco combat party",()=>NativeRaidRelay(6));
        yield return("Raid native relay routes live UDP and TCP only within the current Ozma combat party",()=>NativeRaidRelay(7));
        foreach(var test in SharedRuntimeTcpCases())yield return test;
        foreach(byte type in new byte[]{3,6,7})
        {
            byte selected=type;
            yield return($"Raid recruit real TLS signed launch TCP type{selected} shares list approves two real UIDs and preserves channel indices",()=>RoundTrip(selected));
        }
        yield return("Raid recruit real TLS signed launch TCP replaced pending epoch cannot be approved until a fresh application",ReplacedPending);
        yield return("Raid recruit real TLS signed launch TCP member disconnect removes the real binding and keeps leader roster current",DisconnectedMember);
        yield return("Raid recruit real TLS signed launch TCP receiver deadline closes unread leader completes queued receipts and preserves applicant",UnreadLeaderTimeout);
    }

    private const uint Summary=0x89ABCDEF;
    private const ushort Auxiliary=0x8001;

    private static async Task RoundTrip(byte type)
    {
        await using var lobbyParties=type==3?new LocalPartyWorld(8):null;
        await using var f=await Fixture.Create(type,lobbyParties:lobbyParties);
        var a=await f.OpenReady("cloud:201");var b=await f.OpenReady("cloud:202");var c=await f.OpenReady("cloud:203");
        ushort aid=f.Uid("cloud:201"),bid=f.Uid("cloud:202"),cid=f.Uid("cloud:203");
        Check.True(aid!=bid&&aid!=cid&&bid!=cid,"PrepareCreate must allocate three real globally distinct character UIDs");
        string durable=f.CharacterRows();
        if(type==3)
        {
            foreach(var (observer,other) in new[]{(a,bid),(b,aid)})
            {
                var arrived=await observer.Wait(p=>p.Class==0&&p.Opcode==23&&BinaryPrimitives.ReadUInt16LittleEndian(p.Body)==other);
                Check.Equal(59u,BinaryPrimitives.ReadUInt32LittleEndian(arrived.Packet.Body.AsSpan(2)));
                Check.Equal((byte)1,arrived.Packet.Body[6]);
            }
            foreach(ushort opcode in new ushort[]{35,623})
            {
                ushort x=opcode==35?(ushort)821:(ushort)822;
                var body=new PacketWriter().U16(x).U16(200).U8(5).U16(135);
                if(opcode==623)body.U8(3).U16(0).U8(0).U16(0);
                int beforeMove=b.Mark;
                await a.Send(opcode,body.Bytes(),opcode==35?(ushort)14:(ushort)15);
                var position=LocalEntryPackets.Position(aid,x,200,5);
                await b.Wait(p=>p.Class==0&&p.Opcode==22&&p.Body.SequenceEqual(position),beforeMove);
            }
        }
        if(type is 3 or 7)
        {
            long beforeVersion=f.Recruiting.Snapshot.Version;
            await CheckNearbyMenu(a,bid,16,true);
            await CheckNearbyMenu(a,aid,17,false);
            Check.Equal(beforeVersion,f.Recruiting.Snapshot.Version);Check.Equal(0,f.Recruiting.Snapshot.Pending.Count);
            Check.Equal(durable,f.CharacterRows());
        }
        var created=await Create(a,f,aid,"ALPHA",20);
        var searchReady=a.History().Where(row=>row.Packet.Class==0&&row.Packet.Opcode==1220).ToArray();
        Check.True(searchReady.Length==1,"Raid channel entry must initialize the native search clock exactly once");
        Check.Bytes([0],searchReady[0].Packet.Body);
        var createAck=a.History().Single(row=>row.Index>=created.Mark&&row.Packet.Class==1&&row.Packet.Opcode==656&&row.Packet.Sequence==20);
        var beforeAck=a.History().Where(row=>row.Index>=created.Mark&&row.Index<createAck.Index&&row.Packet.Class==0&&row.Packet.Opcode==578)
            .Select(row=>row.Packet.Body).ToArray();
        Check.True(beforeAck.Length==1&&BinaryPrimitives.ReadUInt32LittleEndian(beforeAck[0])==created.Id
            &&BinaryPrimitives.ReadUInt32LittleEndian(beforeAck[0].AsSpan(4))==0,"The full own raid must reach the creator before the success reply opens its window");
        var ownA=await a.OwnRaid(created.Id,1,created.Mark);
        Check.Equal(0U,ownA.Action);AssertMetadata(ownA.Metadata!,created.Id,type,"ALPHA",aid,"RecruitAlice");
        AssertMembers(ownA.Members,[(aid,"RecruitAlice")]);
        var listed=await b.Directory(rows=>rows.Length==1&&rows[0].Metadata.Id==created.Id&&rows[0].Count==1);
        AssertMetadata(listed[0].Metadata,created.Id,type,"ALPHA",aid,"RecruitAlice");

        // Valid complete envelopes still require the exact leader and a real pending request.
        long version=f.Recruiting.Snapshot.Version;
        await Approve(a,bid,21,false);await Approve(b,cid,22,false);await Approve(a,ushort.MaxValue,23,false);
        Check.Equal(version,f.Recruiting.Snapshot.Version);AssertShared(f,created.Id,aid);
        await Apply(c,ushort.MaxValue,24,false);Check.Equal(version,f.Recruiting.Snapshot.Version);
        Check.Equal(0,f.Recruiting.Snapshot.Pending.Count);

        int aBefore=a.Mark,bBefore=b.Mark;
        await Apply(b,aid,30,true);
        var requested=await a.Wait(p=>p.Class==0&&p.Opcode==7,aBefore);
        AssertRequested(requested.Packet.Body,type,bid);
        var peerInfo=a.History().Where(item=>item.Index>=aBefore&&item.Index<requested.Index&&IsMode0(item.Packet,bid))
            .Select(item=>ReadMode0(item.Packet.Body)).Single();
        Check.Equal("RecruitBob",peerInfo.Name);Check.Equal(f.Channel,(int)peerInfo.Channel);
        Check.Equal((byte)100,peerInfo.Level);Check.Equal((ushort)peerInfo.TownPercent,ReadRequestedPercent(requested.Packet.Body));
        Check.Equal(LocalEntryModule.View(f.Account("cloud:202").Selected!).Stats[84],peerInfo.TownPercent);
        Check.True(peerInfo.TownPercent>0,"N7 wordB must carry the real town condition, not an opaque zero");
        Check.Equal(1,f.Recruiting.Snapshot.Pending.Count);
        // Nonleader approval cannot consume someone else's pending application.
        version=f.Recruiting.Snapshot.Version;await Approve(c,bid,31,false);
        Check.Equal(version,f.Recruiting.Snapshot.Version);Check.Equal(1,f.Recruiting.Snapshot.Pending.Count);

        await Approve(a,bid,32,true);
        var ownB=await b.OwnRaid(created.Id,2,bBefore);Check.Equal(0U,ownB.Action);
        AssertMetadata(ownB.Metadata!,created.Id,type,"ALPHA",aid,"RecruitAlice");
        AssertMembers(ownB.Members,[(aid,"RecruitAlice"),(bid,"RecruitBob")]);
        var changedA=await a.OwnRaid(created.Id,2,aBefore);
        Check.True(changedA.Action is 0 or 3,"Known leader may receive a roster update, new applicant requires full creation");
        var metadataA=changedA.Metadata??ownA.Metadata!;
        AssertMetadata(metadataA,created.Id,type,"ALPHA",aid,"RecruitAlice");
        AssertMembers(changedA.Members,[(aid,"RecruitAlice"),(bid,"RecruitBob")]);
        foreach(var peer in new[]{a,b})
        {
            var rows=await peer.Directory(rows=>rows.Length==1&&rows[0].Metadata.Id==created.Id&&rows[0].Count==2);
            AssertMetadata(rows[0].Metadata,created.Id,type,"ALPHA",aid,"RecruitAlice");
        }
        AssertShared(f,created.Id,aid,bid);Check.Equal(0,f.Recruiting.Snapshot.Pending.Count);

        // Approval replay is a successful read of the original fact, never a third member.
        version=f.Recruiting.Snapshot.Version;await Approve(a,bid,33,true);
        Check.Equal(version,f.Recruiting.Snapshot.Version);AssertShared(f,created.Id,aid,bid);
        Check.Equal(1,a.History().Count(item=>item.Packet.Class==0&&item.Packet.Opcode==7&&item.Packet.Body[2]==10));
        var second=await Create(c,f,cid,"CHARLIE",40);Check.True(second.Id!=created.Id);
        Check.Equal((ushort)((ushort)created.Id+1),(ushort)second.Id);
        var ownC=await c.OwnRaid(second.Id,1,second.Mark);Check.Equal(0U,ownC.Action);
        AssertMetadata(ownC.Metadata!,second.Id,type,"CHARLIE",cid,"RecruitCarol");
        AssertMembers(ownC.Members,[(cid,"RecruitCarol")]);
        var directory=await b.Directory(rows=>rows.Length==2&&rows.Any(row=>row.Metadata.Id==second.Id));
        Check.True(directory.Select(row=>row.Metadata.Id).SequenceEqual(new[]{created.Id,second.Id}));
        Check.Equal((byte)2,directory[0].Count);Check.Equal((byte)1,directory[1].Count);
        AssertMetadata(directory[1].Metadata,second.Id,type,"CHARLIE",cid,"RecruitCarol");
        AssertShared(f,created.Id,aid,bid);AssertShared(f,second.Id,cid);
        Check.Equal(durable,f.CharacterRows());await f.AssertNoOrphanedCharactersAsync();
        if(type==7)
        {
            await Manage(a,0,bid,1,41,true);
            await Waiting(f,a,42);await Waiting(f,b,43);await Waiting(f,c,44);
            await CheckNearbyMenu(a,bid,45,true);
            await CheckNearbyMenu(c,bid,46,false);
        }
    }

    private static async Task CheckNearbyMenu(Peer viewer,ushort target,ushort sequence,bool accepted,ushort partyIndex=ushort.MaxValue)
    {
        int mark=viewer.Mark;
        await viewer.Send(10,new PacketWriter().U16(target).U8(15).U32(0).U16(0).U32(0).Bytes(),sequence);
        var ack=await viewer.Wait(p=>p.Class==1&&p.Opcode==10&&p.Sequence==sequence,mark);
        Check.Bytes(accepted?[1]:[0,0,0,15],ack.Packet.Body);
        if(accepted)
        {
            var menu=await viewer.Wait(p=>p.Class==0&&p.Opcode==7&&p.Body.Length==9&&p.Body[2]==15,mark);
            Check.True(ack.Index<menu.Index);
            Check.Bytes(new PacketWriter().U16(target).U8(15).U32(0).U16(partyIndex).Bytes(),menu.Packet.Body);
        }
    }

    private static async Task ReplacedPending()
    {
        await using var f=await Fixture.Create(7);var a=await f.OpenReady("cloud:201");var old=await f.OpenReady("cloud:202");
        ushort aid=f.Uid("cloud:201"),bid=f.Uid("cloud:202");var created=await Create(a,f,aid,"EPOCH",20);
        await a.OwnRaid(created.Id,1,created.Mark);await old.Directory(rows=>rows.Length==1);
        int requestMark=a.Mark;await Apply(old,aid,30,true);await a.Wait(p=>p.Class==0&&p.Opcode==7,requestMark);
        var retired=f.Owner("cloud:202");long epoch=f.Account("cloud:202").Epoch;
        var replacement=await f.OpenReady("cloud:202");
        await retired.Completion.WaitAsync(f.Token);await old.Closed();
        Check.True(f.Account("cloud:202").Epoch>epoch);Check.Equal(bid,f.Account("cloud:202").Selected!.Id);
        await f.Until(()=>!f.Recruiting.Snapshot.Pending.ContainsKey("cloud:202"));
        long version=f.Recruiting.Snapshot.Version;await Approve(a,bid,31,false);
        Check.Equal(version,f.Recruiting.Snapshot.Version);AssertShared(f,created.Id,aid);
        Check.True(!f.Recruiting.Snapshot.Memberships.ContainsKey("cloud:202"));
        int fresh=a.Mark;await Apply(replacement,aid,32,true);var notification=await a.Wait(p=>p.Class==0&&p.Opcode==7,fresh);
        AssertRequested(notification.Packet.Body,7,bid);
        await Approve(a,bid,33,true);var joined=await replacement.OwnRaid(created.Id,2);
        Check.Equal(0U,joined.Action);AssertMembers(joined.Members,[(aid,"RecruitAlice"),(bid,"RecruitBob")]);
        AssertShared(f,created.Id,aid,bid);
        Check.Equal(2,a.History().Count(item=>item.Packet.Class==0&&item.Packet.Opcode==7&&item.Packet.Body[2]==10));
    }

    private static async Task DisconnectedMember()
    {
        await using var f=await Fixture.Create(6);var a=await f.OpenReady("cloud:201");var b=await f.OpenReady("cloud:202");
        ushort aid=f.Uid("cloud:201"),bid=f.Uid("cloud:202");var created=await Create(a,f,aid,"DISCONNECT",20);
        await a.OwnRaid(created.Id,1,created.Mark);await b.Directory(rows=>rows.Length==1);
        int before=a.Mark;await Apply(b,aid,30,true);await a.Wait(p=>p.Class==0&&p.Opcode==7,before);await Approve(a,bid,31,true);
        await b.OwnRaid(created.Id,2);await a.OwnRaid(created.Id,2,before);AssertShared(f,created.Id,aid,bid);
        var retired=f.Owner("cloud:202");before=a.Mark;b.Disconnect();
        await retired.Completion.WaitAsync(f.Token);
        var roster=await a.OwnRaid(created.Id,1,before);AssertMembers(roster.Members,[(aid,"RecruitAlice")]);
        var list=await a.Directory(rows=>rows.Length==1&&rows[0].Count==1,before);
        AssertMetadata(list[0].Metadata,created.Id,6,"DISCONNECT",aid,"RecruitAlice");AssertShared(f,created.Id,aid);
        Check.True(!f.Recruiting.Snapshot.Memberships.ContainsKey("cloud:202"));Check.Equal(0,f.Recruiting.Snapshot.Pending.Count);
        long version=f.Recruiting.Snapshot.Version;await Approve(a,bid,32,false);Check.Equal(version,f.Recruiting.Snapshot.Version);
        var reconnect=await f.OpenReady("cloud:202");await reconnect.Directory(rows=>rows.Length==1&&rows[0].Count==1);
        Check.True(!f.Recruiting.Snapshot.Memberships.ContainsKey("cloud:202"));
        // Closing the leader dissolves its raid and cleans all pending identities.
        var leader=f.Owner("cloud:201");before=reconnect.Mark;a.Disconnect();await leader.Completion.WaitAsync(f.Token);
        await reconnect.Directory(rows=>rows.Length==0,before);
        Check.Equal(0,f.Recruiting.Snapshot.Raids.Count);Check.Equal(0,f.Recruiting.Snapshot.Memberships.Count);
        Check.Equal(0,f.Recruiting.Snapshot.Pending.Count);
    }

    private static async Task UnreadLeaderTimeout()
    {
        await using var f=await Fixture.Create(6,TimeSpan.FromMilliseconds(200));
        var a=await f.OpenReady("cloud:201",receiveBufferSize:1024);var b=await f.OpenReady("cloud:202");
        ushort aid=f.Uid("cloud:201"),bid=f.Uid("cloud:202");var created=await Create(a,f,aid,"TIMEOUT",20);
        await a.OwnRaid(created.Id,1,created.Mark);await b.Directory(rows=>rows.Length==1);
        var leader=f.Owner("cloud:201");Check.True(f.Players.TryGetIdentity(leader,out var identity));
        Check.True(f.Players.TryGetIdentity(f.Owner("cloud:202"),out var applicant));
        Task? blocked=null,queued=null;Task<Received>? reply=null;
        try
        {
            // End only the client receive pump. The authenticated socket remains
            // connected; no diagnostic gate or synthetic blocking sender is used.
            await a.StopReading();
            byte[] large=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1800,0,new byte[WireRules.MaximumFrameBytes-16]);
            for(int i=0;i<8;i++)
            {
                var send=f.Players.SendCompletedAsync(identity,large,f.Token).AsTask();
                if(await Task.WhenAny(send,Task.Delay(50,f.Token))!=send){blocked=send;break;}
                await send;
            }
            Check.True(blocked is not null,"At most eight bounded 1MiB frames must encounter real unread-socket backpressure");
            int sent=f.Log.Count("Sent",1800);await Task.Delay(100,f.Token);
            Check.True(!blocked!.IsCompleted,"A real large-frame receipt must remain pending before applying");
            Check.Equal(sent,f.Log.Count("Sent",1800));Check.True(f.Log.Count("Sending",1800)>sent);
            queued=f.Players.SendCompletedAsync(identity,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1801,0,[1,2,3]),f.Token).AsTask();
            await f.Until(()=>f.Log.Count("SendEnqueued",1801)==1);Check.True(!queued.IsCompleted);
            long closedBefore=f.Server.ClosedConnections;int mark=b.Mark;
            byte[] request=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(request,aid);request[2]=10;
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(3),Summary);BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(7),Auxiliary);
            await b.Send(10,request,30);reply=b.Wait(p=>p.Class==1&&p.Opcode==10&&p.Sequence==30,mark);
            // Sticky enqueue evidence cannot disappear like an intermediate
            // pending membership or ClosingConnections count during cleanup.
            await f.Until(()=>f.Log.RequestedInfo(leader.Id)>0);
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(f.Token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    while(!(blocked.IsCompleted&&queued.IsCompleted&&leader.Completion.IsCompleted&&f.Server.ClosedConnections>closedBefore))
                        await Task.Delay(10,deadline.Token);
                }
                catch(OperationCanceledException error)
                {throw new InvalidOperationException("Receiver sendTimeout did not close the unread leader and settle actual TCP receipts",error);}
            }
            await FailedReceipt(blocked);await FailedReceipt(queued);
            Check.True(!f.Players.IsCurrent(identity));Check.True(f.Players.IsCurrent(applicant));
            Check.Bytes([0,0,0,10],(await reply.WaitAsync(TimeSpan.FromSeconds(2))).Packet.Body);
            mark=b.Mark;await b.Send(120,[],31);Check.Bytes([0,0],(await b.Wait(p=>p.Class==1&&p.Opcode==120&&p.Sequence==31,mark)).Packet.Body);
            await f.Until(()=>f.Recruiting.Snapshot.Raids.Count==0&&f.Recruiting.Snapshot.Pending.Count==0);
            var recovered=await Create(b,f,bid,"RECOVERED",32);await b.OwnRaid(recovered.Id,1,recovered.Mark);AssertShared(f,recovered.Id,bid);
            Check.Equal(0,f.Log.Count("Sent",1801));
        }
        finally
        {
            // RED cleanup actively closes the unread peer only after observing
            // the receiver's failed deadline, so the blocked production send and
            // queued receipts cannot outlive this test or prevent StopAsync join.
            a.Disconnect();
            foreach(var task in new Task?[]{blocked,queued,reply})
                if(task is not null)try {await task.WaitAsync(TimeSpan.FromSeconds(3));}catch(Exception error) when(error is not TimeoutException) { }
        }
    }
    private static async Task FailedReceipt(Task receipt)
    {
        try {await receipt.WaitAsync(TimeSpan.FromSeconds(2));}
        catch(Exception error) when(error is not TimeoutException){return;}
        throw new InvalidOperationException("The unread leader's receipt unexpectedly succeeded");
    }

    private static async Task<(uint Id,int Mark)> Create(Peer peer,Fixture f,ushort leader,string title,ushort sequence,LocalRaidMode mode=LocalRaidMode.Normal)
    {
        int mark=peer.Mark;byte[] text=Encoding.ASCII.GetBytes(title),body=new byte[9+text.Length];body[0]=f.Type;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),(uint)text.Length);text.CopyTo(body,5);body[^4]=mode==LocalRaidMode.Guide?(byte)1:(byte)0;body[^1]=5;
        await peer.Send(656,body,sequence);var ack=(await peer.Wait(p=>p.Class==1&&p.Opcode==656&&p.Sequence==sequence,mark)).Packet;
        var reader=new PacketReader(ack.Body);Check.Equal((byte)1,reader.U8());uint id=reader.U32();reader.End();
        Check.Equal(f.Channel,(int)((id>>16)&255));Check.Equal(0U,id>>24);Check.True((ushort)id>0);
        Check.Equal(leader,f.Recruiting.Snapshot.Raids.Values.Single(raid=>raid.Index==(ushort)id).Leader.Uid);return(id,mark);
    }
    private static async Task Apply(Peer peer,ushort leader,ushort sequence,bool accepted)
    {
        byte[] body=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(body,leader);body[2]=10;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),Summary);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),Auxiliary);
        int mark=peer.Mark;await peer.Send(10,body,sequence);var ack=(await peer.Wait(p=>p.Class==1&&p.Opcode==10&&p.Sequence==sequence,mark)).Packet;
        Check.Bytes(accepted?[1]:[0,0,0,10],ack.Body);
    }
    private static async Task Approve(Peer peer,ushort applicant,ushort sequence,bool accepted)
    {
        byte[] body=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(body,applicant);body[2]=10;
        int mark=peer.Mark;await peer.Send(11,body,sequence);var ack=(await peer.Wait(p=>p.Class==1&&p.Opcode==11&&p.Sequence==sequence,mark)).Packet;
        var reader=new PacketReader(ack.Body);Check.Equal(accepted?(byte)1:(byte)0,reader.U8());
        Check.Equal(accepted?applicant:(ushort)0,reader.U16());Check.Equal((byte)10,reader.U8());reader.End();
    }
    private static void AssertShared(Fixture f,uint id,params ushort[] members)
    {
        var raid=f.Recruiting.Snapshot.Raids.Values.Single(raid=>raid.Index==(ushort)id&&raid.ChannelId==f.Channel);
        Check.True(raid.Members.Select(member=>member.Identity.Uid).SequenceEqual(members));Check.Equal(members[0],raid.Leader.Uid);
        foreach(ushort uid in members)
        {
            var identity=raid.Members.Single(member=>member.Identity.Uid==uid).Identity;
            Check.True(f.Players.IsCurrent(identity));Check.Equal(raid.RaidId,f.Recruiting.Snapshot.Memberships[identity.Account].RaidId);
        }
    }
    private static ushort ReadRequestedPercent(byte[] body)=>BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9));
    private static void AssertRequested(byte[] body,byte type,ushort applicant)
    {
        Check.Equal(type==7?16:13,body.Length);var reader=new PacketReader(body);
        Check.Equal(applicant,reader.U16());Check.Equal((byte)10,reader.U8());Check.Equal(Summary,reader.U32());
        Check.Equal(Auxiliary,reader.U16());Check.Equal((ushort)100,reader.U16());Check.Equal((ushort)0,reader.U16());
        if(type==7)Check.Bytes(new byte[3],reader.Raw(3).ToArray());reader.End();
    }

    private sealed record Member(ushort Uid,string Name,byte Job,byte Grow,byte Level,byte Group,byte Slot);
    private sealed record Metadata(uint Id,string Title,byte Type,Member Leader);
    private sealed record ListRow(Metadata Metadata,byte Count);
    private sealed record Modification(uint Id,uint Action,Metadata? Metadata,Member[] Members);
    // Independent field walk of the matching native grammar. Expected wire data
    // is never produced by LocalRaidPackets or LocalRaidRecruitPackets builders.
    private static Member ReadMember(ref PacketReader reader,ushort expectedLocation=ushort.MaxValue)
    {
        ushort uid=reader.U16();Check.True(uid>0);Check.Equal((byte)0,reader.U8());string name=Encoding.ASCII.GetString(reader.Block(255));
        byte job=reader.U8(),grow=reader.U8(),group=reader.U8();Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());
        Check.Equal((byte)255,reader.U8());byte level=reader.U8();Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());
        Check.Equal((ushort)0,reader.U16());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());
        Check.Equal(0,reader.Block(16).Length);byte slot=reader.U8();Check.Equal(expectedLocation,reader.U16());Check.Equal(0U,reader.U32());
        Check.Equal(0U,reader.U32()); // no synthetic history key/value pairs
        Check.Equal((byte)0,reader.U8());Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());
        Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());
        Check.Bytes(new byte[3],reader.Raw(3).ToArray());Check.Equal(0U,reader.U32());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());
        return new(uid,name,job,grow,level,group,slot);
    }
    private static Metadata ReadMetadata(ref PacketReader reader,bool guide=false)
    {
        uint id=reader.U32();string title=Encoding.ASCII.GetString(reader.Block(255));byte type=reader.U8();
        Check.Equal((byte)0,reader.U8());Check.Equal((byte)255,reader.U8());Check.Equal(0U,reader.U32());
        Check.Equal(guide?(byte)1:(byte)0,reader.U8());Check.Bytes(new byte[7],reader.Raw(7).ToArray());Check.Equal((byte)5,reader.U8());Check.Bytes(new byte[3],reader.Raw(3).ToArray());
        return new(id,title,type,ReadMember(ref reader));
    }
    private static ListRow[] ReadDirectory(byte[] body)
    {
        var reader=new PacketReader(body);uint count=reader.U32();Check.True(count<=8,"Synthetic fixture has at most three raids");
        var rows=new ListRow[count];for(int i=0;i<rows.Length;i++)rows[i]=new(ReadMetadata(ref reader),reader.U8());reader.End();return rows;
    }
    private static Modification ReadModification(byte[] body,bool guide=false)
    {
        var reader=new PacketReader(body);uint id=reader.U32(),action=reader.U32();Metadata? metadata=null;Member[] members=[];
        if(action is 0 or 2){metadata=ReadMetadata(ref reader,guide);Check.Equal(id,metadata.Id);}
        if(action is 0 or 3){int count=reader.U8();Check.True(count is >0 and <=16);members=new Member[count];for(int i=0;i<count;i++)members[i]=ReadMember(ref reader);}
        Check.True(action<=3,"Only recruiting create/remove/metadata/roster actions are expected");reader.End();return new(id,action,metadata,members);
    }
    private static void AssertMetadata(Metadata metadata,uint id,byte type,string title,ushort leader,string name)
    {
        Check.Equal(id,metadata.Id);Check.Equal(type,metadata.Type);Check.Equal(title,metadata.Title);
        AssertMembers([metadata.Leader],[(leader,name)]);
    }
    private static void AssertMembers(Member[] actual,(ushort Uid,string Name)[] expected)
    {
        Check.Equal(expected.Length,actual.Length);Check.Equal(actual.Length,actual.Select(member=>member.Uid).Distinct().Count());
        for(int i=0;i<expected.Length;i++)
        {Check.Equal(expected[i].Uid,actual[i].Uid);Check.Equal(expected[i].Name,actual[i].Name);Check.Equal((byte)0,actual[i].Job);
            Check.Equal((byte)0,actual[i].Grow);Check.Equal((byte)100,actual[i].Level);Check.Equal((byte)0,actual[i].Group);Check.Equal((byte)0,actual[i].Slot);}
    }
    private sealed record Actor(ushort Uid,string Name,byte Level,byte Channel,byte TownPercent);
    private static bool IsMode0(WirePacket packet,ushort uid)=>packet.Class==0&&packet.Opcode==2&&packet.Body.Length>147
        &&packet.Body[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(145))==uid;
    private static Actor ReadMode0(byte[] body)
    {
        var reader=new PacketReader(body);Check.Equal((byte)0,reader.U8());Check.Equal((ushort)1,reader.U16());
        Check.Equal((byte)0,reader.U8());byte channel=reader.U8();var raw=reader.Raw(140);
        Check.Equal((byte)1,raw[7]);Check.Equal((byte)1,raw[44]);Check.Bytes(new byte[]{255,255,255,255},raw.Slice(67,4).ToArray());
        Check.Equal((byte)1,raw[131]);Check.Equal((byte)0,raw[132]);ushort uid=reader.U16();string name=Encoding.ASCII.GetString(reader.Block(16));
        Check.Equal((byte)0,reader.U8());Check.Equal((byte)0,reader.U8());byte level=reader.U8();Check.Bytes(new byte[3],reader.Raw(3).ToArray());
        Check.Equal((byte)14,reader.U8());for(byte slot=0;slot<14;slot++)
        {Check.Equal(slot,reader.U8());Check.Equal(uint.MaxValue,reader.U32());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());}
        Check.Equal(0U,reader.U32());Check.Equal(0U,reader.U32());Check.Equal(uint.MaxValue,reader.U32());Check.Equal(uint.MaxValue,reader.U32());
        Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());
        Check.Equal(0,reader.Block(16).Length);Check.Bytes(new byte[3],reader.Raw(3).ToArray());Check.Equal(0U,reader.U32());Check.Equal(0U,reader.U32());
        Check.Equal(0U,reader.U32());Check.Equal(1U,reader.U32());Check.Bytes(new byte[8],reader.Raw(8).ToArray());
        Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());Check.Equal(0U,reader.U32());Check.Equal((ushort)0,reader.U16());
        Check.Equal(0U,reader.U32());Check.Equal(0UL,reader.U64());Check.Equal((byte)7,reader.U8());Check.Equal(0U,reader.U32());byte percent=reader.U8();
        Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());
        Check.Equal((ushort)0,reader.U16());Check.Equal((byte)255,reader.U8());Check.Equal((byte)0,reader.U8());Check.Equal(0U,reader.U32());reader.End();
        return new(uid,name,level,channel,percent);
    }

    private sealed record Received(int Index,WirePacket Packet);
    private sealed class Peer: IAsyncDisposable
    {
        private const int MaximumPackets=2048;
        private readonly Socket _socket;private readonly SslStream? _tls;private readonly CancellationTokenSource _stop,_receiveStop;private readonly SemaphoreSlim _changed=new(0,MaximumPackets+1);
        private readonly object _gate=new();private readonly List<Received> _history=[];private readonly Task _reader;
        private Exception? _failure;private bool _closed;
        public Peer(Socket socket,CancellationToken token,SslStream? tls=null){_socket=socket;_tls=tls;_stop=CancellationTokenSource.CreateLinkedTokenSource(token);_receiveStop=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);_reader=ReadLoop();}
        public int Mark {get {lock(_gate)return _history.Count;}}
        public Received[] History(){lock(_gate)return _history.ToArray();}
        public async Task Send(ushort opcode,byte[] body,ushort sequence)
        {
            byte[] raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int sent=0;
            if(_tls is not null)await _tls.WriteAsync(raw,_stop.Token);
            else while(sent<raw.Length)sent+=await _socket.SendAsync(raw.AsMemory(sent),SocketFlags.None,_stop.Token);
        }
        public async Task<Received> Wait(Func<WirePacket,bool> predicate,int after=0)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);deadline.CancelAfter(TimeSpan.FromSeconds(8));
            while(true)
            {
                lock(_gate)
                {
                    var item=_history.Skip(after).FirstOrDefault(item=>predicate(item.Packet));if(item is not null)return item;
                    if(_failure is not null)throw new IOException("Recruit TCP receive failed: "+Describe(),_failure);
                    if(_closed)throw new EndOfStreamException("Recruit TCP closed before expected packet: "+Describe());
                }
                try {await _changed.WaitAsync(deadline.Token);}
                catch(OperationCanceledException){throw new TimeoutException("Recruit TCP bounded wait expired: "+Describe());}
            }
        }
        private string Describe()=>string.Join(",",History().TakeLast(24).Select(item=>$"{item.Index}:{item.Packet.Class}/{item.Packet.Opcode}/{item.Packet.Sequence}({item.Packet.Body.Length})"));
        public async Task<Modification> OwnRaid(uint id,int count,int after=0,bool guide=false)
        {
            var item=await Wait(p=>p.Class==0&&p.Opcode==578&&ReadModification(p.Body,guide) is {Action:0 or 3} update
                &&update.Id==id&&update.Members.Length==count,after);return ReadModification(item.Packet.Body,guide);
        }
        public async Task<ListRow[]> Directory(Func<ListRow[],bool> predicate,int after=0)
        {var item=await Wait(p=>p.Class==0&&p.Opcode==577&&predicate(ReadDirectory(p.Body)),after);return ReadDirectory(item.Packet.Body);}
        private async Task ReadLoop()
        {
            try
            {
                while(true)
                {
                    byte[] header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
                    if(length<16||length>WireRules.MaximumFrameBytes)throw new InvalidDataException("Recruit frame exceeds protocol bound");
                    byte[] raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
                    lock(_gate)
                    {if(_history.Count==MaximumPackets)throw new InvalidDataException("Recruit fixture receive history capacity exceeded");_history.Add(new(_history.Count,packet));}
                    _changed.Release();
                }
            }
            catch(EndOfStreamException){lock(_gate)_closed=true;}
            catch(OperationCanceledException) when(_receiveStop.IsCancellationRequested){lock(_gate)_closed=true;}
            catch(ObjectDisposedException) when(_stop.IsCancellationRequested){lock(_gate)_closed=true;}
            catch(Exception error){lock(_gate){_failure=error;_closed=true;}}
            finally {_changed.Release();}
        }
        private async Task Exact(Memory<byte> bytes)
        {int received=0;while(received<bytes.Length){int size=_tls is null?await _socket.ReceiveAsync(bytes[received..],SocketFlags.None,_receiveStop.Token):await _tls.ReadAsync(bytes[received..],_receiveStop.Token);if(size==0)throw new EndOfStreamException();received+=size;}}
        public async Task StopReading(){_receiveStop.Cancel();await _reader.WaitAsync(TimeSpan.FromSeconds(3));}
        public void Disconnect(){_stop.Cancel();_socket.Dispose();}
        public async Task Closed(){await _reader.WaitAsync(TimeSpan.FromSeconds(8));lock(_gate)Check.True(_closed);}
        public async ValueTask DisposeAsync(){Disconnect();await _reader.WaitAsync(TimeSpan.FromSeconds(8));if(_tls is not null)await _tls.DisposeAsync();_receiveStop.Dispose();_stop.Dispose();_changed.Dispose();}
    }

    private sealed class Templates:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            if(job!=0)return null;
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            var stats=keys.ToImmutableDictionary(key=>key,key=>key=="hp_max"?100L:key=="mp_max"?80L:1L);
            var cleared=LocalQuestState.Empty.Cleared.Add(8935,1).Add(12312,1).Add(12422,1);
            return new(job,new(stats),Convert.ToHexString(SHA256.HashData("RaidRecruitTcpTests synthetic job0"u8)))
            {Gameplay=new([],new(0,321,12,0,156,156,20261113,100,80),LocalQuestState.Empty with {Cleared=cleared},true)
                {Tutorial=new(777,new('A',64),new(38,1,450,234,5),true)}};
        }
    }
    private sealed class EmptyQuests:ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;}
    private sealed class EmptyOculusCatalog:ILocalOculusCatalog
    {public ImmutableArray<LocalOculusModeDefinition> Modes=>[];public LocalOculusModeDefinition? Get(ushort mode)=>null;}
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 59 or 83 or 98&&area is 1 or 2&&level>=95&&x<=2000&&y<=1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    internal sealed class Catalog:ILocalRaidLobbyCatalog
    {
        public Catalog(uint? ticketId=null)
        {
            Lobbies=[Rules(3,50,59,8935),Rules(6,67,83,12312),Rules(7,76,98,12422)];
            if(ticketId is {} id)Lobbies=Lobbies.Select(row=>row with {NormalEntryCosts=[new(id,1)]}).ToImmutableArray();
        }
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies {get;}
        public LocalRaidLobbyDefinition? Get(byte type)=>Lobbies.FirstOrDefault(row=>row.RaidType==type);
        private static LocalRaidLobbyDefinition Rules(byte type,byte channel,ushort town,ushort quest)=>new(type,channel,type==3?(byte)95:(byte)100,quest,
            new(town,1,820,200,5),new(town,2,900,260,5),767,768,1,type==6?(byte)16:(byte)12,true,type==6,new('A',64))
            {MaximumParties=type==6?(byte)8:(byte)3};
    }
    private sealed class Sink:IDiagnosticSink
    {
        private readonly ConcurrentDictionary<(string Outcome,ushort Opcode),int> _counts=new();
        private readonly ConcurrentDictionary<Guid,int> _requestedInfo=new();
        private readonly ConcurrentDictionary<string,string> _motionDetails=new();
        public string? EntryRejection {get;private set;}
        public ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            if(trace.Opcode==16&&trace.Outcome=="SharedRaidRejected"&&trace.Detail is not null)EntryRejection=trace.Detail;
            if(trace.Opcode==623&&trace.Detail is not null)_motionDetails[trace.Outcome]=trace.Detail;
            if(trace.Opcode is 1800 or 1801 or 623)_counts.AddOrUpdate((trace.Outcome,trace.Opcode.Value),1,(_,count)=>count+1);
            if(trace.Class==0&&trace.Opcode==2&&trace.Outcome=="SendEnqueued"&&trace.Payload?.Sequence==30&&trace.Context?.SessionId is {} session)
                _requestedInfo.AddOrUpdate(session,1,(_,count)=>count+1);
            return ValueTask.CompletedTask;
        }
        public int Count(string outcome,ushort opcode)=>_counts.GetValueOrDefault((outcome,opcode));
        public string MotionDetails=>string.Join(";",_motionDetails.Select(pair=>pair.Key+":"+pair.Value));
        public string MotionOutcomes=>string.Join(",",_counts.Where(pair=>pair.Key.Opcode==623).Select(pair=>pair.Key.Outcome+":"+pair.Value));
        public int RequestedInfo(Guid session)=>_requestedInfo.GetValueOrDefault(session);
    }
    private sealed class Fixture:IAsyncDisposable
    {
        private static readonly byte[] Key=Enumerable.Range(1,32).Select(i=>(byte)i).ToArray();
        public required byte Type {get;init;}public required MySqlTestDatabase Database {get;init;}public required MySqlWriteLease Lease {get;init;}public required MySqlStateStore Store {get;init;}
        public required X509Certificate2 Certificate {get;init;}
        public required TcpServer Server {get;init;}public required LocalEntryModule Entry {get;init;}public required LocalPlayerConnections Players {get;init;}
        public required LocalRaidRecruiting Recruiting {get;init;}public required LocalRaidRecruitDelivery Delivery {get;init;}
        public required Sink Log {get;init;}
        public SharedTcpSource? SharedTcp {get;init;}
        public LocalRaidBiddingCoordinator? Bidding {get;init;}
        public BiddingFaultStore? BiddingFault {get;init;}
        private readonly ConcurrentQueue<GameSession> _sessions=new();private readonly List<Peer> _peers=[];
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(45));private readonly Dictionary<string,ushort> _uids=new(StringComparer.Ordinal);
        public required string PublishedAddress {get;init;}
        public required int Channel {get;init;}public CancellationToken Token=>_deadline.Token;
        public ushort Uid(string account)=>_uids[account];
        public GameSession Owner(string account)=>_sessions.Last(session=>session.Snapshot.Get<LocalAccountSnapshot>()?.Account==account);
        public LocalAccountSnapshot Account(string account)=>Owner(account).Snapshot.Get<LocalAccountSnapshot>()!;
        public async Task Until(Func<bool> predicate)
        {while(!predicate())await Task.Delay(10,Token);}
        public static async Task<Fixture> Create(byte type,TimeSpan? sendTimeout=null,SharedTcpSource? sharedTcp=null,bool bidding=false,bool biddingFault=false,LocalPartyWorld? lobbyParties=null,int? channel=null,bool forceRelay=false)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? ownedLease=null;X509Certificate2? ownedCertificate=null;Fixture? fixture=null;
            try
            {
            var lease=await MySqlLocalEntryTests.Activate(database);
            ownedLease=lease;
            var store=new MySqlStateStore(lease,sharedTcp?.Time);await store.InitializeLocalEntryAsync(default);
            if(sharedTcp is not null)await sharedTcp.PrepareAsync(store);
            else await store.RecoverSharedRaidAttemptsAsync();
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
            var certificate=X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12),null);
            ownedCertificate=certificate;
            var uids=new Dictionary<string,ushort>(StringComparer.Ordinal);
            foreach(var (account,name) in new[]{("cloud:201","RecruitAlice"),("cloud:202","RecruitBob"),("cloud:203","RecruitCarol"),
                ("cloud:204","RecruitDavid"),("cloud:205","RecruitEve")})
            {
                LocalAccountSnapshot state;
                using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),account,default)){login.Commit();state=login.Proposed;}
                using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
                using(var create=await store.PrepareCreateAsync(state,name,new Templates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
                if(sharedTcp is not null)state=await sharedTcp.SeedAsync(store,state,bidding);
                uids.Add(account,state.Characters.Single().Id);await store.ReleaseOwnerAsync(state.OwnerGuid,default);
            }
            // New isolated fixture only: no session, network owner or running server exists yet.
            using(var db=OpenDatabase(database))
            {
                using var seed=db.CreateCommand();seed.CommandText="UPDATE local_entry_characters SET level=100 WHERE account IN ('cloud:201','cloud:202','cloud:203','cloud:204','cloud:205')";
                Check.Equal(5,seed.ExecuteNonQuery());
            }
            var channels=LocalChannelCatalog.Parse("[server]\n0\n19 `Town` 1 `[existing_category]` 11 12 13 14 15 0 100 18 19 20 21 ``\n501 `Free` 13 `[pvp]`\n252 `Ranked` 8 `[pvp]` 1 2 3 4 5 50 90 8 9 10 11 ``\n[/server]\n",includeRaids:true);
            var catalog=sharedTcp?.ActualLobbies??new Catalog(sharedTcp?.TicketId);var players=new LocalPlayerConnections(8);
            var towns=sharedTcp?.ActualTowns??new Towns();
            var recruiting=new LocalRaidRecruiting(catalog,players,8,128,(ILocalRaidSharedRuntimeServices?)sharedTcp?.ActualSource??sharedTcp);
            TcpServer? server=null;
            var entry=new LocalEntryModule(store,channels.ChannelScript,()=>server!.GamePort,channels,id=>server!.GameChannelPort(id),raidLobbies:true);
            var delivery=new LocalRaidRecruitDelivery(players,recruiting,entry,sendTimeout:sendTimeout);var sink=new Sink();
            var auction=bidding?new LocalRaidBiddingCoordinator(recruiting,store,8,sharedTcp?.Time):null;
            var bidFault=biddingFault?new BiddingFaultStore(store):null;
            IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=LocalRaidModule.Routes(LocalOculusModule.Routes(entry.Routes(),new EmptyOculusCatalog()),delivery);
            if(sharedTcp is not null)routes=sharedTcp.Routes(store,recruiting,delivery,routes);
            if(auction is not null)routes=new LocalRaidBiddingModule(recruiting,delivery,auction,sharedTcp?.Time).Routes(routes);
            routes=delivery.Routes(routes);
            server=new(new(){CloudDirectEnabled=true,AdvertisedAddress="203.0.113.7",ChannelPort=0,GamePort=0,AdditionalGameChannels=channels.Entries.Where(row=>row.Id!=19).ToDictionary(row=>(int)row.Id,_=>0),MaximumConnections=8,NativeP2pEnabled=sharedTcp is not null,NativeP2pAdvertisedAddress=forceRelay?"127.0.0.1":"203.0.113.7",NativePartyDirectEnabled=!forceRelay},
                new RouteRegistry(routes),sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor executor=new LocalRaidExecutor(store,catalog,
                        new LocalEntryExecutor(store,new Templates(),towns,new EmptyQuests(),raids:catalog),store,recruiting);
                    if(sharedTcp is not null)executor=new LocalRaidSharedPlayerExecutor(store,store,recruiting,
                        new LocalRevivalExecutor(store,executor),towns,catalog,new Level100ProgressionTests.Catalog());
                    if(auction is not null)executor=new LocalRaidBiddingExecutor(store,store,(ILocalRaidBiddingStore?)bidFault??store,recruiting,auction,executor);
                    var session=new GameSession(8,new ChannelEntryExecutor(executor));fixture!._sessions.Enqueue(session);return session;
                },
                delivery,nativePartyNotices:true,nativeChannelInformation:true,nativeTownProfile140:true,socialTownPresence:lobbyParties is not null,partyWorld:lobbyParties,
                cloudDirectAdmission:new CloudDirectAdmission(certificate,Key,true),playerConnections:players);
            fixture=new(){Type=type,PublishedAddress=forceRelay?"127.0.0.1":"203.0.113.7",Channel=channel??(type==3?50:type==6?67:76),Database=database,Lease=lease,Certificate=certificate,Store=store,Server=server,Entry=entry,Players=players,Recruiting=recruiting,Delivery=delivery,Log=sink,SharedTcp=sharedTcp,Bidding=auction,BiddingFault=bidFault};
            foreach(var pair in uids)fixture._uids.Add(pair.Key,pair.Value);
            await server.StartAsync(fixture.Token);return fixture;
            }
            catch
            {
                if(fixture is not null)await fixture.DisposeAsync();
                else
                {
                    ownedCertificate?.Dispose();
                    try {if(ownedLease is not null)await ownedLease.DisposeAsync();}
                    finally {await database.DisposeAsync();}
                }
                throw;
            }
        }
        public async Task<int> NativeDirectoryPort(string account,byte requestedType)
        {
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback,Server.ChannelPort,Token);
            await using var tls=await Authenticate(socket,account);
            async Task<byte[]> Exchange(byte opcode,byte[] request,byte expected)
            {
                await tls.WriteAsync(PacketCodec.EncodeChannel(PacketDirection.ClientToServer,opcode,request),Token);
                byte[] header=new byte[11];await tls.ReadExactlyAsync(header,Token);
                int length=WireRules.ValidateDeclaredLength(header,TransportKind.Channel,PacketDirection.ServerToClient,WireRules.MaximumFrameBytes);
                byte[] raw=new byte[length];header.CopyTo(raw,0);
                await tls.ReadExactlyAsync(raw.AsMemory(header.Length),Token);
                var response=PacketCodec.Decode(raw,TransportKind.Channel,PacketDirection.ServerToClient);
                Check.Equal((ushort)expected,response.Opcode);return response.Body;
            }
            var handshake=await Exchange(11,new byte[32],12);
            string key=Encoding.ASCII.GetString(handshake,4,handshake.Length-4).TrimEnd('\0');
            var bytes=ChannelProtection.Unprotect(await Exchange(9,[],10),key);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string script=Encoding.GetEncoding(54936).GetString(bytes);
            var rows=System.Text.RegularExpressions.Regex.Matches(script,@"(?m)^\s*(\d+)\s+`[^`]*`\s+(\d+)\s+");
            var channel=rows.SingleOrDefault(row=>int.Parse(row.Groups[2].Value)==requestedType);
            Check.True(channel is not null,$"Native channel script lacks requested type {requestedType}");
            int id=int.Parse(channel!.Groups[1].Value);Check.Equal((int)requestedType,id);
            byte[] directory=ChannelProtection.Unprotect(await Exchange(17,new byte[24],18),key);
            int count=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(8)));
            Check.True(count is >0 and <=32);
            int channelEnd=12+count*48;
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(directory));
            Check.Bytes(Convert.FromHexString("0100000000000000"),directory.AsSpan(channelEnd,8).ToArray());
            int payloadLength=channelEnd+8;
            Check.Equal((payloadLength+15)/16*16,directory.Length);
            Check.True(directory.AsSpan(payloadLength).IndexOfAnyExcept((byte)0)<0);
            int index=Enumerable.Range(0,count).Single(i=>Encoding.ASCII.GetString(directory,12+i*48,20).TrimEnd('\0')=="#ch."+id);
            int port=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(12+index*48+44)));
            Check.Equal(Server.GameChannelPort(id),port);return port;
        }
        private readonly ConcurrentDictionary<string,byte[]> _directTickets=new(StringComparer.Ordinal);
        private async Task<SslStream> Authenticate(Socket socket,string account)
        {
            var tls=new SslStream(new NetworkStream(socket,ownsSocket:false),false,(_,received,_,_)=>received is not null
                &&CryptographicOperations.FixedTimeEquals(received.GetCertHash(HashAlgorithmName.SHA256),Certificate.GetCertHash(HashAlgorithmName.SHA256)));
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {TargetHost="localhost"},Token);
                byte[] proof=_directTickets.GetOrAdd(account,static id=>
                {
                    var issued=DateTimeOffset.UtcNow;
                    return CloudDirectTicket.Create(Key,id,issued,issued.AddHours(1));
                });
                await tls.WriteAsync(proof,Token);
                byte[] expected=Encoding.ASCII.GetBytes("S9A1-DIRECT-OK1\n"),actual=new byte[expected.Length];
                await tls.ReadExactlyAsync(actual,Token);Check.Bytes(expected,actual);
                return tls;
            }
            catch {await tls.DisposeAsync();throw;}
        }
        public async Task<Peer> OpenReady(string account,int receiveBufferSize=65536,int? directoryPort=null,int? expectedChannel=null)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true,ReceiveBufferSize=receiveBufferSize};
            SslStream? tls=null;
            try
            {
                int channel=expectedChannel??Channel;
                await socket.ConnectAsync(IPAddress.Loopback,directoryPort??Server.GameChannelPort(channel),Token);
                tls=await Authenticate(socket,account);var peer=new Peer(socket,Token,tls);_peers.Add(peer);
                var information=(await peer.Wait(p=>p.Class==0&&p.Opcode==LocalChannelInformationPackets.Opcode)).Packet;
                Check.Equal((ulong)channel,LocalEntryTests.ReadClock(information.Body,out _)[8]);
                if(SharedTcp is not null)Check.True(information.Body.AsSpan().IndexOf(Encoding.ASCII.GetBytes(PublishedAddress))>=0);
                await peer.Send(1,[7,8,9],0);
                var login=(await peer.Wait(p=>p.Class==1&&p.Opcode==1)).Packet;Check.Equal((byte)channel,login.Body[3]);
                Check.True(login.Body.AsSpan().IndexOf(Encoding.ASCII.GetBytes(PublishedAddress))>=0);
                await peer.Send(4,[0,0],1);var selected=(await peer.Wait(p=>p.Class==1&&p.Opcode==4&&p.Sequence==1)).Packet;
                Check.Equal((byte)1,selected.Body[0]);Check.Equal(Uid(account),BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));
                await peer.Wait(p=>p.Class==0&&p.Opcode==1378);
                // This cloud client emits one C120 after selecting a completed
                // tutorial character; no second bootstrap/loading message arrives.
                int mark=peer.Mark;await peer.Send(120,[],3);Check.Bytes([0,0],(await peer.Wait(p=>p.Class==1&&p.Opcode==120&&p.Sequence==3,mark)).Packet.Body);
                await peer.Wait(p=>p.Class==0&&p.Opcode==2&&p.Body[0]==1,mark);await peer.Directory(_=>true,mark);
                await Until(()=>Account(account).Phase==LocalEntryPhase.TownReady&&Owner(account).Snapshot.Get<LocalChannelState>()?.Ready==true);
                Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(5)),Players.NativePeerKey(Owner(account)));
                return peer;
            }
            catch {socket.Dispose();if(tls is not null)await tls.DisposeAsync();throw;}
        }
        public long Scalar(string sql)
        {using var db=OpenDatabase(Database);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
        public async Task AssertNoOrphanedCharactersAsync()
        {
            await using var db=await Database.Factory.OpenAsync(Token,dedicated:true);
            using var query=db.CreateCommand();query.CommandText="SELECT COUNT(*) FROM local_entry_characters c LEFT JOIN local_entry_accounts a ON a.account=c.account WHERE a.account IS NULL";
            Check.Equal(0L,Convert.ToInt64(await query.ExecuteScalarAsync(Token)));
        }
        public string CharacterRows()
        {
            using var db=OpenDatabase(Database);using var command=db.CreateCommand();command.CommandText="SELECT * FROM local_entry_characters ORDER BY id";
            using var reader=command.ExecuteReader();var rows=new List<object[]>();while(reader.Read()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}
            return System.Text.Json.JsonSerializer.Serialize(rows);
        }
        public async ValueTask DisposeAsync()
        {
            foreach(var peer in _peers)peer.Disconnect();
            try {await Server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));}
            finally
            {
                try {await Delivery.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));}
                finally
                {
                    if(SharedTcp is not null)await SharedTcp.DisposeAsync();
                    if(Bidding is not null)await Bidding.DisposeAsync();
                    await Recruiting.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));await Players.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                    foreach(var peer in _peers)await peer.DisposeAsync();Entry.Dispose();_deadline.Cancel();_deadline.Dispose();
                    Certificate.Dispose();await Lease.DisposeAsync();await Database.DisposeAsync();
                }
            }
            Check.Equal(0,Server.ActiveConnections);Check.Equal(0,Delivery.ActiveRecipients);
        }
    }
    private static MySqlConnection OpenDatabase(MySqlTestDatabase database)
        =>database.Factory.OpenAsync(default,dedicated:true).GetAwaiter().GetResult();
}

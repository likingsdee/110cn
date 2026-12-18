using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Real authenticated sockets, production routes, account executors and the shared party owner.</summary>
internal static partial class LocalPartyTcpTests
{
    // Independent native C12: ordinary, empty custom title, four places, no dungeon, options7.
    private static readonly byte[] Settings=Convert.FromHexString("00000000000004000000000000000000000007");
    private const uint PeerValue=0x12345678;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town movement looks up active quest IDs without opening the complete quest catalog",MovementQuestLookups);
        yield return("Town movement with a real stat change delivers the actor and final position together",MovementWithStatChange);
        yield return("Party real cloud TCP nearby town actors retain native click interaction without changing saved state",NearbyInteraction);
        yield return("Nearby player menu inspection real TCP returns the other character before and after party refresh",NearbyInspection);
        yield return("Nearby town and party actor projections never replace the receiver talisman inventory",NearbyRuneIsolation);
        yield return("Party real TCP transfers leadership between stable slots and enforces the new authority",TransferLeader);
        yield return("Party real cloud TCP publishes two three and four members and preserves stable slots and authority",FourMembers);
        yield return("Party real cloud TCP declines and fences old invitations across character selection and account takeover",InvitationIdentity);
        yield return("Party real cloud TCP retires a stale target lease without closing the valid inviter",StaleTargetLease);
        yield return("Party module committed party removal survives requester ACK failure",CommittedRemovalAckFailure);
        yield return("Party module committed character return retires membership and actor after requester ACK failure",()=>CommittedReturnAckFailure(false));
        yield return("Party module committed character return from Fate selecting retires membership and actor after requester ACK failure",()=>CommittedReturnAckFailure(true));
        yield return("Party real cloud TCP rejects missing peer registration before inviting or accepting without disconnecting",MissingPeerRegistration);
        yield return("Party real cloud TCP blocks shared map admission after Fate authorization makes the member nonready",HostAdmissionAfterFateSelecting);
    }

    private static async Task NearbyInteraction()
    {
        await using var f=await Fixture.Create(townState:0,townArea:0);var a=await f.Open(1);var b=await f.Open(2);
        await Barriers(a,b);
        Check.True(a.CanInteract(b.Character),"Native town menu rejects the nearby actor when area flag bit0 is clear");
        Check.True(b.CanInteract(a.Character),"Native town menu rejects the actor projected back to the entering player");
        Check.Equal((byte)0,a.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.State);
        Check.Equal((byte)0,b.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.State);
        int writes=f.Store.Prepared;
        await a.Barrier();await b.Barrier();
        Check.True(a.CanInteract(b.Character)&&b.CanInteract(a.Character));Check.Equal(writes,f.Store.Prepared);
        // Native Mode0 updates actor+1978 again. The earlier N23 must not be
        // the only message that enables interaction with an existing actor.
        await Invite(a,b);
        Check.True(b.CanInteract(a.Character),"A later invite actor refresh cleared the native menu guard");
        await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        Check.True(a.CanInteract(b.Character)&&b.CanInteract(a.Character),"Party roster actor refresh cleared the native menu guard");
        Check.Equal(writes,f.Store.Prepared);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task MissingPeerRegistration()
    {
        await using var f=await Fixture.Create();var a=await f.Open(1,registerPeer:false);var b=await f.Open(2,registerPeer:false);
        ushort sequence=await a.Send(10,new PacketWriter().U16(b.Character).U8(0).U32(PeerValue).U16(0).U32(0).Bytes());
        Check.Bytes([0,0,0,0],(await a.Expect(1,10,sequence)).Body);
        await Barriers(a,b);Check.True(f.For(a) is null&&f.For(b) is null);
        await a.RegisterPeer();await b.RegisterPeer();await Invite(a,b);
        var registered=b.Session.Snapshot.Get<LocalPartyPeerState>()!;
        await b.Session.SubmitAsync(new PublishFixtureStates([registered with {Endpoint=registered.Endpoint with {Port=0}}]));
        await Answer(b,a,true,accepted:false);await Barriers(a,b);
        Check.True(f.For(a) is null&&f.For(b) is null);
        await b.RegisterPeer();await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        Check.True(a.Session.Snapshot.Active&&b.Session.Snapshot.Active);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Town movement real MySQL and TCP send only position updates to a nearby player",NearbyMovement);
        yield return("Party real MySQL cloud TCP rejects multiplayer map entry without writes and keeps both owners usable",MultiplayerEntry);
    }

    private static async Task TransferLeader()
    {
        await using var f=await Fixture.Create();
        var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b)],a,b);

        await a.Send(121,[1]);
        await Rosters(1,1,[(0,a),(1,b)],a,b);
        f.AssertWorld(b,2,1,[(0,a),(1,b)]);
        foreach(var (sender,slot) in new (Peer,byte)[]{(a,0),(b,1),(b,3)})
        {
            await sender.Send(121,[slot]);await sender.Expect(0,488,0);
            f.AssertWorld(b,2,1,[(0,a),(1,b)]);
        }
        await b.Send(121,[0]);
        await Rosters(1,0,[(0,a),(1,b)],a,b);
        f.AssertWorld(a,3,0,[(0,a),(1,b)]);
        await Barriers(a,b);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task FourMembers()
    {
        await using var f=await Fixture.Create();
        var a=await f.Open(1);var b=await f.Open(2);var c=await f.Open(3);var d=await f.Open(4);
        await Invite(a,b);await Invite(a,d);await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b)],a,b);f.AssertWorld(a,1,0,[(0,a),(1,b)]);

        // A retried acceptance acknowledges the current membership without rebuilding peers.
        await Answer(b,a,true);await Barriers(a,b);
        f.AssertWorld(a,1,0,[(0,a),(1,b)]);

        // An application to the leader can complete while another recruit's invitation is still open.
        await Invite(c,a);await Answer(a,c,true);
        await Rosters(1,0,[(0,a),(1,b),(2,c)],a,b,c);f.AssertWorld(a,2,0,[(0,a),(1,b),(2,c)]);
        await Answer(d,a,true,automatic:true);
        await Rosters(1,0,[(0,a),(1,b),(2,c),(3,d)],a,b,c,d);
        f.AssertWorld(a,3,0,[(0,a),(1,b),(2,c),(3,d)]);

        ushort sequence=await b.Send(12,Settings);Check.Bytes([0,0,0],(await b.Expect(1,12,sequence)).Body);
        await b.Expect(0,488,0);await Barriers(a,b,c,d);
        sequence=await b.Send(14,[0]);Check.Bytes([0,0,0],(await b.Expect(1,14,sequence)).Body);
        await b.Expect(0,488,0);
        await Barriers(a,b,c,d);f.AssertWorld(a,3,0,[(0,a),(1,b),(2,c),(3,d)]);

        sequence=await a.Send(14,[1]);Check.Bytes([1],(await a.Expect(1,14,sequence)).Body);
        await b.Removed(1);await Rosters(1,0,[(0,a),(2,c),(3,d)],a,c,d);await b.Barrier();
        Check.True(f.For(b) is null);f.AssertWorld(a,4,0,[(0,a),(2,c),(3,d)]);
        await Invite(a,b);await Answer(b,a,true);
        await Rosters(1,0,[(0,a),(1,b),(2,c),(3,d)],a,b,c,d);
        f.AssertWorld(a,5,0,[(0,a),(1,b),(2,c),(3,d)]);

        a.Socket.Dispose();
        await Rosters(1,1,[(1,b),(2,c),(3,d)],b,c,d);await Barriers(b,c,d);
        f.AssertWorld(b,6,1,[(1,b),(2,c),(3,d)]);
        sequence=await b.Send(13,new byte[4]);Check.Bytes([1],(await b.Expect(1,13,sequence)).Body);
        await b.Removed(1);await Rosters(1,2,[(2,c),(3,d)],c,d);await Barriers(b,c,d);
        Check.True(f.For(b) is null);f.AssertWorld(c,7,2,[(2,c),(3,d)]);

        // Party identifiers are world allocated; neither character IDs nor a deleted party ID are reused.
        sequence=await b.Send(12,Settings);Check.Bytes([1],(await b.Expect(1,12,sequence)).Body);
        await Rosters(2,0,[(0,b)],b);Check.True(b.Character!=2);f.AssertWorld(b,1,0,[(0,b)]);
        sequence=await c.Send(13,new byte[4]);Check.Bytes([1],(await c.Expect(1,13,sequence)).Body);
        await c.Removed(1);await Rosters(1,3,[(3,d)],d);
        sequence=await d.Send(13,new byte[4]);Check.Bytes([1],(await d.Expect(1,13,sequence)).Body);
        await d.Removed(1);Check.True(f.For(c) is null&&f.For(d) is null);
        await Barriers(b,c,d);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task InvitationIdentity()
    {
        await using var f=await Fixture.Create();var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,false);
        var declined=await a.Expect(0,8,0);Check.Equal(7,declined.Body.Length);
        Check.Equal(b.Character,U16(declined.Body,0));Check.Bytes(new byte[5],declined.Body[2..]);
        await Barriers(a,b);Check.True(f.For(a) is null&&f.For(b) is null);
        await Answer(b,a,true,accepted:false);await Barriers(a,b);

        await Invite(a,b);
        ushort sequence=await b.Send(7,[]);Check.Bytes([1],(await b.Expect(1,7,sequence)).Body);
        await b.Expect(0,2,sequence,actor:false);
        ushort oldCharacter=b.Character;await b.Enter(1);Check.True(oldCharacter!=b.Character);
        await Answer(b,a,true,accepted:false);await Barriers(a,b);
        Check.True(f.For(a) is null&&f.For(b) is null);

        await Invite(a,b);long oldEpoch=a.Session.Snapshot.Get<LocalAccountSnapshot>()!.Epoch;
        var replacement=await f.Open(1);
        Check.True(replacement.Session.Id!=a.Session.Id);
        Check.True(replacement.Session.Snapshot.Get<LocalAccountSnapshot>()!.Epoch>oldEpoch);
        await Answer(b,a,true,accepted:false);await Barriers(replacement,b);
        Check.True(f.For(replacement) is null&&f.For(b) is null);
        // A fresh invitation after both identity changes still uses the production route successfully.
        await Invite(replacement,b);await Answer(b,replacement,true);
        await Rosters(1,0,[(0,replacement),(1,b)],replacement,b);await Barriers(replacement,b);
        f.AssertWorld(replacement,1,0,[(0,replacement),(1,b)]);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task MultiplayerEntry()
    {
        await using var f=await Fixture.Create(mySql:true);var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        string before=await f.DatabaseImage();int writes=f.Store.Prepared;
        var first=a.Session.Snapshot;var second=b.Session.Snapshot;
        foreach(var player in new[]{a,b})
        {
            ushort sequence=await player.Send(15,[3,0,0,0]);
            Check.Bytes([0,4],(await player.Expect(1,15,sequence)).Body);
            await player.Expect(0,488,0);
            sequence=await player.Send(16,Convert.FromHexString("030000000000000000FFFF00000000000000000000"));
            Check.Bytes([0,4,0,0],(await player.Expect(1,16,sequence)).Body);
            await player.Expect(0,488,0);
            await player.Barrier();
        }
        await Barriers(a,b);
        Check.Equal(writes,f.Store.Prepared);Check.Equal(before,await f.DatabaseImage());
        Check.True(ReferenceEquals(first.Get<LocalAccountSnapshot>(),a.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(second.Get<LocalAccountSnapshot>(),b.Session.Snapshot.Get<LocalAccountSnapshot>()));
        foreach(var player in new[]{a,b})
            Check.Equal(LocalDungeonPhase.Idle,player.Session.Snapshot.Get<LocalDungeonState>()?.Phase??LocalDungeonPhase.Idle);
        f.AssertWorld(a,1,0,[(0,a),(1,b)]);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task StaleTargetLease()
    {
        await using var f=await Fixture.Create();var a=await f.Open(1);var b=await f.Open(2);
        // Replace only the durable lease. The target still appears ready in the live connection registry.
        // This reaches the peer-authority failure boundary rather than the ordinary inactive-peer path.
        using(var takeover=await f.Store.PrepareLoginAsync(Guid.NewGuid(),"cloud:2",CancellationToken.None))takeover.Commit();
        Check.True(b.Session.Snapshot.Active);Check.True(LocalPartyIdentity.Capture(b.Session,19) is not null);
        byte[] invite=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(invite,b.Character);
        BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(3),PeerValue);
        ushort sequence=await a.Send(10,invite);var rejected=await a.Expect(1,10,sequence);
        Check.Equal(4,rejected.Body.Length);Check.Equal((byte)0,rejected.Body[0]);Check.Equal((byte)0,rejected.Body[3]);
        await a.Barrier();await b.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check.True(!b.Session.Snapshot.Active);Check.True(f.For(a) is null&&f.For(b) is null);
        if(!a.Departed.Contains(b.Character))await a.Expect(0,6,0);
        Check.True(a.Departed.Contains(b.Character));
        Check.True(!a.Actors.Any(actor=>actor.Uid==b.Character),"Retired peer remains in the client's actor directory");

        var replacement=await f.Open(2);
        // No invitation can survive into the replacement identity, and the first successful party still gets ID1.
        await Answer(replacement,a,true,accepted:false);await Barriers(a,replacement);
        Check.True(f.For(a) is null&&f.For(replacement) is null);
        await Invite(a,replacement);await Answer(replacement,a,true);
        await Rosters(1,0,[(0,a),(1,replacement)],a,replacement);await Barriers(a,replacement);
        f.AssertWorld(a,1,0,[(0,a),(1,replacement)]);Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task HostAdmissionAfterFateSelecting()
    {
        await using var f=await Fixture.Create();var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        var party=f.For(b)!;await f.EnterFateSelecting(a);
        int writes=f.Store.Prepared;var account=a.Session.Snapshot.Get<LocalAccountSnapshot>();
        var selecting=a.Session.Snapshot.Get<LocalDungeonState>();var fate=a.Session.Snapshot.Get<LocalFateState>();
        ushort sequence=await a.Send(15,[3,0,0,0]);Check.Bytes([0,4],(await a.Expect(1,15,sequence)).Body);
        await a.Expect(0,488,0);
        sequence=await a.Send(16,Convert.FromHexString("030000000000000000FFFF00000000000000000000"));
        Check.Bytes([0,4,0,0],(await a.Expect(1,16,sequence)).Body);await a.Expect(0,488,0);await Barriers(a,b);
        Check.Equal(writes,f.Store.Prepared);
        Check.True(ReferenceEquals(account,a.Session.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(selecting,a.Session.Snapshot.Get<LocalDungeonState>()));
        Check.True(ReferenceEquals(fate,a.Session.Snapshot.Get<LocalFateState>()));
        Check.True(ReferenceEquals(party,f.For(b)),"Rejected shared admission changed the surviving member's roster");
        Check.Equal(2,party.Members.Length);Check.Equal(1L,party.Version);
        Check.True(f.World.RequiresSharedAdmission(a.Session.Id));Check.True(LocalPartyIdentity.Capture(a.Session,19) is null);
        Check.True(b.Actors.Contains((a.Character,0))&&b.Actors.Contains((a.Character,1)),"An unchanged nonready member was deleted from the peer directory");
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task CommittedRemovalAckFailure()
    {
        await using var f=await Fixture.Create();var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        ushort partyId=f.For(a)!.Id;const ushort sequence=201;
        var receiverFrames=new List<WirePacket>();var requesterFrames=new List<WirePacket>();
        RouteContext[] peers=[];int attemptedAcks=0;
        ValueTask FailRequesterAck(byte[] raw,CancellationToken token)
        {
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)1,packet.Class);Check.Equal((ushort)14,packet.Opcode);Check.Equal(sequence,packet.Sequence);
            Check.Bytes([1],packet.Body);attemptedAcks++;
            throw new IOException("Injected module boundary ACK14 send failure");
        }
        static bool Capture(List<WirePacket> received,IReadOnlyList<byte[]> frames,Func<bool> guard)
        {
            if(!guard())return true;
            foreach(var raw in frames)received.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return true;
        }
        // Real opened account owners and production authorization remain in use. Only the module's
        // send boundary is replaced here; this injected IOException is not a real-network failure.
        var requester=new RouteContext(a.Session,FailRequesterAck,(_,_)=>ValueTask.CompletedTask)
        {
            AuthenticatedAccount=a.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account,
            NativePartyNotices=true,NativeChannelInformation=true,ChannelId=19,OnlinePeers=()=>peers,
            TrySendBatch=(frames,guard)=>Capture(requesterFrames,frames,guard)
        };
        var receiver=new RouteContext(b.Session,(_,_)=>throw new InvalidOperationException("Kick must not invent a receiver ACK"),(_,_)=>ValueTask.CompletedTask)
        {
            AuthenticatedAccount=b.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account,
            NativePartyNotices=true,NativeChannelInformation=true,ChannelId=19,OnlinePeers=()=>peers,
            TrySendBatch=(frames,guard)=>Capture(receiverFrames,frames,guard)
        };
        peers=[requester,receiver];
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,14,sequence,[1]),
            TransportKind.Game,PacketDirection.ClientToServer);
        var module=new LocalPartyModule(f.World);
        await Check.ThrowsAsync<IOException>(async()=>{await module.HandleAsync(request,null,requester,CancellationToken.None);});
        Check.Equal(1,attemptedAcks);Check.True(f.For(b) is null,"A failed requester ACK rolled back committed member removal");
        f.AssertWorld(a,2,0,[(0,a)]);Check.Equal(partyId,f.For(a)!.Id);
        Check.Equal(1,receiverFrames.Count);var removed=receiverFrames.Single();
        Check.Equal((byte)0,removed.Class);Check.Equal((ushort)9,removed.Opcode);Check.Equal((ushort)0,removed.Sequence);
        Check.Equal(12,removed.Body.Length);Check.Equal((ushort)1,U16(removed.Body,0));Check.Equal((ushort)9999,U16(removed.Body,2));
        Check.Equal(partyId,U16(removed.Body,4));Check.Bytes([0,19,0,3,0,0],removed.Body[6..]);
        var survivor=ParseRoster(requesterFrames.Single(packet=>packet.Opcode==9).Body);
        Check.Equal(partyId,survivor.Id);Check.Equal((byte)0,survivor.Leader);
        Check.True(survivor.Members.SequenceEqual(new (byte Slot,ushort Uid)[]{(0,a.Character)}));
    }

    private static async Task CommittedReturnAckFailure(bool alreadySelecting)
    {
        await using var f=await Fixture.Create();var a=await f.Open(1);var b=await f.Open(2);
        await Invite(a,b);await Answer(b,a,true);await Rosters(1,0,[(0,a),(1,b)],a,b);await Barriers(a,b);
        ushort partyId=f.For(a)!.Id,departingUid=a.Character;const ushort sequence=202;
        if(alreadySelecting)await f.EnterFateSelecting(a);
        var receiverFrames=new List<WirePacket>();RouteContext[] peers=[];int attemptedAcks=0;
        ValueTask FailReturnAck(byte[] raw,CancellationToken token)
        {
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((byte)1,packet.Class);Check.Equal((ushort)7,packet.Opcode);Check.Equal(sequence,packet.Sequence);
            Check.Bytes([1],packet.Body);attemptedAcks++;
            throw new IOException("Injected module boundary ACK7 send failure after committed character return");
        }
        var requester=new RouteContext(a.Session,FailReturnAck,(_,_)=>ValueTask.CompletedTask)
        {
            AuthenticatedAccount=a.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account,
            NativePartyNotices=true,NativeChannelInformation=true,ChannelId=19,OnlinePeers=()=>peers,
            TrySendBatch=(_,guard)=>{guard();return true;}
        };
        var receiver=new RouteContext(b.Session,(_,_)=>throw new InvalidOperationException("Character return must not invent a peer ACK"),(_,_)=>ValueTask.CompletedTask)
        {
            AuthenticatedAccount=b.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account,
            NativePartyNotices=true,NativeChannelInformation=true,ChannelId=19,OnlinePeers=()=>peers,
            TrySendBatch=(frames,guard)=>
            {
                if(guard())foreach(var raw in frames)receiverFrames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return true;
            }
        };
        peers=[requester,receiver];
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,7,sequence,[]),
            TransportKind.Game,PacketDirection.ClientToServer);
        // C7 executes the actual entry route and commits Selected=null before this module-boundary
        // send fault. The old UID must therefore come from the pre-request snapshot during cleanup.
        var module=new LocalPartyModule(f.World);
        await Check.ThrowsAsync<IOException>(async()=>{await module.HandleAsync(request,f.EntryHandler(7),requester,CancellationToken.None);});
        Check.Equal(1,attemptedAcks);var returned=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalEntryPhase.CharacterList,returned.Phase);Check.True(returned.Selected is null);
        Check.True(f.For(a) is null);f.AssertWorld(b,2,1,[(1,b)]);Check.Equal(partyId,f.For(b)!.Id);
        Check.Equal(2,receiverFrames.Count);
        var roster=receiverFrames[0];Check.Equal((byte)0,roster.Class);Check.Equal((ushort)9,roster.Opcode);Check.Equal((ushort)0,roster.Sequence);
        var remaining=ParseRoster(roster.Body);Check.Equal(partyId,remaining.Id);Check.Equal((byte)1,remaining.Leader);
        Check.True(remaining.Members.SequenceEqual(new (byte Slot,ushort Uid)[]{(1,b.Character)}));
        var departed=receiverFrames[1];Check.Equal((byte)0,departed.Class);Check.Equal((ushort)6,departed.Opcode);
        Check.Equal((ushort)0,departed.Sequence);Check.Equal(2,departed.Body.Length);Check.Equal(departingUid,U16(departed.Body,0));
    }

    private static async Task Invite(Peer from,Peer to)
    {
        byte[] body=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(body,to.Character);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),PeerValue);
        ushort sequence=await from.Send(10,body);Check.Bytes([1],(await from.Expect(1,10,sequence)).Body);
        var invitation=await to.Expect(0,7,0);
        Check.Equal(17,invitation.Body.Length);Check.Equal(from.Character,U16(invitation.Body,0));
        Check.Equal((byte)0,invitation.Body[2]);Check.Equal(PeerValue,U32(invitation.Body,3));
        Check.Bytes(new byte[2],invitation.Body[7..9]);Check.Equal((ushort)100,U16(invitation.Body,9));
        Check.Bytes(new byte[2],invitation.Body[11..13]);Check.Equal((uint)from.PartyId,U32(invitation.Body,13));
        Check.True(to.Actors.Contains((from.Character,0))&&to.Actors.Contains((from.Character,1)),
            "N7 reached a client before both real inviter actor modes");
    }

    private static async Task Answer(Peer receiver,Peer inviter,bool join,bool accepted=true,bool automatic=false)
    {
        byte[] body=new byte[join?7:9];BinaryPrimitives.WriteUInt16LittleEndian(body,inviter.Character);
        if(automatic)body[3]=1;
        if(!join)body[7]=0x85;
        ushort sequence=await receiver.Send(11,body);var reply=await receiver.Expect(1,11,sequence);
        Check.Equal(4,reply.Body.Length);Check.Equal(accepted?(byte)1:(byte)0,reply.Body[0]);
        if(accepted){Check.Equal(inviter.Character,U16(reply.Body,1));Check.Equal((byte)0,reply.Body[3]);}
    }

    private static async Task Rosters(ushort id,byte leader,(byte Slot,Peer Player)[] expected,params Peer[] recipients)
    {
        byte[]? common=null;
        foreach(var peer in recipients)
        {
            var packet=await peer.Expect(0,9,0);var roster=ParseRoster(packet.Body);
            Check.Equal(id,roster.Id);Check.Equal(leader,roster.Leader);Check.Equal((byte)4,roster.Capacity);
            Check.True(roster.Members.SequenceEqual(expected.Select(row=>(row.Slot,row.Player.Character))),"N9 members or stable slots differ");
            foreach(var member in expected)
                Check.True(peer.Actors.Contains((member.Player.Character,0))&&peer.Actors.Contains((member.Player.Character,1)),
                    "N9 references a member whose real actor modes have not reached this client");
            if(common is not null)Check.Bytes(common,packet.Body);common=packet.Body;
        }
    }

    private sealed record Roster(ushort Id,byte Capacity,byte Leader,(byte Slot,ushort Uid)[] Members);
    private static Roster ParseRoster(byte[] body)
    {
        // Independent native same-channel N9 consumer. Each occupied member is exactly thirteen bytes.
        Check.True(body.Length>=70);Check.Equal((ushort)1,U16(body,0));Check.Equal((ushort)9999,U16(body,2));
        Check.Equal((byte)0,body[6]);Check.Equal((byte)19,body[7]);Check.Equal((byte)0,body[9]);
        int detail=14;
        if(body[13]==0){int title=checked((int)U32(body,14));Check.True(title<64);detail=checked(18+title);}
        Check.True(detail+27<=body.Length);int count=body[detail+26];Check.True(count is >=1 and <=4);
        int members=detail+27;Check.Equal(members+13*count+16,body.Length);
        var rows=new (byte,ushort)[count];
        for(int index=0;index<count;index++)rows[index]=(body[members+13*index],U16(body,members+13*index+1));
        Check.Equal(count,rows.Select(row=>row.Item1).Distinct().Count());
        Check.Equal(count,rows.Select(row=>row.Item2).Distinct().Count());
        byte leader=body[members+13*count+2];Check.True(rows.Any(row=>row.Item1==leader));
        return new(U16(body,4),body[detail+1],leader,rows);
    }

    private static ushort U16(byte[] bytes,int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset,2));
    private static uint U32(byte[] bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4));
    private static async Task Barriers(params Peer[] peers){foreach(var peer in peers)await peer.Barrier();}

    private sealed class Peer(Fixture fixture,Socket socket,GameSession session,int account)
    {
        private ushort _sequence=10;
        public Socket Socket {get;}=socket;
        public GameSession Session {get;}=session;
        public ushort Character {get;private set;}
        public ushort PartyId=>fixture.For(this)?.Id??0;
        public HashSet<(ushort Uid,byte Mode)> Actors {get;}=[];
        public HashSet<ushort> Departed {get;}=[];
        public HashSet<ushort> EndpointActors {get;}=[];
        private readonly Dictionary<ushort,(uint Town,byte Area,ushort X,ushort Y,byte Direction,byte State)> _scene=[];
        private readonly Dictionary<ushort,bool> _menu=[];
        public bool CanInteract(ushort uid)=>_scene.ContainsKey(uid)&&_menu.GetValueOrDefault(uid);
        public async Task<ushort> Send(ushort opcode,byte[] body)
        {ushort sequence=++_sequence;await LocalEntryTests.Send(Socket,opcode,body,sequence);return sequence;}
        public async Task<WirePacket> Expect(byte packetClass,ushort opcode,ushort sequence,bool entry=false,bool actor=true)
        {
            for(int limit=0;limit<64;limit++)
            {
                var packet=await LocalEntryTests.Read(Socket);
                if(packet.Class==0&&packet.Opcode==2&&actor)ObserveActor(packet,entry?sequence:(ushort)0);
                if(packet.Class==0&&packet.Opcode==11)ObserveEndpoints(packet);
                bool lifecycle=packet.Class==0&&packet.Sequence==0&&packet.Opcode is 6 or 22 or 23;
                if(lifecycle)ObserveLifecycle(packet);
                if(packet.Class==packetClass&&packet.Opcode==opcode)
                {Check.Equal(sequence,packet.Sequence);return packet;}
                if(packet.Class==0&&packet.Opcode==2&&packet.Sequence==0)continue;
                if(packet.Class==0&&packet.Opcode==11&&packet.Sequence==0)continue;
                if(lifecycle)continue;
                if(entry&&packet.Class==0&&packet.Sequence==sequence&&packet.Opcode is 376 or 2 or 124 or 120 or 22 or 23 or 53 or 1352)
                    continue;
                throw new InvalidDataException($"cloud:{account} expected {packetClass}/{opcode}/{sequence}, received {packet.Class}/{packet.Opcode}/{packet.Sequence}");
            }
            throw new InvalidDataException("Party TCP response exceeded the bounded notification allowance");
        }
        private void ObserveEndpoints(WirePacket packet)
        {
            Check.Equal((ushort)0,packet.Sequence);int count=packet.Body[0];Check.True(count is >=1 and <=4);
            Check.Equal(1+22*count,packet.Body.Length);EndpointActors.Clear();
            for(int index=0;index<count;index++)
            {
                int offset=1+22*index;ushort uid=U16(packet.Body,offset);
                Check.True(fixture.KnownPeerKey(uid,U32(packet.Body,offset+12)),"N11 contains an unallocated character/network key pair");
                Check.True(U32(packet.Body,offset+17)>=68);Check.True(EndpointActors.Add(uid));
            }
        }
        public async Task RegisterPeer()
        {
            ushort port=checked((ushort)(20000+account));
            ushort sequence=await Send(2,new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
                .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block("test-peer"u8).Bytes());
            Check.Bytes([1],(await Expect(1,2,sequence)).Body);
        }
        private void ObserveActor(WirePacket packet,ushort ownSequence)
        {
            Check.True(packet.Sequence==0||packet.Sequence==ownSequence,"Unexpected actor notification sequence");
            Check.True(packet.Body.Length>0&&packet.Body[0] is 0 or 1,"Party actor projection must be Mode0 or Mode1");
            byte mode=packet.Body[0];var actor=LocalEntryTests.WalkActor(packet.Body,mode,channel:19);
            var expected=fixture.Characters.Values.SelectMany(rows=>rows).Single(row=>row.Id==actor.Id);
            if(mode==0)
            {
                Check.Equal(expected.Name,actor.Name);Check.Equal(expected.Job,actor.Job);Check.Equal(expected.Level,actor.Level);
                // 037529A0 bit0 -> profile+439 -> 03747A4B/03C47CD0.
                // Both Mode0 and N23 overwrite the same native menu guard.
                _menu[actor.Id]=(packet.Body[^20]&1)!=0;
            }
            else
            {
                Check.Equal(checked((uint)expected.Stats.Get("hp_max")),U32(actor.Stats,0));
                Check.Equal(checked((uint)expected.Stats.Get("mp_max")),U32(actor.Stats,4));
            }
            Actors.Add((actor.Id,mode));
        }
        private void ObserveLifecycle(WirePacket packet)
        {
            Check.Equal((ushort)0,packet.Sequence);
            Check.Equal(packet.Opcode switch {6=>2,22=>9,23=>13,_=>throw new InvalidDataException("Unknown actor lifecycle notification")},packet.Body.Length);
            ushort uid=U16(packet.Body,0);Check.True(uid!=0&&uid!=Character,"Peer lifecycle notification targets the receiving actor");
            Check.True(fixture.Characters.Values.SelectMany(rows=>rows).Any(row=>row.Id==uid),"Peer lifecycle notification contains an invented UID");
            if(packet.Opcode==6)
            {
                Actors.RemoveWhere(actor=>actor.Uid==uid);_scene.Remove(uid);_menu.Remove(uid);Departed.Add(uid);return;
            }
            if(packet.Opcode==23)
            {
                // Area changes remove an actor from the old scene without deleting its directory entry.
                _scene[uid]=(U32(packet.Body,2),packet.Body[6],U16(packet.Body,7),U16(packet.Body,9),packet.Body[11],packet.Body[12]);
                _menu[uid]=(packet.Body[12]&1)!=0;
                return;
            }
            ushort x=U16(packet.Body,2),y=U16(packet.Body,4);byte direction=packet.Body[6];
            Check.Equal((ushort)100,U16(packet.Body,7));
            if(_scene.TryGetValue(uid,out var point))_scene[uid]=(point.Town,point.Area,x,y,direction,point.State);
        }
        public async Task Enter(ushort slot=0)
        {
            ushort sequence=await Send(4,[(byte)slot,(byte)(slot>>8)]);
            var selected=await Expect(1,4,sequence);Check.Equal((byte)1,selected.Body[0]);
            Character=U16(selected.Body,9);Check.Equal(fixture.Characters[account][slot].Id,Character);
            fixture.RememberPeerKey(Character,Session.Id);
            await Expect(0,1378,sequence);
            sequence=await Send(120,[]);Check.Bytes([0,0],(await Expect(1,120,sequence,entry:true)).Body);
            await Expect(0,24,sequence,entry:true);
            sequence=await Send(120,[]);Check.Bytes([0,0],(await Expect(1,120,sequence,entry:true)).Body);
            await Expect(0,2,sequence,entry:true);await Barrier();
        }
        public async Task Removed(ushort partyId)
        {
            var packet=await Expect(0,9,0);Check.Equal(12,packet.Body.Length);
            Check.Equal((ushort)1,U16(packet.Body,0));Check.Equal((ushort)9999,U16(packet.Body,2));
            Check.Equal(partyId,U16(packet.Body,4));Check.Equal((byte)19,packet.Body[7]);
            Check.Equal((byte)3,packet.Body[9]);
        }
        public async Task Barrier()
        {
            // The serialized account-info ACK and wallet notification prove the preceding operation drained.
            // An extra N7/N8/N9 cannot hide behind a sleep or a guessed count of foreign actor packets.
            ushort sequence=await Send(63,[]);Check.Bytes([1],(await Expect(1,63,sequence)).Body);
            await Expect(0,53,sequence);
        }
    }

    private sealed class Fixture:IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(90));
        private readonly byte[] _key=RandomNumberGenerator.GetBytes(32);
        private readonly ConcurrentQueue<GameSession> _sessions=new();
        private readonly ConcurrentDictionary<(ushort Uid,uint Key),byte> _knownPeerKeys=new();
        public void RememberPeerKey(ushort uid,Guid session)=>_knownPeerKeys.TryAdd((uid,PeerKeys[session]),0);
        public bool KnownPeerKey(ushort uid,uint key)=>_knownPeerKeys.ContainsKey((uid,key));
        private readonly List<Socket> _sockets=[];
        private readonly List<CancellationTokenRegistration> _registrations=[];
        private MySqlTestDatabase? _database;
        private MySqlWriteLease? _lease;
        private LocalEntryModule? _module;
        private ILocalAssetsStore? _dungeonAssets;
        public LocalPartyDungeonCoordinator? Dungeons {get;private set;}
        public MySqlTestDatabase Database=>_database??throw new InvalidOperationException("MySQL fixture required");
        public Dictionary<Guid,byte[]> ChannelInformation {get;}=[];
        public CountingStore Store {get;private set;}=null!;
        public TcpServer Server {get;private set;}=null!;
        public LocalPartyWorld World {get;}=new();
        public MemorySink Sink {get;}=new();
        public Dictionary<int,ImmutableArray<LocalCharacter>> Characters {get;}=[];
        public Dictionary<Guid,uint> PeerKeys {get;}=[];
        public Dictionary<Guid,byte[]> LoginBodies {get;}=[];
        public static async Task<Fixture> Create(bool mySql=false,bool sharedDungeon=false,byte townState=3,ILocalTownRoutes? townRoutes=null,bool forceRelay=false,bool enableDirect=false,ushort townArea=1,bool ordinaryCombat=false)
        {
            var f=new Fixture{_townRoutes=townRoutes};
            try
            {
                ILocalEntryStore actual;
                if(mySql)
                {
                    f._database=await MySqlTestDatabase.CreateAsync(f._deadline.Token);
                    f._lease=await MySqlLocalEntryTests.Activate(f._database,100);actual=new MySqlStateStore(f._lease);
                }
                else actual=new MemoryEntryStore(townState,townArea);
                if(sharedDungeon)
                {
                    f._dungeonAssets=(ILocalAssetsStore)actual;
                    ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
                        =>new LocalDungeonExecutor(actual,new SharedTowns(),new SharedCatalog(),new FoundationExecutor(),assets);
                    f.Dungeons=new(f.World,actual,f._dungeonAssets,(ILocalPartyDungeonStore)actual,new SharedTowns(),new SharedCatalog(),
                        guildEventPlannerFactory:ordinaryCombat?Planner:null);
                }
                f.Store=new(actual);await f.Store.InitializeLocalEntryAsync(f._deadline.Token);await f.Seed();
                const string script="[server]\n0\n19 `town` 1 `[town]` 0 0 0 0 0 0 100 0 0 0 0 ``\n501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n[/server]\n";
                var channels=LocalChannelCatalog.Parse(script);
                f._module=new(f.Store,channels.ChannelScript,()=>f.Server.GamePort,channels,id=>f.Server.GameChannelPort(id));
                var routes=LocalOculusModule.Routes(f._module.Routes(),new EmptyOculusCatalog());
                if(sharedDungeon)routes=LocalRevivalModule.Routes(routes);
                f.Server=new(new(){ChannelPort=0,GamePort=0,NativeP2pEnabled=forceRelay||enableDirect,NativePartyDirectEnabled=!forceRelay},RouteRegistry.Foundation(routes,false),f.Sink,NullLogger.Instance,
                    f.NewOwner,f._module,nativePartyNotices:true,nativeChannelInformation:true,
                    cloudAdmission:new CloudTunnelAdmission(f._key),partyWorld:f.World,partyDungeons:f.Dungeons);
                await f.Server.StartAsync(f._deadline.Token);return f;
            }
            catch{await f.DisposeAsync();throw;}
        }
        private ILocalTownRoutes? _townRoutes;
        private GameSession NewOwner()
        {
            ICommandExecutor executor=new LocalEntryExecutor(Store,new LocalEntryTests.SyntheticTemplates(),_townRoutes);
            if(_dungeonAssets is not null)
            {
                executor=new LocalDungeonExecutor(Store,new SharedTowns(),new SharedCatalog(),executor,_dungeonAssets);
                executor=new LocalPartyDungeonGuardExecutor(new LocalRevivalExecutor(_dungeonAssets,executor));
            }
            var owner=new GameSession(16,new FixtureStateExecutor(new ChannelEntryExecutor(executor)));
            _sessions.Enqueue(owner);return owner;
        }
        public async Task EnterFateSelecting(Peer player)
        {
            var account=player.Session.Snapshot.Get<LocalAccountSnapshot>()!;var selected=account.Selected!;Guid run=Guid.NewGuid();
            var dungeon=new LocalDungeonState(account.OwnerGuid,account.Epoch,selected.Id,LocalDungeonPhase.Selecting,261,[3U]){RunId=run};
            var fate=new LocalFateState(account.OwnerGuid,account.Epoch,selected.Id,run,[]){Authorized=true};
            // Only existing session presentation states are published. Account facts and the entry store stay real.
            await player.Session.SubmitAsync(new PublishFixtureStates([dungeon,fate]),_deadline.Token);
            Check.True(ReferenceEquals(account,player.Session.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(LocalPartyIdentity.Capture(player.Session,19) is null);
            Check.True(World.RequiresSharedAdmission(player.Session.Id));
        }
        private async Task Seed()
        {
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            for(int account=1;account<=4;account++)
            {
                var state=Commit(await Store.PrepareLoginAsync(Guid.NewGuid(),"cloud:"+account,_deadline.Token));
                state=Commit(await Store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,_deadline.Token));
                for(int slot=0;slot<2;slot++)
                {
                    state=Commit(await Store.PrepareCreateAsync(state,$"Party{account}Char{slot}",template,1,_deadline.Token));
                    if(_dungeonAssets is not null)
                    {
                        state=Commit(await Store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.TownReady,Selected=state.Characters[^1]},false,_deadline.Token));
                        var before=await _dungeonAssets.ReadAssetsAsync(state,_deadline.Token);
                        var character=state.Selected! with {Gameplay=state.Selected.Gameplay with {Initialized=true,
                            Progression=LocalProgressionRules.RefreshFatigue(state.Selected.Gameplay.Progression,DateTimeOffset.UtcNow) with {Hp=100,Mp=80}}};
                        using(var write=await _dungeonAssets.PrepareGameplayChangeAsync(state,before,character,before,_deadline.Token))
                        {write.Commit();state=write.ProposedAccount;}
                        state=Commit(await Store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,_deadline.Token));
                    }
                }
                Characters.Add(account,state.Characters);await Store.ReleaseOwnerAsync(state.OwnerGuid,_deadline.Token);
            }
        }
        private static LocalAccountSnapshot Commit(IPreparedLocalEntryWrite write)
        {using(write){write.Commit();return write.Proposed;}}
        public async Task<Peer> Open(int account,bool registerPeer=true,IPAddress? observedPeer=null)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};_sockets.Add(socket);
            _registrations.Add(_deadline.Token.Register(socket.Dispose));
            await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,_deadline.Token);
            byte[] ticket=CloudTunnelTicket.Create(_key,"cloud:"+account,DateTimeOffset.UtcNow,observedPeer);
            int sent=0;while(sent<ticket.Length)sent+=await socket.SendAsync(ticket.AsMemory(sent),SocketFlags.None,_deadline.Token);
            byte[] proof=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];int received=0;
            while(received<proof.Length)
            {
                int count=await socket.ReceiveAsync(proof.AsMemory(received),SocketFlags.None,_deadline.Token);
                if(count==0)throw new EndOfStreamException("Cloud admission EOF");received+=count;
            }
            Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(proof));
            var information=await LocalEntryTests.ReadExpected(socket,0,1,0);
            await LocalEntryTests.Send(socket,1,[7,8,9],0);
            var login=await LocalEntryTests.ReadExpected(socket,1,1,0);
            var session=_sessions.Last(owner=>owner.Snapshot.Get<LocalAccountSnapshot>()?.Account=="cloud:"+account);
            LoginBodies.Add(session.Id,login.Body);
            PeerKeys.Add(session.Id,U32(login.Body,5));
            ChannelInformation.Add(session.Id,information.Body);
            var peer=new Peer(this,socket,session,account);await peer.Enter();if(registerPeer)await peer.RegisterPeer();return peer;
        }
        public LocalPartyRoster? For(Peer peer)
        {
            var identity=LocalPartyIdentity.Capture(peer.Session,19);
            return identity is null?null:World.For(identity);
        }
        public IFrameHandler EntryHandler(ushort opcode)=>_module!.Routes().Single(route=>route.Key.Opcode==opcode).Value;
        public void AssertWorld(Peer member,long version,byte leader,(byte Slot,Peer Player)[] expected)
        {
            var roster=For(member)??throw new InvalidDataException("Current TCP identity has no world party");
            Check.Equal(version,roster.Version);
            Check.Equal(expected.Single(row=>row.Slot==leader).Player.Session.Id,roster.Leader);
            Check.True(roster.Members.Select(row=>(row.Slot,row.Identity.Character)).SequenceEqual(expected.Select(row=>(row.Slot,row.Player.Character))));
            foreach(var row in expected)Check.True(ReferenceEquals(roster,For(row.Player)),"Different account owners resolve different party snapshots");
        }
        public async Task<string> DatabaseImage()
        {
            await using var db=await (_database??throw new InvalidOperationException("MySQL fixture required")).Factory.OpenAsync(_deadline.Token,dedicated:true);
            using var command=db.CreateCommand();
            command.CommandText="SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_NAME";
            var tables=new List<string>();
            await using(var names=await command.ExecuteReaderAsync(_deadline.Token))
                while(await names.ReadAsync(_deadline.Token))tables.Add(names.GetString(0));
            var image=new List<object>();
            foreach(string table in tables)
            {
                command.CommandText="SELECT * FROM `"+table.Replace("`","``",StringComparison.Ordinal)+"`";
                var rows=new List<string>();await using var reader=await command.ExecuteReaderAsync(_deadline.Token);
                while(await reader.ReadAsync(_deadline.Token))rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount)
                    .Select(index=>reader.IsDBNull(index)?null:reader.GetValue(index)).ToArray()));
                rows.Sort(StringComparer.Ordinal);image.Add(new{Table=table,Rows=rows});
            }
            return JsonSerializer.Serialize(image);
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach(var socket in _sockets)socket.Dispose();foreach(var registration in _registrations)registration.Dispose();
                if(Server is not null)await Server.DisposeAsync();
                foreach(var owner in _sessions)await owner.DisposeAsync();
                await World.DisposeAsync();_module?.Dispose();_deadline.Dispose();
            }
            finally
            {
                try{if(_lease is not null)await _lease.DisposeAsync();}
                finally{if(_database is not null)await _database.DisposeAsync();}
            }
        }
    }

    private sealed class EmptyOculusCatalog:ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes=>[];
        public LocalOculusModeDefinition? Get(ushort mode)=>null;
    }

    private sealed record PublishFixtureStates(ImmutableArray<IModuleState> States):SessionCommand;
    private sealed record FixtureStates(ImmutableArray<IModuleState> StateChanges):IModuleOutcome
    {public string Status=>"PartyFixtureStatesPublished";}
    private sealed class FixtureStateExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not PublishFixtureStates publish)return inner.ExecuteAsync(command,context,token);
            token.ThrowIfCancellationRequested();return ValueTask.FromResult(new CommandEffect("PartyFixtureStates",new FixtureStates(publish.States)));
        }
    }

    private sealed class CountingStore(ILocalEntryStore inner):ILocalEntryStore
    {
        private int _prepared;
        public int Prepared=>Volatile.Read(ref _prepared);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>inner.ReadLocalEntryAsync(owner,epoch,token);
        public Task ValidateLocalOwnerAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ValidateLocalOwnerAsync(expected,token);
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ValidateLocalCharacterAsync(expected,token);
        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>inner.IsLocalNameAvailableAsync(expected,name,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>PrepareLoginAsync(owner,"local",token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,string account,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareLoginAsync(owner,account,token);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareCreateAsync(expected,name,template,created,token);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {Interlocked.Increment(ref _prepared);return inner.PrepareSaveAsync(expected,next,releaseOwner,token);}
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>inner.ReleaseOwnerAsync(owner,token);
    }

    // Only durable entry facts are synthetic. Wire replies, request validation, actor projection and topology use production code.
    private sealed class MemoryEntryStore(byte townState=3,ushort townArea=1):ILocalEntryStore
    {
        private readonly object _gate=new();
        private readonly Dictionary<string,LocalAccountSnapshot> _accounts=new(StringComparer.Ordinal);
        private ushort _highWater=100;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();lock(_gate)
                return Task.FromResult(_accounts.Values.SingleOrDefault(row=>row.OwnerGuid==owner&&row.Epoch==epoch)??throw new LocalEntryLeaseException());
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>PrepareLoginAsync(owner,"local",token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,string account,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();lock(_gate)
            {
                var before=_accounts.GetValueOrDefault(account)??LocalAccountSnapshot.Empty(Guid.Empty,account);
                var next=before with {OwnerGuid=owner,Epoch=checked(before.Epoch+1),Phase=LocalEntryPhase.Authenticated,Selected=null};
                return Write(next,()=>_accounts[account]=next);
            }
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();lock(_gate)
            {
                Validate(expected);ushort id=checked((ushort)(_highWater+1));
                var character=new LocalCharacter(id,checked((byte)expected.Characters.Length),name,template.Job,1,created,0,
                    template.Stats,38,townArea,450,234,5,townState,template.SourceHash){Gameplay=template.Gameplay};
                var next=expected with {Characters=expected.Characters.Add(character)};
                return Write(next,()=>{Validate(expected);_highWater=id;_accounts[expected.Account]=next;});
            }
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();lock(_gate)
            {Validate(expected);return Write(next,()=>{Validate(expected);_accounts[expected.Account]=next;});}
        }
        private void Validate(LocalAccountSnapshot expected)
        {
            if(!_accounts.TryGetValue(expected.Account,out var current)||current.OwnerGuid!=expected.OwnerGuid||current.Epoch!=expected.Epoch
                ||current.Phase!=expected.Phase||current.Selected?.Id!=expected.Selected?.Id||current.Selected?.Revision!=expected.Selected?.Revision)
                throw new LocalEntryLeaseException();
        }
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)
        {
            lock(_gate)
            {
                var before=_accounts.Values.SingleOrDefault(row=>row.OwnerGuid==owner);
                if(before is not null)_accounts[before.Account]=before with {OwnerGuid=Guid.Empty,Selected=null,Phase=LocalEntryPhase.Exited};
            }
            return Task.CompletedTask;
        }
        private ValueTask<IPreparedLocalEntryWrite> Write(LocalAccountSnapshot next,Action commit)
            =>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Prepared(next,()=>{lock(_gate)commit();}));
        private sealed class Prepared(LocalAccountSnapshot next,Action commit):IPreparedLocalEntryWrite
        {
            private bool _committed;
            public LocalAccountSnapshot Proposed=>next;
            public void Commit(){if(_committed)throw new InvalidOperationException("Prepared entry write committed twice");commit();_committed=true;}
            public void Dispose(){}
        }
    }
}

using System.Net;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    private static byte[] FormationRegistration(Socket socket)
    {
        ushort port=checked((ushort)((IPEndPoint)socket.LocalEndPoint!).Port);
        return new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
            .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block("formation"u8).Bytes();
    }

    private static Socket FormationSocket()
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback,0));return socket;
    }

    private static async Task FormationEndpointsBeforeRoster(int count)
    {
        await using var f=await Fixture.Create();var peers=new List<Peer>();var sockets=new List<Socket>();
        try
        {
            for(int index=0;index<count;index++)
            {
                var peer=await f.Open(index+1);peers.Add(peer);var socket=FormationSocket();sockets.Add(socket);
                ushort sequence=await peer.Send(2,FormationRegistration(socket));
                Check.Bytes([1],(await peer.Expect(1,2,sequence)).Body);
            }
            await Barriers(peers.ToArray());
            for(int next=1;next<count;next++)
            {
                await Invite(peers[0],peers[next]);
                ushort accepted=await peers[next].Send(11,new PacketWriter().U16(peers[0].Character).U8(0).U32(0).Bytes());
                var members=peers.Take(next+1).ToArray();var ports=sockets.Take(next+1).ToArray();
                foreach(var recipient in members)
                {
                    bool endpoints=false,ack=false,roster=false;
                    for(int limit=0;limit<32;limit++)
                    {
                        var packet=await LocalEntryTests.Read(recipient.Socket);
                        if(packet.Class==1)
                        {
                            Check.True(ReferenceEquals(recipient,peers[next]));Check.Equal((ushort)11,packet.Opcode);
                            Check.Equal(accepted,packet.Sequence);Check.Bytes(new PacketWriter().U8(1).U16(peers[0].Character).U8(0).Bytes(),packet.Body);
                            ack=true;continue;
                        }
                        Check.Equal((ushort)0,packet.Sequence);
                        if(packet.Opcode==2)
                        {
                            Check.True(packet.Body[0] is 0 or 1);
                            var actor=LocalEntryTests.WalkActor(packet.Body,packet.Body[0],channel:19);
                            Check.True(members.Any(member=>member.Character==actor.Id));continue;
                        }
                        if(packet.Opcode==11){AssertEndpoints(packet.Body,members,ports,f);endpoints=true;continue;}
                        Check.Equal((ushort)9,packet.Opcode);
                        Check.True(endpoints,"Native N9 binds peer transport immediately, but its complete actual N11 endpoint/key list has not arrived");
                        var parsed=ParseRoster(packet.Body);Check.Equal(members.Length,parsed.Members.Length);
                        Check.True(parsed.Members.Select(row=>row.Uid).SequenceEqual(members.Select(member=>member.Character)));
                        roster=true;break;
                    }
                    Check.True(roster);if(ReferenceEquals(recipient,peers[next]))Check.True(ack);
                    await FormationDrain(recipient,members,ports,f);
                }
            }
            // Repeated and rejected discovery reports must not rebuild already installed peers.
            var source=peers[0];
            foreach(bool valid in new[]{true,false})
            {
                var registration=FormationRegistration(sockets[0]);
                if(!valid)Array.Clear(registration,11,4); // MTU zero
                ushort sequence=await source.Send(2,registration);
                Check.Bytes(LocalPartyP2pPackets.RegisterReply(valid),(await source.Expect(1,2,sequence)).Body);
                foreach(var peer in peers)
                {
                    ushort barrier=await peer.Send(63,[]);
                    var reply=await LocalEntryTests.Read(peer.Socket);
                    Check.Equal((byte)1,reply.Class);Check.Equal((ushort)63,reply.Opcode);Check.Equal(barrier,reply.Sequence);
                    await peer.Expect(0,53,barrier);
                }
            }
            Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
        finally{foreach(var socket in sockets)socket.Dispose();}
    }

    private static async Task FormationDrain(Peer peer,Peer[] members,Socket[] sockets,Fixture fixture)
    {
        ushort barrier=await peer.Send(63,[]);bool acknowledged=false;
        for(int limit=0;limit<32;limit++)
        {
            var packet=await LocalEntryTests.Read(peer.Socket);
            if(packet.Class==0&&packet.Opcode==11){AssertEndpoints(packet.Body,members,sockets,fixture);continue;}
            if(packet.Class==0&&packet.Sequence==0&&packet.Opcode is 2 or 6 or 22 or 23)continue;
            Check.Equal(barrier,packet.Sequence);
            if(packet.Class==1){Check.Equal((ushort)63,packet.Opcode);Check.Bytes([1],packet.Body);acknowledged=true;continue;}
            Check.Equal((ushort)53,packet.Opcode);Check.True(acknowledged);return;
        }
        throw new InvalidDataException("Formation did not drain through its bounded account barrier");
    }

    private sealed record FormationBatch(Guid Recipient,IReadOnlyList<byte[]> Frames,Func<bool> Guard);
    private static async Task FormationEndpointSupersession()
    {
        await using var f=await Fixture.Create();
        Peer[] players=[await f.Open(1),await f.Open(2),await f.Open(3),await f.Open(4)];
        using var first=FormationSocket();using var second=FormationSocket();using var third=FormationSocket();
        using var fourth=FormationSocket();using var updated=FormationSocket();
        Socket[] ports=[first,second,third,fourth];
        for(int index=0;index<players.Length;index++)
        {
            var peer=players[index];ushort sequence=await peer.Send(2,FormationRegistration(ports[index]));
            Check.Bytes([1],(await peer.Expect(1,2,sequence)).Body);
        }
        var leader=players[0];
        for(int index=1;index<players.Length-1;index++)
        {
            await Invite(leader,players[index]);await Answer(players[index],leader,true);
            var joined=players[..(index+1)];
            await Rosters(1,0,joined.Select((peer,slot)=>((byte)slot,peer)).ToArray(),joined);
        }
        await Invite(leader,players[3]);var batches=new List<FormationBatch>();RouteContext[] contexts=[];
        RouteContext Context(Peer peer)=>new(peer.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {
            AuthenticatedAccount=peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Account,
            NativePartyNotices=true,NativeChannelInformation=true,NativePeerKey=f.PeerKeys[peer.Session.Id],
            ChannelId=19,OnlinePeers=()=>contexts,
            TrySendBatch=(frames,guard)=>{batches.Add(new(peer.Session.Id,frames.ToArray(),guard));return true;}
        };
        contexts=players.Select(Context).ToArray();var module=new LocalPartyModule(f.World);
        static WirePacket Request(ushort opcode,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(
            PacketDirection.ClientToServer,1,opcode,201,body),TransportKind.Game,PacketDirection.ClientToServer);
        byte[] VerifyPublication(Socket[] expectedPorts)
        {
            Check.Equal(players.Length,batches.Count);var common=batches[0].Frames[^1];
            foreach(var recipient in players)
            {
                var batch=batches.Single(row=>row.Recipient==recipient.Session.Id);Check.True(batch.Guard());
                var notifications=batch.Frames.SkipWhile(raw=>U16(raw,1)==2).ToArray();
                Check.True(notifications.Select(raw=>U16(raw,1)).SequenceEqual(new ushort[]{11,9,11}));
                Check.True(ReferenceEquals(common,notifications[0])&&ReferenceEquals(common,notifications[2]),
                    "Each publication must submit one encoded N11 to all eight positions in the four recipient batches");
                var roster=PacketCodec.Decode(notifications[1],TransportKind.Game,PacketDirection.ServerToClient);
                Check.True(ParseRoster(roster.Body).Members.Select(member=>member.Uid).SequenceEqual(players.Select(peer=>peer.Character)));
            }
            AssertEndpoints(PacketCodec.Decode(common,TransportKind.Game,PacketDirection.ServerToClient).Body,players,expectedPorts,f);
            return common;
        }
        await module.HandleAsync(Request(11,new PacketWriter().U16(leader.Character).U8(0).U32(0).Bytes()),null,contexts[3],CancellationToken.None);
        var firstFrame=VerifyPublication(ports);var initial=batches.ToArray();batches.Clear();
        await module.HandleAsync(Request(2,FormationRegistration(updated)),null,contexts[3],CancellationToken.None);
        Check.True(initial.All(batch=>!batch.Guard()),"A queued initial roster must not bind a superseded endpoint snapshot");
        var replacementFrame=VerifyPublication([first,second,third,updated]);
        Check.True(!ReferenceEquals(firstFrame,replacementFrame));
        AssertEndpoints(PacketCodec.Decode(firstFrame,TransportKind.Game,PacketDirection.ServerToClient).Body,players,ports,f);
        // This covers the unsent first-binding race. A repeated roster for an
        // already-bound identical actor is not proof of live endpoint rebinding.
    }
}

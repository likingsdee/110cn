using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    public static IEnumerable<(string,Func<Task>)> DungeonCases()
    {
        yield return("Party real cloud TCP assigns distinct native UDP keys and fences account replacement",PeerNetworkKeys);
        yield return("Party real TCP installs actual endpoints before first two member native roster binding",()=>FormationEndpointsBeforeRoster(2));
        yield return("Party real TCP installs actual endpoints before each four member native roster binding",()=>FormationEndpointsBeforeRoster(4));
        yield return("Party formation C2 supersession replaces the unsent initial roster with a complete initialization",FormationEndpointSupersession);
    }
    public static IEnumerable<(string,Func<Task>)> DungeonMySqlCases()
    {
        yield return("Party real MySQL row lock during shared entry isolates unrelated consecutive complete TCP responses",SharedEntrySqlIsolation);
        yield return("Party real MySQL cloud TCP two players discover actual UDP endpoints enter one run and load together",()=>SharedEntry(2));
        yield return("Party real MySQL cloud TCP four players share native map actor seed fatigue and disconnection recovery",()=>SharedEntry(4));
    }
    private static async Task PeerNetworkKeys()
    {
        await using var fixture=await Fixture.Create();
        var first=await fixture.Open(1);var second=await fixture.Open(2);var replacement=await fixture.Open(1);
        uint[] keys=[fixture.PeerKeys[first.Session.Id],fixture.PeerKeys[second.Session.Id],fixture.PeerKeys[replacement.Session.Id]];
        Check.True(keys.All(key=>key!=0));Check.Equal(3,keys.Distinct().Count());
        Check.True(!first.Session.Snapshot.Active);await Barriers(second,replacement);
        Check.Equal(0,fixture.Sink.Count("ConnectionFailure"));
    }

    private static async Task SharedEntry(int count)
    {
        await using var fixture=await Fixture.Create(mySql:true,sharedDungeon:true,ordinaryCombat:count==4);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        var peers=new List<Peer>();var udp=new List<Socket>();
        try
        {
            for(int index=0;index<count;index++)
            {
                var peer=await fixture.Open(index+1);peers.Add(peer);
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                udp.Add(socket);socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
                var listener=Identify(fixture.ChannelInformation[peer.Session.Id]);
                Check.Equal("127.0.0.1",listener.Address);Check.True(listener.PrimaryPort!=listener.SecondaryPort);
                foreach(ushort port in new[]{listener.PrimaryPort,listener.SecondaryPort})
                {
                    await socket.SendToAsync(new byte[]{1},SocketFlags.None,new IPEndPoint(IPAddress.Loopback,port),token);
                    byte[] reply=new byte[32];var incoming=await socket.ReceiveFromAsync(reply,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token);
                    Check.Equal(7,incoming.ReceivedBytes);Check.Equal(port,((IPEndPoint)incoming.RemoteEndPoint).Port);
                    // Independent native identify consumer: reverse-IP and a
                    // logical little-endian port become the C2 wire endpoint.
                    Check.Bytes([2,1,0,0,127],reply[..5]);
                    Check.Equal((ushort)((IPEndPoint)socket.LocalEndPoint!).Port,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(5,2)));
                }
                ushort ownPort=checked((ushort)((IPEndPoint)socket.LocalEndPoint!).Port);
                byte[] registration=new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
                    .U8((byte)(ownPort>>8)).U8((byte)ownPort).U32(1500).Block("opaque"u8).Bytes();
                ushort sequence=await peer.Send(2,registration);
                Check.Bytes([1],(await peer.Expect(1,2,sequence)).Body);
                Check.True(LocalPartyPeerState.Ready(LocalPartyIdentity.CaptureSelection(peer.Session,19)!));
            }
            for(int index=1;index<count;index++)
            {
                await Invite(peers[0],peers[index]);await Answer(peers[index],peers[0],true);
                var expected=peers.Take(index+1).Select((peer,slot)=>((byte)slot,peer)).ToArray();
                await Rosters(1,0,expected,peers.Take(index+1).ToArray());
                foreach(var peer in peers.Take(index+1))
                    AssertEndpoints((await peer.Expect(0,11,0)).Body,peers.Take(index+1).ToArray(),udp.Take(index+1).ToArray(),fixture);
            }
            // Endpoint lists refer to actual bound peer sockets. Exchange
            // independent UDP data through those ports; no relay is invented.
            await udp[0].SendToAsync(new byte[]{0xA1,0xB2,0xC3},SocketFlags.None,udp[1].LocalEndPoint!,token);
            var actual=new byte[16];var source=await udp[1].ReceiveFromAsync(actual,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token);
            Check.Bytes([0xA1,0xB2,0xC3],actual[..source.ReceivedBytes]);
            Check.Equal(((IPEndPoint)udp[0].LocalEndPoint!).Port,((IPEndPoint)source.RemoteEndPoint).Port);

            var before=peers.Select(peer=>peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!).ToArray();
            ushort selected=await peers[0].Send(15,new byte[4]);
            for(int index=0;index<count;index++)
            {
                var packets=await DungeonFlow(peers[index],27,index==0?selected:(ushort)0);
                Check.Equal(count,packets.Count(p=>p.Class==0&&p.Opcode==3));
                Check.Bytes([0],packets.Single(p=>p.Class==0&&p.Opcode==26).Body);
                Check.Equal(47,packets[^1].Body.Length);
            }
            // Native target helper does not wait for ACK15: it writes C197
            // options and C16 immediately. C197 has no success ACK of its own.
            ushort target=await peers[0].Send(15,new PacketWriter(4).U32(42).Bytes());
            byte[] options=Enumerable.Range(0,372).Select(index=>(byte)(index%251)).ToArray();
            await peers[0].Send(197,new PacketWriter(376).Block(options).Bytes());
            ushort entered=await peers[0].Send(16,new PacketWriter(21).U32(42).Raw(new byte[17]).Bytes());
            Check.Bytes([1],(await peers[0].Expect(1,15,target)).Body);
            byte[]? map=null;Guid run=Guid.Empty;
            for(int index=0;index<count;index++)
            {
                var packets=await DungeonFlow(peers[index],120,index==0?entered:(ushort)0);
                var start=packets.Single(p=>p.Class==0&&p.Opcode==29).Body;
                if(map is not null)Check.Bytes(map,start);map=start;
                Check.Equal(index==0?1:0,packets.Count(p=>p.Class==1&&p.Opcode==16));
                var state=peers[index].Session.Snapshot.Get<LocalDungeonState>()!;
                if(run!=Guid.Empty)Check.Equal(run,state.RunId);run=state.RunId;
                Check.True(state.SharedPartyGeneration!=Guid.Empty);Check.Equal((byte)count,state.PartyMemberCount);
                Check.Equal(LocalDungeonPhase.Loading,state.Phase);
                var account=peers[index].Session.Snapshot.Get<LocalAccountSnapshot>()!;
                Check.Equal(before[index].Revision+1,account.Selected!.Revision);
                Check.Equal((ushort)(before[index].Gameplay.Progression.Fatigue-1),account.Selected.Gameplay.Progression.Fatigue);
            }
            Check.True(peers[0].Session.Snapshot.Get<LocalAccountSnapshot>()!.GameOptions.AsSpan().SequenceEqual(options));
            for(int index=0;index<count-1;index++)
            {
                ushort loaded=await peers[index].Send(37,new byte[8]);
                Check.Bytes([1],(await peers[index].Expect(1,37,loaded)).Body);
                Check.True(peers.All(peer=>peer.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Loading));
            }
            ushort last=await peers[^1].Send(37,new byte[8]);
            for(int index=0;index<count;index++)
            {
                ushort sequence=index==count-1?last:(ushort)0;
                var packets=await DungeonFlow(peers[index],3,sequence);
                Check.Equal(index==count-1?1:0,packets.Count(p=>p.Class==1&&p.Opcode==37));
                Check.Equal(1,packets.Count(p=>p.Class==0&&p.Opcode==30));
                Check.Equal(LocalDungeonPhase.Ready,peers[index].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            var canonical=fixture.Dungeons!.For(LocalPartyIdentity.CaptureSelection(peers[0].Session,19)!)!;
            Check.Equal(count,canonical.Loaded.Count);Check.Equal(run,canonical.Run.RunId);
            peers[^1].Socket.Dispose();
            foreach(var peer in peers.Take(count-1))
            {
                if(count==4)
                {
                    var updates=await DungeonFlow(peer,26,0);
                    Check.Bytes([0],updates[^1].Body);
                    Check.True(updates.All(p=>p.Opcode is not (23 or 24)));
                    var survivor=peer.Session.Snapshot.Get<LocalDungeonState>()!;
                    Check.Equal(run,survivor.RunId);Check.Equal(LocalDungeonPhase.Ready,survivor.Phase);
                    Check.True(survivor.PartyCombatMembers.SequenceEqual(peers.Take(3).Select(p=>p.Character)));
                    Check.True(survivor.PartyCombatSlots.SequenceEqual(new byte[]{0,1,2}));
                    Check.Equal((ushort)(before[peers.IndexOf(peer)].Gameplay.Progression.Fatigue-1),
                        peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
                    continue;
                }
                // The entry-only fixture retains its original all-member return and C35 barrier.
                var returned=await DungeonFlow(peer,24,0);
                Check.True(returned.Any(p=>p.Opcode==23));
                Check.Equal(LocalDungeonState.Empty,peer.Session.Snapshot.Get<LocalDungeonState>()!);
                Check.True(peer.Session.Snapshot.Get<LocalTownRecovery>()!.Current(peer.Session.Snapshot.Get<LocalAccountSnapshot>()!));
            }
            Check.Equal(0,fixture.Sink.Count("ConnectionFailure"));
        }
        finally{foreach(var socket in udp)socket.Dispose();}
    }

    private static async Task<List<WirePacket>> DungeonFlow(Peer peer,ushort terminal,ushort sequence)
    {
        var packets=new List<WirePacket>();
        for(int index=0;index<48;index++)
        {
            var packet=await LocalEntryTests.Read(peer.Socket);packets.Add(packet);
            Check.Equal(sequence,packet.Sequence);
            Check.True(packet.Class is 0 or 1);
            if(packet.Class==0&&packet.Opcode==terminal)return packets;
        }
        throw new InvalidDataException("Shared native projection did not reach its bounded terminal notification");
    }
    private static void AssertEndpoints(byte[] body,Peer[] peers,Socket[] sockets,Fixture fixture)
    {
        Check.Equal(1+22*peers.Length,body.Length);Check.Equal((byte)peers.Length,body[0]);
        for(int index=0;index<peers.Length;index++)
        {
            int offset=1+22*index;Check.Equal(peers[index].Character,U16(body,offset));
            Check.Bytes([127,0,0,1,127,0,0,1],body[(offset+2)..(offset+10)]);
            Check.Equal((ushort)((IPEndPoint)sockets[index].LocalEndPoint!).Port,BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset+10,2)));
            Check.Equal(fixture.PeerKeys[peers[index].Session.Id],U32(body,offset+12));
            Check.Equal(1500U,U32(body,offset+17));
            Check.Equal(LocalEntryModule.View(peers[index].Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!).Stats[84],body[offset+21]);
        }
    }
    private static LocalPartyIdentifyEndpoint Identify(byte[] body)
    {
        Check.Equal(body.Length-4,checked((int)U32(body,0)));
        int index=4;string? address=null;ushort primary=0,secondary=0;
        ulong Read()
        {
            ulong value=0;int shift=0;
            while(true){byte next=body[index++];value|=(ulong)(next&127)<<shift;if((next&128)==0)return value;shift+=7;Check.True(shift<64);}
        }
        while(index<body.Length)
        {
            ulong tag=Read();int field=checked((int)(tag>>3));
            if((tag&7)==0)
            {ulong value=Read();if(field==13)primary=checked((ushort)value);if(field==14)secondary=checked((ushort)value);}
            else
            {
                Check.Equal(2UL,tag&7);int size=checked((int)Read());
                if(field==12)address=Encoding.ASCII.GetString(body,index,size);index+=size;
            }
        }
        Check.True(address is not null&&primary!=0&&secondary!=0);return new(address!,primary,secondary);
    }
    private sealed class SharedCatalog : ILocalDungeonCatalog
    {
        private static readonly LocalDungeonRoom Start=new(0,0,101,[new(200,1,0,false)]);
        private static readonly LocalDungeonDefinition Definition=new(42,1,0,1,0,Start)
            {ResourceHash=new string('A',64),Rooms=[Start,new(1,0,102,[new(201,1,3,false)])]};
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==1?[42]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==1&&id==42?Definition:null;
    }
    private sealed class SharedTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==38&&area==1?1:null;
    }
}

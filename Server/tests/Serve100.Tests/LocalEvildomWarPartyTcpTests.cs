using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalEvildomWarPartyTcpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Evildom four authenticated TCP members form native type5 and share loading follower kills atomic rewards and return",PartyFlow);
    }

    private static async Task PartyFlow()
    {
        await using var f=new Fixture();await f.Start();
        for(ushort id=1;id<=4;id++)await f.Open(id);
        foreach(var peer in f.Peers)
        {
            ushort port=checked((ushort)((IPEndPoint)peer.Udp.LocalEndPoint!).Port);
            ushort sequence=await peer.Send(2,new PacketWriter().U8(0).Raw([127,0,0,1]).Raw([127,0,0,1])
                .U8((byte)(port>>8)).U8((byte)port).U32(1500).Block([]).Bytes());
            Check.Bytes([1],(await peer.Read(1,2,sequence)).Body);
            Check.Equal(port,peer.Session.Snapshot.Get<LocalPartyPeerState>()!.Endpoint.Port);
        }
        var leader=f.Peers[0];ushort created=await leader.Send(12,new PacketWriter().U8(0).U8(0).U32(0)
            .U8(4).U32(0).U8(5).U16(0).U8(0).U8(5).U16(0).U8(0).Bytes());
        Check.Bytes([1],(await leader.Read(1,12,created)).Body);AssertRoster((await leader.Read(0,9,0)).Body,f.Peers.Take(1).ToArray());
        for(int member=1;member<4;member++)
        {
            var entrant=f.Peers[member];byte[] invite=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(invite,entrant.Character);
            ushort sequence=await leader.Send(10,invite);Check.Bytes([1],(await leader.Read(1,10,sequence)).Body);
            var invitation=await entrant.Read(0,7,0);Check.Equal(leader.Character,BinaryPrimitives.ReadUInt16LittleEndian(invitation.Body));
            sequence=await entrant.Send(11,new PacketWriter().U16(leader.Character).U8(0).U32(0).Bytes());
            Check.Bytes(new PacketWriter().U8(1).U16(leader.Character).U8(0).Bytes(),(await entrant.Read(1,11,sequence)).Body);
            foreach(var recipient in f.Peers.Take(member+1))AssertRoster((await recipient.Read(0,9,0)).Body,f.Peers.Take(member+1).ToArray());
        }
        var roster=f.World.For(leader.Identity)!;Check.Equal(4,roster.Members.Length);Check.Equal(leader.Session.Id,roster.Leader);
        Check.Equal((byte)5,roster.Settings.SemiRaidType);Check.Equal((ushort)0,roster.Settings.SemiRaidMode);Check.Equal(0,f.Store.Commits);
        ushort start=await leader.Send(1644,[]);Check.Bytes([1],(await leader.Read(1,1644,start)).Body);
        foreach(var peer in f.Peers)Check.Equal((byte)1,(await peer.Read(0,1659,peer==leader?start:(ushort)0)).Body[0]);
        f.Clock.Advance(TimeSpan.FromSeconds(5));
        foreach(var peer in f.Peers)Check.Equal((byte)2,(await peer.Read(0,1659,0)).Body[0]);
        Check.Equal(1,f.Store.Commits);
        foreach(var peer in f.Peers)Check.Equal((ushort)70,peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        var killer=f.Peers[2];
        foreach(var kind in new[]{LocalEvildomWarDungeonAttribute.Key,LocalEvildomWarDungeonAttribute.Seal,LocalEvildomWarDungeonAttribute.Final})
        {
            uint dungeon=f.Coordinator.For(leader.Identity)!.Progress!.Dungeons.Single(row=>row.Attribute==kind).DungeonId;
            ushort selected=await leader.Send(15,new PacketWriter().U32(dungeon).Bytes());await leader.Read(1,15,selected);
            foreach(var peer in f.Peers)await peer.Read(0,27,peer==leader?selected:(ushort)0);
            ushort entered=await leader.Send(16,new PacketWriter().U32(dungeon).Raw(new byte[17]).Bytes());await leader.Read(1,16,entered);
            foreach(var peer in f.Peers)
            {
                ushort sequence=peer==leader?entered:(ushort)0;await peer.Read(0,28,sequence);await peer.Read(0,29,sequence);await peer.Read(0,1659,sequence);
            }
            for(int member=0;member<4;member++)
            {
                var peer=f.Peers[member];ushort sequence=await peer.Send(37,new byte[8]);await peer.Read(1,37,sequence);
                if(member<3)
                {
                    var pending=f.Coordinator.For(leader.Identity)!;Check.Equal(LocalDungeonPhase.Loading,pending.Run.Phase);Check.Equal(member+1,pending.Loaded.Count);
                    Check.True(f.Peers.All(p=>p.Run.Phase==LocalDungeonPhase.Loading));
                }
                else foreach(var recipient in f.Peers)await recipient.Read(0,120,recipient==peer?sequence:(ushort)0);
            }
            Check.True(f.Peers.All(p=>p.Run.Phase==LocalDungeonPhase.Ready));
            var sourceRun=killer.Run;ushort actor=LocalDungeonNavigation.ActorBase(sourceRun);byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),killer.Character);f.Clock.Advance(TimeSpan.FromSeconds(1));
            int writes=f.Store.Commits;ushort killed=await killer.Send(39,body);
            foreach(var peer in f.Peers)
            {
                ushort sequence=peer==killer?killed:(ushort)0;var death=await peer.Read(0,38,sequence);Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(death.Body));
                Check.Equal(kind==LocalEvildomWarDungeonAttribute.Final?(byte)3:(byte)2,(await peer.Read(0,1659,sequence)).Body[0]);
                if(kind!=LocalEvildomWarDungeonAttribute.Final)await peer.Read(0,24,sequence);
                var assets=peer.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
                var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(sourceRun,sourceRun.Scene!,actor)];
                var input=System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
                Check.Equal(Convert.ToBase64String(body),input.Body);Check.True(input.EvildomParty is not null);
                Check.Equal(killer.Session.Id,input.EvildomParty!.ReporterOwner);Check.Equal(killer.Character,input.EvildomParty.ReporterCharacter);
            }
            Check.Equal(writes+1,f.Store.Commits);
        }
        var completed=f.Coordinator.For(leader.Identity)!;Check.True(completed.Progress!.Completed);Check.Equal(4,f.Store.Commits);
        foreach(var peer in f.Peers)
        {
            var assets=peer.Session.Snapshot.Get<LocalAssetsSnapshot>()!;var item=assets.Items.Single(row=>row.Template.TemplateId==100);
            Check.Equal(3U,item.Count);Check.True(item.InstanceId!=Guid.Empty);
            Check.Equal(assets.Revision,assets.Receipts[LocalEvildomWarRewardClaimRules.Key(completed.ChallengeId)].Revision);
        }
        int committed=f.Store.Commits,prepared=f.Store.Prepares;
        var expected=new PacketWriter().U32(3000).U8(4);
        foreach(var member in roster.Members)expected.U8(member.Slot).U8(1).U8(0).U32(100).U32(3).U32(0);
        byte[] rewards=expected.Bytes();
        for(int repeat=0;repeat<2;repeat++)
        {
            ushort movie=await killer.Send(1645,[1]);
            foreach(var peer in f.Peers)Check.Bytes(rewards,(await peer.Read(0,1661,peer==killer?movie:(ushort)0)).Body);
            Check.Equal(committed,f.Store.Commits);Check.Equal(prepared,f.Store.Prepares);
        }
        ushort returned=await leader.Send(72,[1,2,1]);await leader.Read(1,72,returned);
        foreach(var peer in f.Peers)await peer.Read(0,24,peer==leader?returned:(ushort)0);
        Check.True(f.Peers.All(peer=>peer.Run.Phase==LocalDungeonPhase.Idle));Check.True(!f.Coordinator.Contains(leader.Session.Id));
        Check.True(f.Peers.SelectMany(p=>p.Received).All(p=>!(p.Class==0&&p.Opcode is 31 or 35)&&!(p.Class==1&&p.Opcode==1645)));
        Check.True(f.Sink.Traces.All(t=>t.Outcome is not ("UnsupportedOpcode" or "ConnectionFailure")));
    }

    private static void AssertRoster(byte[] body,Fixture.Peer[] members)
    {
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body));Check.Equal((byte)54,body[7]);
        int detail=body[13]==0?checked(18+(int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14))):14;
        Check.Equal((byte)4,body[detail+1]);Check.Equal((byte)5,body[detail+10]);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(detail+11)));
        Check.Equal(members.Length,(int)body[detail+26]);int at=detail+27;
        for(int i=0;i<members.Length;i++){Check.Equal((byte)i,body[at]);Check.Equal(members[i].Character,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at+1)));at+=13;}
        Check.Equal((byte)0,body[at+2]);Check.Equal((byte)5,body[at+8]);Check.Equal(at+16,body.Length);
    }

    private sealed class Fixture : IAsyncDisposable,IConnectionLifecycle
    {
        public LocalPartyWorld World {get;}=new();
        public LocalEvildomWarRuntimeTests.MemoryStore Store {get;}=new();
        public LocalEvildomWarRuntimeTests.ManualClock Clock {get;}=new();
        public List<Peer> Peers {get;}=[];
        public Sink Sink {get;}=new();
        private readonly ConcurrentDictionary<string,GameSession> _sessions=new();
        private readonly List<GameSession> _created=[];
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(35));
        private readonly byte[] _key=RandomNumberGenerator.GetBytes(32);
        private readonly LocalEntryModule _entry;
        public TcpServer Server {get;}
        public LocalEvildomWarCoordinator Coordinator {get;}
        public Fixture()
        {
            _entry=new(Store,[],()=>Server!.GamePort);
            var catalog=new LocalEvildomWarRuntimeTests.Catalog(0);
            LocalEvildomWarDungeonDefinition Scene(LocalEvildomWarDungeonDefinition d)
            {var room=new LocalDungeonRoom(0,0,d.DungeonId,[new(42,95,3)]);return d with {Dungeon=d.Dungeon with {Start=room,Rooms=[room]}};}
            catalog.Mode=catalog.Mode with {RewardGroupIds=[0],Rules=catalog.Mode.Rules with {RewardGroups=[new(0,[ImmutableArray.Create(0,0,100,3,10000)])]},
                Dungeons=catalog.Mode.Dungeons.Select(Scene).ToImmutableArray(),HiddenDungeon=Scene(catalog.Mode.HiddenDungeon)};
            Coordinator=new(World,Store,Store,Store,catalog,Clock,combat:new(new LocalEvildomWarRuntimeTests.CombatQuests(),
                new LocalEvildomWarRuntimeTests.CombatProgression(),new LocalEvildomWarRuntimeTests.CombatExperience()),rewards:new LocalEvildomWarRuntimeTests.RewardCatalog());
            var war=new LocalEvildomWarHost(World,Coordinator,Store,Clock);
            Server=new(new(){GamePort=0,ChannelPort=0,MaximumConnections=8,AdditionalGameChannels=new Dictionary<int,int>{{54,0}}},
                RouteRegistry.Foundation(LocalOculusModule.Routes(_entry.Routes(),new EmptyOculus()),false),Sink,NullLogger.Instance,
                ()=>{var s=new GameSession(16,new Publisher(new LocalEntryExecutor(Store,new LocalEntryTests.SyntheticTemplates())));_created.Add(s);return s;},
                new LocalDeathLifecycle(this,timeProvider:Clock,maximumConnections:8,evildomWar:war),
                nativePartyNotices:true,nativeChannelInformation:true,cloudAdmission:new CloudTunnelAdmission(_key),partyWorld:World,evildomWar:war);
        }
        public Task Start()=>Server.StartAsync(_deadline.Token);
        public async Task Open(ushort id)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);udp.Bind(new IPEndPoint(IPAddress.Loopback,0));
            string account="cloud:"+id;var peer=new Peer(this,socket,udp,account);Peers.Add(peer);
            await socket.ConnectAsync(IPAddress.Loopback,Server.GameChannelPort(54),_deadline.Token);
            await peer.SendRaw(CloudTunnelTicket.Create(_key,account,DateTimeOffset.UtcNow));
            byte[] accepted=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];await peer.Exact(accepted,_deadline.Token);
            Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(accepted));
            await Check.Eventually(()=>_sessions.ContainsKey(account));
        }
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;
            ushort id=ushort.Parse(context.AuthenticatedAccount![6..]);var source=LocalEvildomWarAdmissionTests.Source(id);
            var character=source.Account.Selected! with {Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats};
            var account=source.Account with {OwnerGuid=context.Session.Id,Selected=character,Characters=[character]};var assets=source.Assets with {Owner=context.Session.Id};
            Store.Accounts.Add(account.Account,new(account,assets));
            await context.Session.SubmitAsync(new Publish([account,assets,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,2,468,208,0))
                {SpecialChannelId=54,SelectionGeneration=id}]),token);_sessions.AddOrUpdate(account.Account,context.Session,(_,_)=>context.Session);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
        public async ValueTask DisposeAsync()
        {
            foreach(var peer in Peers){peer.Socket.Dispose();peer.Udp.Dispose();}
            await Server.DisposeAsync();foreach(var session in _created)await session.DisposeAsync();await World.DisposeAsync();_entry.Dispose();_deadline.Dispose();
        }
        public sealed class Peer(Fixture fixture,Socket socket,Socket udp,string account)
        {
            private ushort _sequence;
            public Socket Socket=>socket;public Socket Udp=>udp;
            public GameSession Session=>fixture._sessions[account];
            public ushort Character=>Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            public LocalPartyIdentity Identity=>LocalPartyIdentity.CaptureEvildom(Session,54,false)!;
            public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
            public List<WirePacket> Received {get;}=[];
            public async Task SendRaw(byte[] bytes){int at=0;while(at<bytes.Length)at+=await socket.SendAsync(bytes.AsMemory(at),SocketFlags.None,fixture._deadline.Token);}
            public async Task<ushort> Send(ushort opcode,byte[] body){ushort sequence=++_sequence;await SendRaw(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body));return sequence;}
            public async Task Exact(Memory<byte> bytes,CancellationToken token){int at=0;while(at<bytes.Length){int count=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(count==0)throw new EndOfStreamException();at+=count;}}
            public async Task<WirePacket> Read(byte cls,ushort opcode,ushort sequence)
            {
                using var response=CancellationTokenSource.CreateLinkedTokenSource(fixture._deadline.Token);response.CancelAfter(TimeSpan.FromSeconds(3));
                while(true)
                {
                    byte[] header=new byte[7];await Exact(header,response.Token);int size=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));Check.True(size is >=7 and <=65536);
                    byte[] raw=new byte[size];header.CopyTo(raw,0);await Exact(raw.AsMemory(7),response.Token);
                    var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);Received.Add(packet);
                    Check.True(!(packet.Class==0&&packet.Opcode is 31 or 35)&&!(packet.Class==1&&packet.Opcode==1645),"War TCP entered an ordinary result or invented ACK1645");
                    if(packet.Class==cls&&packet.Opcode==opcode&&packet.Sequence==sequence)return packet;
                    if(packet.Class==1)throw new InvalidDataException($"Unexpected war TCP ACK {packet.Opcode}/{packet.Sequence}; expected {opcode}/{sequence}");
                }
            }
        }
    }
    private sealed record Publish(ImmutableArray<IModuleState> StateChanges):SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"Published";}
    private sealed class Publisher(ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is Publish p?
        ValueTask.FromResult(new CommandEffect("Test",new Published(p.StateChanges))):inner.ExecuteAsync(command,context,token);}
    private sealed class EmptyOculus:ILocalOculusCatalog
    {public ImmutableArray<LocalOculusModeDefinition> Modes=>[];public LocalOculusModeDefinition? Get(ushort mode)=>null;}
    private sealed class Sink:IDiagnosticSink
    {public ConcurrentQueue<FrameTrace> Traces {get;}=new();public ValueTask RecordAsync(FrameTrace trace,CancellationToken token){Traces.Enqueue(trace);return ValueTask.CompletedTask;}}
}

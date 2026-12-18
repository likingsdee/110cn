using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static async Task TcpFlow()
    {
        await using var f=await Fixture.Create();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var balance=f.Store.Accounts[f.Players[0].Account.Account];var funded=balance.Assets with {Coin=2};
        f.Store.Accounts[f.Players[0].Account.Account]=balance with {Assets=funded};await f.Players[0].Publish(funded);
        var sockets=new List<Socket>();var sink=new ChallengeSink();byte[] key=RandomNumberGenerator.GetBytes(32);int created=0;
        await using var server=new TcpServer(new(){GamePort=0,ChannelPort=0,AdditionalGameChannels=new Dictionary<int,int>{{66,0}}},
            RouteRegistry.Foundation(preserveEntryEvidence:false),sink,NullLogger.Instance,()=>f.Players[created++].Session,
            nativePartyNotices:true,nativeChannelInformation:true,cloudAdmission:new CloudTunnelAdmission(key),partyWorld:f.World,
            evildomChallenge:new LocalEvildomChallengeHost(f.World,f.Coordinator));
        try
        {
            await server.StartAsync(deadline.Token);
            for(int i=0;i<4;i++)
            {
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};sockets.Add(socket);
                await socket.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(66),deadline.Token);
                await socket.SendAsync(CloudTunnelTicket.Create(key,f.Players[i].Account.Account,DateTimeOffset.UtcNow),SocketFlags.None,deadline.Token);
                byte[] accepted=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];await Exact(socket,accepted,deadline.Token);
                Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(accepted));
            }
            ushort sequence=0;var received=new List<WirePacket>();
            async Task Send(ushort opcode,byte[] body,int member=0)
            {await sockets[member].SendAsync(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,++sequence,body),SocketFlags.None,deadline.Token);}
            async Task<WirePacket> Read(byte cls,ushort opcode,int member=0)
            {
                using var response=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);response.CancelAfter(TimeSpan.FromSeconds(3));
                while(true)
                {
                    byte[] prefix=new byte[7];await Exact(sockets[member],prefix,response.Token);int size=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
                    byte[] raw=new byte[size];prefix.CopyTo(raw,0);await Exact(sockets[member],raw.AsMemory(7),response.Token);
                    var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);received.Add(packet);
                    if(packet.Class==cls&&packet.Opcode==opcode)return packet;
                    if(packet.Class==1)throw new InvalidDataException($"Unexpected native CN TCP ACK {packet.Opcode}, waiting {opcode}");
                }
            }
            await Send(15,new PacketWriter().U32(400000105).Bytes());await Read(1,15);await Read(0,27);
            await Send(16,EnterBody());await Read(1,16);await Read(0,29);
            for(int member=0;member<4;member++)
            {await Send(37,new byte[8],member);await Read(1,37,member);await Read(0,120,member);}
            await Send(40,new PacketWriter().U16(10).U16(20).U16(f.Players[0].Identity.Character).Bytes());await Read(0,32);
            await Send(41,new PacketWriter().U16(f.Players[0].Identity.Character).Bytes());await Read(1,41);await Read(0,32);
            await Send(39,Report(f.Players[0].Run.ActorFirst,f.Players[0].Identity.Character).CompleteBody.ToArray());await Read(0,38);
            byte[] move=new byte[64];move[0]=1;await Send(45,move);await Read(1,45);await Read(0,29);
            await Send(37,new byte[8]);await Read(1,37);await Read(0,120);
            await Send(39,Report(LocalDungeonNavigation.ActorBase(f.Players[0].Run),f.Players[0].Identity.Character).CompleteBody.ToArray());await Read(0,31);
            for(int member=0;member<4;member++)
            {
                byte slot=f.World.For(f.Players[member].Identity)!.Members.Single(m=>m.Identity==f.Players[member].Identity).Slot;
                var play=new byte[42];play[10]=checked((byte)member);
                await Send(46,play,member);var result=await Read(0,35,member);int at=159;
                for(int row=0;row<8;row++)
                {
                    byte count=result.Body[at++];Check.Equal(row==slot?(byte)1:(byte)0,count);
                    if(count==1){Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(at)));Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(result.Body.AsSpan(at+4)));at+=8;}
                }
                await Send(69,[],member);await Read(1,69,member);await Send(70,[],member);var layout=await Read(1,70,member);
                for(int row=0;row<8;row++)Check.Equal(row==slot?(ushort)0:ushort.MaxValue,BinaryPrimitives.ReadUInt16LittleEndian(layout.Body.AsSpan(1+2*row)));
                await Send(71,[0,slot],member);var card=await Read(1,71,member);
                for(int row=0;row<8;row++)Check.Equal(row==slot?slot:(byte)255,card.Body[1+4*row]);
                if(member==3)
                {
                    await Send(71,[1,slot],member);var rejected=await Read(1,71,member);Check.Equal((byte)0,rejected.Body[0]);
                    for(int row=0;row<8;row++)Check.Equal(row==slot?slot:(byte)255,rejected.Body[3+4*row]);
                }
            }
            await Send(72,[1,2,1]);await Read(1,72);await Read(0,24);
            Check.Equal(5,f.Store.Commits);Check.True(received.All(p=>p.Opcode is not (537 or 1659 or 1661)));
            Check.True(sink.Traces.All(t=>t.Outcome!="UnsupportedOpcode"&&t.Outcome!="ConnectionFailure"));
        }
        finally{foreach(var socket in sockets)socket.Dispose();}
    }
    private static async Task Exact(Socket socket,Memory<byte> bytes,CancellationToken token)
    {int at=0;while(at<bytes.Length){int count=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(count==0)throw new EndOfStreamException();at+=count;}}
    private sealed class ChallengeSink : IDiagnosticSink
    {
        public System.Collections.Concurrent.ConcurrentQueue<FrameTrace> Traces {get;}=new();
        public ValueTask RecordAsync(FrameTrace trace,CancellationToken token){Traces.Enqueue(trace);return ValueTask.CompletedTask;}
    }
}

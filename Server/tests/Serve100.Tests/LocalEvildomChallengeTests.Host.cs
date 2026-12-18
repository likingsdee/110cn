using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEvildomChallengeTests
{
    private static byte[] EnterBody()=>new PacketWriter().U32(400000105).U8(2).Raw(new byte[16]).Bytes();
    private static async Task HostFlow()
    {
        await using var f=await Fixture.Create();var packets=f.Players.ToDictionary(p=>p.Session.Id,_=>new List<WirePacket>());
        var delayed=new List<Func<bool>>();RouteContext[] peers=[];
        peers=f.Players.Select(p=>new RouteContext(p.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {
            ChannelId=66,NativePartyNotices=true,NativeChannelInformation=true,OnlinePeers=()=>peers,
            TrySendBatch=(batch,guard)=>{delayed.Add(guard);if(guard())packets[p.Session.Id].AddRange(batch.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));return true;}
        }).ToArray();
        var host=new LocalEvildomChallengeHost(f.World,f.Coordinator);ushort sequence=0;
        async Task Send(int member,ushort opcode,byte[] body)
        {
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,++sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            var result=await host.HandleAsync(packet,peers[member],CancellationToken.None);
            Check.True(result is not null&&result.Outcome!="LocalEvildomChallengeRejected",result?.Detail??"native CN was not routed");
        }
        await Send(0,15,new PacketWriter().U32(400000105).Bytes());
        await Send(0,16,EnterBody());
        foreach(var p in f.Players)Check.True(packets[p.Session.Id].Any(p=>p.Opcode==29));
        await Send(0,37,new byte[8]);
        await Send(0,39,Report(f.Players[0].Run.ActorFirst,f.Players[0].Account.Selected!.Id).CompleteBody.ToArray());
        byte[] move=new byte[64];move[0]=1;await Send(0,45,move);await Send(0,37,new byte[8]);
        Check.Equal((byte)0,f.Players[1].Run.Scene!.X);Check.True(f.Players[1].Run.InitializedRooms.IsEmpty);
        await Send(0,39,Report(LocalDungeonNavigation.ActorBase(f.Players[0].Run),f.Players[0].Account.Selected!.Id).CompleteBody.ToArray());
        Check.True(packets[f.Players[0].Session.Id].Any(p=>p.Opcode==31));
        Check.True(packets[f.Players[1].Session.Id].All(p=>p.Opcode!=31),"Unloaded off-room member was given a result scene before its real load");
        await Send(1,37,new byte[8]);Check.True(packets[f.Players[1].Session.Id].Any(p=>p.Opcode==31));
        var play=new byte[46];play[10]=3;await Send(0,46,play);
        Check.Bytes(LocalDungeonSettlementPackets.ClearReward(0,0,0,0),packets[f.Players[0].Session.Id].Last(p=>p.Opcode==35).Body);
        await Send(0,69,[]);await Send(0,70,[]);await Send(0,71,[0,0]);await Send(0,72,[1,2,1]);
        Check.True(packets.Values.SelectMany(p=>p).All(p=>p.Opcode is not (537 or 1659 or 1661)));
        foreach(var p in f.Players)Check.True(packets[p.Session.Id].Any(p=>p.Opcode==24));
        Check.True(delayed.All(g=>g()),"Committed FIFO packets were invalidated by their own later phase or retirement");
        Check.Equal(3,f.Store.Commits);
    }
}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEpicDesignTests
{
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"EpicBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class ProjectionOwner:ICommandExecutor
    {
        public Boot Initial=null!;public LocalEpicDesignOutcome Result=null!;public LocalEpicDesignCommand? Last;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is ObserveFrameCommand)return ValueTask.FromResult(new CommandEffect("EpicBoot",Initial));
            Last=(LocalEpicDesignCommand)command;return ValueTask.FromResult(new CommandEffect("EpicDesign",Result));
        }
    }
    private sealed class Original:IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new RouteResult("Original"));}
    }
    private static async Task HostProjection()
    {
        var owner=new ProjectionOwner();await using var session=new GameSession(8,owner);
        var(a,b,c)=Fixture();a=a with {OwnerGuid=session.Id};b=b with {Owner=session.Id};
        owner.Initial=new(a,b);await session.SubmitAsync(new ObserveFrameCommand("EpicBoot"));
        var plan=LocalEpicDesignRules.Plan(a,b,Request(),c,Now);
        owner.Result=new(LocalEpicDesignStatus.Used,a,plan.Assets,Replay:new(a.OwnerGuid,a.Epoch,1,Request(),0,0));
        var original=new Original();int prepared=0;
        var handler=LocalEpicDesignModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),original)],(source,target)=>
        {Check.Equal(490708785u,source);Check.Equal(100u,target);prepared++;}).Single().Value;
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=Convert.FromHexString("41000000000000880000000000000009000000");
        WirePacket Packet(byte[] bytes)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,507,bytes),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(Packet(body),context,default);Check.Equal(Request(),owner.Last!);Check.Equal(1,prepared);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{507,13}));Check.Bytes(Convert.FromHexString("0141000088000000"),frames[0].Body);
        Check.Bytes(LocalAssetsModule.BagPacket(plan.Assets),frames[1].Body);
        owner.Result=owner.Result with {Result=LocalEpicDesignStatus.Replay};frames.Clear();await handler.HandleAsync(Packet(body),context,default);
        Check.Equal(1,prepared);Check.Equal(2,frames.Count);Check.Bytes(Convert.FromHexString("00000041000088000000"),frames[0].Body);
        foreach(var (reason,message) in new[]{
            ("Epic design requires a ready town","请返回城镇，待角色就绪后再使用设计图。"),
            ("Epic design source slot is empty","该位置已没有设计图，请重新选择。"),
            ("Epic design does not list the selected equipment","该设计图的制作清单中没有所选装备。")})
        {
            owner.Result=owner.Result with {Result=LocalEpicDesignStatus.Rejected,Reason=reason};frames.Clear();
            await handler.HandleAsync(Packet(body),context,default);
            Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{507,488}));
            Check.Bytes(LocalServerNoticePackets.Announcement(message),frames[1].Body);
        }
        owner.Result=owner.Result with {Result=LocalEpicDesignStatus.LeaseLost};frames.Clear();await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(Packet(body),context,default));Check.Equal(0,frames.Count);
        var other=body.ToArray();other[7]=65;await handler.HandleAsync(Packet(other),context,default);Check.Equal(1,original.Calls);
    }
}

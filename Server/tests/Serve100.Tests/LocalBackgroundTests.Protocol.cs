using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalBackgroundTests
{
    private sealed record BootBackground(LocalAccountSnapshot Account):IModuleOutcome
    {public string Status=>"BackgroundTestBoot";public ImmutableArray<IModuleState> StateChanges=>[Account];}
    private sealed class BackgroundOwner:ICommandExecutor
    {
        public LocalAccountSnapshot Account=null!;public LocalBackgroundOutcome Outcome=null!;public SessionCommand? Last;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Last=command;return ValueTask.FromResult(command is ObserveFrameCommand?new CommandEffect("Boot",new BootBackground(Account)):new CommandEffect("Background",Outcome));}
    }
    private sealed class BackgroundOriginal:IFrameHandler
    {
        public int Calls;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Calls++;
            if(packet.Opcode==8)
            {
                await context.Session.SubmitAsync(new ObserveFrameCommand("BackgroundTestBoot"),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,[0]),token);
            }
            return new("Original");
        }
    }
    private static async Task HostProjection()
    {
        var owner=new BackgroundOwner();await using var session=new GameSession(8,owner);
        owner.Account=new("local",session.Id,1,LocalEntryPhase.CharacterList,[],null);
        var original=new BackgroundOriginal();var routes=LocalBackgroundModule.Routes(new ushort[]{8,4,507}.Select(op=>KeyValuePair.Create<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),original))).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,321,body),TransportKind.Game,PacketDirection.ClientToServer);
        await routes[8].HandleAsync(Packet(8,[]),context,default);Check.True(frames.Select(row=>row.Opcode).SequenceEqual(new ushort[]{2,1767}));Check.Bytes(new byte[4],frames[1].Body);Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)321,frames[1].Sequence);
        Check.True(ReferenceEquals(original,routes[4]));frames.Clear();await routes[4].HandleAsync(Packet(4,[]),context,default);Check.Equal(0,frames.Count);
        byte[] use=new PacketWriter().U16(65).U8(0).U32(0).U32(242).U32(0).U32(0).Bytes();
        var state=new LocalBackgroundState([new(1,3,0)]);var c=new LocalCharacter(1,0,"BG",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        var account=owner.Account with{Phase=LocalEntryPhase.TownReady,Characters=[c],Selected=c,Backgrounds=state};var assets=new LocalAssetsSnapshot(session.Id,1,1,0,[]){Backgrounds=state};
        owner.Outcome=new(LocalBackgroundStatus.Unlocked,account,assets);await routes[507].HandleAsync(Packet(507,use),context,default);
        Check.Equal(new LocalBackgroundUnlockCommand(321,65,0),owner.Last!);Check.True(frames.Select(row=>(row.Class,row.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,1767),(0,14)}));
        Check.ConsumableSlot(frames[2].Body,65,uint.MaxValue,0);
        Check.Bytes(Convert.FromHexString("01410000F2000000"),frames[0].Body);Check.Bytes(Convert.FromHexString("0000000101030000000000"),frames[1].Body);
        owner.Outcome=owner.Outcome with{Result=LocalBackgroundStatus.Replay};frames.Clear();await routes[507].HandleAsync(Packet(507,use),context,default);Check.Equal(3,frames.Count);Check.Bytes(Convert.FromHexString("000000410000F2000000"),frames[0].Body);
        owner.Outcome=new(LocalBackgroundStatus.Rejected,owner.Account);frames.Clear();await routes[507].HandleAsync(Packet(507,use),context,default);Check.True(frames.Select(row=>row.Opcode).SequenceEqual(new ushort[]{507,1767}));Check.Bytes(new byte[4],frames[1].Body);
        owner.Outcome=new(LocalBackgroundStatus.Selected,owner.Account with{Backgrounds=state with{SelectedGroup=1,SelectedId=3}});frames.Clear();await routes[1724].HandleAsync(Packet(1724,[1,3,0]),context,default);
        Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Class);Check.Equal((ushort)1767,frames[0].Opcode);Check.Bytes(Convert.FromHexString("0103000101030000000000"),frames[0].Body);
        await Check.ThrowsAsync<ProtocolException>(async()=>await routes[1724].HandleAsync(Packet(1724,[1,3]),context,default));
        int calls=original.Calls;use[7]=72;await routes[507].HandleAsync(Packet(507,use),context,default);Check.Equal(calls+1,original.Calls);
    }
}

using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic owner results exercise Host routing and committed packet order;
// gameplay qualification and storage are covered independently.
internal static class Level100CapsuleProtocolTests
{
    private const ushort Sequence=0x3456;
    private static readonly byte[] Use=Convert.FromHexString("69000000000000C10000000500000000000000");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 capsule193 Host preserves other actions and routes and forwards profession choice unchanged",Routes);
        yield return("Level100 capsule193 Host ACK precedes full committed actor skills quests inventory and bounds rejection and send failures",Projection);
    }
    private sealed class Original:IFrameHandler
    {
        public int Calls;public WirePacket? Last;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls++;Last=packet;return ValueTask.FromResult(new RouteResult("Original"));}
    }
    private sealed class Owner:ICommandExecutor
    {
        public LocalLevel100CapsuleStatus Status=LocalLevel100CapsuleStatus.Rejected;
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot? Assets;
        public List<SessionCommand> Commands {get;}=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Commands.Add(command);
            return ValueTask.FromResult(new CommandEffect("SyntheticCapsule",new LocalLevel100CapsuleOutcome(Status,Account,Assets,"Synthetic result")));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static (IFrameHandler Capsule,IFrameHandler Other,Original Inner) Handlers()
    {
        var inner=new Original();var routes=new LocalLevel100CapsuleModule(new LocalGameplayRulesTests.QuestCatalog()).Routes(
            [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),inner),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),inner)]).ToArray();
        Check.Equal(2,routes.Length);_ =new RouteRegistry(routes);
        return(routes.Single(r=>r.Key.Opcode==507).Value,routes.Single(r=>r.Key.Opcode==1422).Value,inner);
    }
    private static async Task Routes()
    {
        var owner=new Owner{Account=LocalAccountSnapshot.Empty(Guid.NewGuid())};await using var session=new GameSession(8,owner);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handlers=Handlers();Check.True(ReferenceEquals(handlers.Inner,handlers.Other));
        foreach(uint action in new uint[]{77,130,239})
        {
            byte[] body=Use.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),action);
            Check.Equal("Original",(await handlers.Capsule.HandleAsync(Packet(507,body),context,default)).Outcome);
            Check.Bytes(body,handlers.Inner.Last!.Body);
        }
        await handlers.Other.HandleAsync(Packet(1422,new byte[4]),context,default);
        Check.Equal(4,handlers.Inner.Calls);Check.Equal(0,owner.Commands.Count);Check.Equal(0,frames.Count);
        await handlers.Capsule.HandleAsync(Packet(507,Use),context,default);
        Check.Equal(new LocalLevel100CapsuleCommand(105,0,0,193,5,0,Sequence),owner.Commands.Single());
        Check.Bytes(Convert.FromHexString("000000690000C1000000"),frames.Single().Body);
        byte[] opaque=Convert.FromHexString("FFFF7F78563412C1000000DDCCBBAA44332211");
        await handlers.Capsule.HandleAsync(Packet(507,opaque),context,default);
        Check.Equal(new LocalLevel100CapsuleCommand(ushort.MaxValue,127,0x12345678,193,0xAABBCCDD,0x11223344,Sequence),owner.Commands.Last());
        foreach(byte[] malformed in new[]{Use[..18],Use.Concat(new byte[]{0}).ToArray()})
            await Check.ThrowsAsync<ProtocolException>(async()=>await handlers.Capsule.HandleAsync(Packet(507,malformed),context,default));
        Check.Equal(2,owner.Commands.Count);
    }
    private static async Task Projection()
    {
        var owner=new Owner();await using var session=new GameSession(8,owner);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Capsule",0,100,1,1,template.Stats,38,0,450,234,5,0,template.SourceHash)
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Skills=[new(197,1,3)],
            Progression=LocalProgressionState.Empty with {GrowType=5,Experience=5317313722,Sp=100,Tp=10,Hp=100,Mp=80}}};
        owner.Account=new("local",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        owner.Assets=new(session.Id,1,1,1,[]){PersonalCargoCapacity=0};owner.Status=LocalLevel100CapsuleStatus.Used;
        var frames=new List<WirePacket>();bool fail=false;
        var context=new RouteContext(session,(raw,_)=>
        {
            Check.True(owner.Commands.Count>0,"Projection preceded owner result");
            if(fail)throw new IOException("Synthetic capsule send failure");
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=Handlers().Capsule;var packet=Packet(507,Use);
        foreach(var success in new[]{LocalLevel100CapsuleStatus.Used,LocalLevel100CapsuleStatus.Replay})
        {
            owner.Status=success;frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]
                {(1,507),(0,2),(0,2),(0,19),(0,356),(0,561),(0,21),(0,13),(0,14),(0,53),(0,413),(0,13),(0,13)}));
            // Complete gameplay projection includes the authoritative mileage
            // wallet, then clears both native Weiyang containers when empty.
            Check.Bytes(new byte[]{47,0,0},frames[^2].Body);
            Check.Bytes(new byte[]{48,0,0},frames[^1].Body);
            Check.Bytes(Convert.FromHexString(success==LocalLevel100CapsuleStatus.Used?"01690000C1000000":"000000690000C1000000"),frames[0].Body);
            Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)1,frames[2].Body[0]);
            Check.Equal(5317313722UL,BinaryPrimitives.ReadUInt64LittleEndian(frames[2].Body.AsSpan(23)));
            Check.True(frames.All(f=>f.Compressed?f.Opcode==356&&f.Sequence==0:f.Sequence==Sequence));
            Check.True(frames.All(f=>f.Opcode!=34));
        }
        foreach(var rejection in new[]{LocalLevel100CapsuleStatus.Rejected,LocalLevel100CapsuleStatus.PersistenceFailure})
        {
            owner.Status=rejection;frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.Equal(1,frames.Count);Check.Bytes(Convert.FromHexString("000000690000C1000000"),frames[0].Body);
        }
        owner.Status=LocalLevel100CapsuleStatus.Used;frames.Clear();fail=true;int before=owner.Commands.Count;
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(before+1,owner.Commands.Count);Check.Equal(0,frames.Count);fail=false;
        owner.Assets=owner.Assets! with {CharacterId=2};
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(0,frames.Count);owner.Status=LocalLevel100CapsuleStatus.LeaseLost;
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
    }
}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Native byte vectors and synthetic owner outcomes. These do not claim client
// execution or retest the ticket planner and SQLite transaction underneath.
internal static class QuestTicketProtocolTests
{
    private const ushort Sequence=0x2345;
    private static readonly byte[] NativeUse=Convert.FromHexString("69000000000000820000000000000000000000");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest ticket native507 nineteen-byte fields ACK tails and1422 template boundary",Wire);
        yield return("Quest ticket routes preserve communicator239 and past1422 zero and adapt every owner field",Routes);
        yield return("Quest ticket Host publishes ACK before committed projections and keeps preview rejection and send failure bounded",Projection);
        yield return("Equipment unlock facts survive profile reload and project native masks in both actor formats",SlotUnlockProjection);
    }
    private static Task Wire()
    {
        var dto=LocalQuestTicketPackets.Read(NativeUse);
        Check.Equal(new LocalQuestTicketDto(105,0,0,130,0,0),dto);
        Check.Bytes(Convert.FromHexString("0169000082000000"),LocalQuestTicketPackets.Accepted(dto));
        Check.Bytes(Convert.FromHexString("00000069000082000000"),LocalQuestTicketPackets.Rejected(dto));
        Check.Equal(uint.MaxValue,LocalQuestTicketPackets.ReadPreview(Convert.FromHexString("FFFFFFFF")));
        Check.Bytes(new byte[]{1},LocalQuestTicketPackets.PreviewResult(true));
        Check.Bytes(new byte[]{0,0,0},LocalQuestTicketPackets.PreviewResult(false));
        for(int length=0;length<19;length++)
            Check.Throws<ProtocolException>(()=>LocalQuestTicketPackets.Read(NativeUse[..length]));
        Check.Throws<ProtocolException>(()=>LocalQuestTicketPackets.Read(NativeUse.Concat(new byte[]{0}).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalQuestTicketPackets.Read(new byte[]{0xfb,1}.Concat(NativeUse).ToArray()));
        foreach(int length in new[]{0,1,2,3,5})
            Check.Throws<ProtocolException>(()=>LocalQuestTicketPackets.ReadPreview(new byte[length]));
        // Semantic fields stay intact for the owner to reject. A nonzero field
        // must not be truncated into the native zero-argument operation.
        var opaque=LocalQuestTicketPackets.Read(Convert.FromHexString("FFFF7F7856341204030201DDCCBBAA44332211"));
        Check.Equal(new LocalQuestTicketDto(ushort.MaxValue,127,0x12345678,0x01020304,0xAABBCCDD,0x11223344),opaque);
        return Task.CompletedTask;
    }
    private sealed class Original(string name):IFrameHandler
    {
        public int Calls;public WirePacket? Last;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls++;Last=packet;return ValueTask.FromResult(new RouteResult(name));}
    }
    private sealed class Owner:ICommandExecutor
    {
        public LocalQuestTicketStatus Status=LocalQuestTicketStatus.Rejected;
        public List<SessionCommand> Commands {get;}=[];
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot? Assets;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Commands.Add(command);
            return ValueTask.FromResult(new CommandEffect("SyntheticQuestTicket",new LocalQuestTicketOutcome(Status,Account,Assets,"Synthetic ticket result")));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static (Dictionary<ushort,IFrameHandler> Routes,Original Communicator,Original Past,Original Other) Handlers()
    {
        var communicator=new Original("Communicator");var past=new Original("Past");var other=new Original("Other");
        var routes=new LocalQuestTicketModule(new LocalGameplayRulesTests.QuestCatalog()).Routes(
        [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),communicator),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),past),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,393),other)]).ToArray();
        Check.Equal(3,routes.Length);_ =new RouteRegistry(routes);
        return(routes.ToDictionary(x=>x.Key.Opcode,x=>x.Value),communicator,past,other);
    }
    private static async Task Routes()
    {
        var owner=new Owner{Account=LocalAccountSnapshot.Empty(Guid.NewGuid())};await using var session=new GameSession(8,owner);
        var context=new RouteContext(session,(_,_)=>throw new InvalidOperationException("Delegated route sent a ticket response"),(_,_)=>ValueTask.CompletedTask);
        var handlers=Handlers();Check.True(ReferenceEquals(handlers.Other,handlers.Routes[393]));
        byte[] communicator=Convert.FromHexString("69000000000000EF0000000000000000000000");
        Check.Equal("Communicator",(await handlers.Routes[507].HandleAsync(Packet(507,communicator),context,default)).Outcome);
        Check.Equal(1,handlers.Communicator.Calls);Check.Bytes(communicator,handlers.Communicator.Last!.Body);
        Check.Equal("Past",(await handlers.Routes[1422].HandleAsync(Packet(1422,new byte[4]),context,default)).Outcome);
        Check.Equal(1,handlers.Past.Calls);Check.Equal(0,owner.Commands.Count);
        foreach(var packet in new[]{Packet(507,NativeUse[..18]),Packet(1422,new byte[3])})
            await Check.ThrowsAsync<ProtocolException>(async()=>await handlers.Routes[packet.Opcode].HandleAsync(packet,context,default));
        Check.Equal(0,owner.Commands.Count);

        var frames=new List<WirePacket>();context=context with {SendAsync=(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;}};
        byte[] opaque=Convert.FromHexString("FFFF7F7856341204030201DDCCBBAA44332211");
        await handlers.Routes[507].HandleAsync(Packet(507,opaque),context,default);
        Check.Equal(new LocalQuestTicketCommand(ushort.MaxValue,127,0x12345678,0x01020304,0xAABBCCDD,0x11223344,Sequence),owner.Commands.Single());
        Check.Equal(1,frames.Count);Check.Equal(10,frames[0].Body.Length);frames.Clear();
        owner.Status=LocalQuestTicketStatus.Preview;
        await handlers.Routes[1422].HandleAsync(Packet(1422,Convert.FromHexString("D6DC9A00")),context,default);
        Check.Equal(new LocalQuestTicketPreviewCommand(0x009ADCD6),owner.Commands.Last());
        Check.Equal(1,frames.Count);Check.Bytes(new byte[]{1},frames[0].Body);
        Check.Equal(1,handlers.Past.Calls);Check.Equal(1,handlers.Communicator.Calls);
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Facts(Guid owner)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Skills=[new(197,1,3)],
            Progression=LocalProgressionState.Empty with {GrowType=0x21,Sp=100,Tp=10,Hp=100,Mp=80},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(649,1)}};
        var character=new LocalCharacter(1,0,"Ticket",0,75,1,1,template.Stats,38,0,450,234,5,0,template.SourceHash){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return(account,new(owner,1,1,1,[]){PersonalCargoCapacity=0});
    }
    private static async Task Projection()
    {
        var owner=new Owner();await using var session=new GameSession(8,owner);
        (owner.Account,owner.Assets)=Facts(session.Id);owner.Status=LocalQuestTicketStatus.Used;
        var frames=new List<WirePacket>();bool fail=false;
        var context=new RouteContext(session,(raw,_)=>
        {
            Check.True(owner.Commands.Count>0,"Projection preceded owner completion");
            if(fail)throw new IOException("Synthetic ticket send failure");
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handlers=Handlers();var packet=Packet(507,NativeUse);
        await handlers.Routes[507].HandleAsync(packet,context,default);
        Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]
            {(1,507),(0,2),(0,2),(0,19),(0,356),(0,561),(0,21),(0,13),(0,14),(0,53),(0,413),(0,13),(0,13)}));
        Check.Bytes(Convert.FromHexString("0169000082000000"),frames[0].Body);
        Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)1,frames[2].Body[0]);
        Check.Equal((byte)1,frames[2].Body[127]); // Committed649 unlocks support immediately after ACK507.
        Check.True(frames.All(f=>f.Compressed?f.Opcode==356&&f.Sequence==0:f.Sequence==Sequence));
        Check.True(frames.Single(f=>f.Opcode==356).Compressed);Check.True(frames.All(f=>f.Opcode!=34));

        foreach(var status in new[]{LocalQuestTicketStatus.Rejected,LocalQuestTicketStatus.PersistenceFailure})
        {
            owner.Status=status;frames.Clear();await handlers.Routes[507].HandleAsync(packet,context,default);
            Check.Equal(1,frames.Count);Check.Bytes(Convert.FromHexString("00000069000082000000"),frames[0].Body);
        }
        owner.Status=LocalQuestTicketStatus.Preview;frames.Clear();
        await handlers.Routes[1422].HandleAsync(Packet(1422,Convert.FromHexString("D6DC9A00")),context,default);
        Check.Equal(1,frames.Count);Check.Equal((ushort)1422,frames[0].Opcode);Check.Bytes(new byte[]{1},frames[0].Body);
        owner.Status=LocalQuestTicketStatus.Rejected;frames.Clear();
        await handlers.Routes[1422].HandleAsync(Packet(1422,Convert.FromHexString("D6DC9A00")),context,default);
        Check.Equal(1,frames.Count);Check.Bytes(new byte[]{0,0,0},frames[0].Body);

        owner.Status=LocalQuestTicketStatus.Replay;frames.Clear();fail=true;int before=owner.Commands.Count;
        await Check.ThrowsAsync<IOException>(async()=>await handlers.Routes[507].HandleAsync(packet,context,default));
        Check.Equal(before+1,owner.Commands.Count);Check.Equal(0,frames.Count);fail=false;
        await handlers.Routes[507].HandleAsync(packet,context,default);Check.Equal((ushort)507,frames[0].Opcode);
        Check.Bytes(Convert.FromHexString("00000069000082000000"),frames[0].Body);
        Check.True(frames.Any(f=>f.Class==0&&f.Opcode==13)&&frames.Any(f=>f.Class==0&&f.Opcode==356));
        // A malformed committed projection cannot publish even its success ACK.
        frames.Clear();owner.Assets=owner.Assets! with {CharacterId=2};
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await handlers.Routes[507].HandleAsync(packet,context,default));
        Check.Equal(0,frames.Count);owner.Status=LocalQuestTicketStatus.LeaseLost;
        await Check.ThrowsAsync<ProtocolException>(async()=>await handlers.Routes[507].HandleAsync(packet,context,default));
        Check.Equal(0,frames.Count);
    }

    private static Task SlotUnlockProjection()
    {
        var c=Facts(Guid.NewGuid()).Account.Selected!;
        foreach(byte mask in new byte[]{0,1,2,3,16,17,18,19})
        {
            // Level100 and the first halves alone must not unlock equipment.
            var cleared=ImmutableDictionary<ushort,byte>.Empty.Add(674,1).Add(675,1).Add(2635,1).Add(999,1);
            if((mask&1)!=0)cleared=cleared.Add(649,1);
            if((mask&2)!=0)cleared=cleared.Add(650,1);
            if((mask&16)!=0)cleared=cleared.Add(2636,1);
            var profile=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=cleared}};
            string stored=System.Text.Json.JsonSerializer.Serialize(profile);
            var restored=System.Text.Json.JsonSerializer.Deserialize<LocalGameplayProfile>(stored)!;
            var view=LocalEntryModule.View(c with {Level=100,Gameplay=restored});
            Check.Equal(mask,view.EquipmentSlotMask);
            foreach(bool full in new[]{false,true})
            {
                var expected=LocalEntryPackets.Mode1(view with {EquipmentSlotMask=0},full);
                Check.Equal((byte)0,expected[127]);expected[127]=mask;
                Check.Bytes(expected,LocalEntryPackets.Mode1(view,full));
            }
            var mode3=LocalEntryPackets.Mode3(view with {EquipmentSlotMask=0});
            Check.Equal((byte)0,mode3[119]);mode3[119]=mask;
            Check.Bytes(mode3,LocalEntryPackets.Mode3(view));
            Check.Equal(stored,System.Text.Json.JsonSerializer.Serialize(restored));
        }
        return Task.CompletedTask;
    }
}

using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EpicExchangeModeProtocolTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Epic exchange C1561 modes3 and5 parse exact fields and reject mode4 and unknown modes",Requests);
        yield return ("Epic exchange Host C1561 modes3 and5 preserve success failure tails and inventory before ACK",Host);
    }

    // Independent public protocol vector: slot17, source7102, result7121.
    private static byte[] Body(uint mode)
    {
        var body=Convert.FromHexString("11000000BE1B0000D11B000000000000");
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12),mode);return body;
    }
    private static Task Requests()
    {
        Check.Equal(new LocalEpicExchangeRequest(17,7102,7121,5),LocalEpicExchangePackets.Read(Body(5)));
        Check.Equal(new LocalEpicExchangeRequest(17,7102,7121,3),LocalEpicExchangePackets.Read(Body(3)));
        Check.Bytes([1,3,0,0,0],LocalEpicExchangePackets.Succeeded());
        Check.Bytes([1,5,0,0,0],LocalEpicExchangePackets.Succeeded(5));
        Check.Throws<ProtocolException>(()=>LocalEpicExchangePackets.Succeeded(4));
        Check.Bytes([0,0,0,5,0,0,0],LocalEpicExchangePackets.Rejected(0,5));
        Check.Bytes([0,0x34,0x12,3,0,0,0],LocalEpicExchangePackets.Rejected(0x1234));
        foreach(uint mode in new uint[]{0,1,2,4,6,255,uint.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalEpicExchangePackets.Read(Body(mode)));
        foreach(var malformed in new byte[][]{Body(5)[..15],[..Body(5),(byte)0],
            new PacketWriter(16).U32(0x8000).U32(400230176).U32(400350507).U32(5).Bytes(),
            new PacketWriter(16).U32(9).U32(0).U32(400350507).U32(5).Bytes(),
            new PacketWriter(16).U32(9).U32(400230176).U32(0x80000000).U32(5).Bytes()})
            Check.Throws<ProtocolException>(()=>LocalEpicExchangePackets.Read(malformed));
        return Task.CompletedTask;
    }

    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"EpicModeBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    // The owner deliberately supplies an already-decided business outcome.
    // This test isolates the real Host parser, projection order and mode echo.
    private sealed class Executor:ICommandExecutor
    {
        public bool Accept {get;set;}=true;
        public readonly List<byte> Modes=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var character=TownRouteCatalogTests.Character(100);
            var account=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
            var assets=new LocalAssetsSnapshot(context.SessionId,1,character.Id,character.Revision,[]);
            if(command is ObserveFrameCommand)return ValueTask.FromResult(new CommandEffect("Boot",new Boot(account,assets)));
            var craft=(LocalEquipmentCraftCommand)command;Modes.Add(craft.Mode);
            var result=Accept?new LocalEquipmentCraftResult(true,0,0,0,-1,0,0):null;
            return ValueTask.FromResult(new CommandEffect("Craft",new LocalEquipmentCraftOutcome(account,assets,result,Reason:Accept?null:"Synthetic business refusal")));
        }
    }
    private static async Task Host()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalEquipmentCraftModule.Routes().Single(route=>route.Key.Opcode==1561).Value;
        async Task Send(byte[] body)
        {
            frames.Clear();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1561,27,false,body,[]),context,default);
        }
        foreach(byte mode in new byte[]{3,5})
        {
            executor.Accept=true;await Send(Body(mode));
            Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(1,1561)}));
            Check.Equal(mode,executor.Modes.Last());Check.Bytes([1,mode,0,0,0],frames[1].Body);
            executor.Accept=false;await Send(Body(mode));
            Check.Equal(1,frames.Count);Check.Bytes([0,0,0,mode,0,0,0],frames[0].Body);
        }
        int calls=executor.Modes.Count;
        foreach(uint mode in new uint[]{0,1,2,4,6,255,uint.MaxValue})
        {
            await Send(Body(mode));Check.Equal(1,frames.Count);
            Check.Bytes(new PacketWriter(7).U8(0).U16(0).U32(mode).Bytes(),frames[0].Body);
            Check.Equal(calls,executor.Modes.Count);
        }
        await Send(Body(5)[..12]);Check.Bytes([0,0,0,3,0,0,0],frames.Single().Body);
    }
}

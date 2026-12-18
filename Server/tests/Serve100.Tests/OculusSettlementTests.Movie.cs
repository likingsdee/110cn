using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusSettlementTests
{
    private static async Task MovieHandoff()
    {
        LocalOculusPackets.ReadMovieCompleted([1]);
        foreach(byte[] invalid in new byte[][]{[],[0],[2],[1,0]})
        {
            bool rejected=false;
            try{LocalOculusPackets.ReadMovieCompleted(invalid);}catch(ProtocolException){rejected=true;}
            Check.True(rejected);
        }
        foreach(ushort mode in new ushort[]{0,2,6})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
            Configure(f);await f.EnterOwner();
            var prior=await Capture(f);
            Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);
            await Unchanged(f,prior);
            await Clear(f,mode);
            prior=await Capture(f);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);
            await Unchanged(f,prior);
            var entry=await Send(f,Boss(f));Check.Equal(LocalDungeonSettlementStatus.Entered,entry.Result);
            var frames=new List<WirePacket>();
            var context=new RouteContext(f.Owner,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask);
            await LocalDungeonSettlementModule.ProjectConfirmationAsync(entry,context,99,f.Token);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1771,115}));
            prior=await Capture(f);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Send(f,Play())).Result);await Unchanged(f,prior);
            var handler=LocalDungeonSettlementModule.Routes([]).Single(p=>p.Key.Opcode==1645).Value;
            frames.Clear();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1645,100,false,[1],[]),context,f.Token);
            Check.True(State(f)!.OculusMovieCompleted);Check.Equal(1,frames.Count);Check.Equal((ushort)31,frames[0].Opcode);Check.Bytes([0],frames[0].Body);
            await Unchanged(f,prior,settlement:false);
            prior=await Capture(f);frames.Clear();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1645,101,false,[1],[]),context,f.Token);
            Check.Equal(0,frames.Count);await Unchanged(f,prior);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Send(f,Play())).Result);
        }
    }
}

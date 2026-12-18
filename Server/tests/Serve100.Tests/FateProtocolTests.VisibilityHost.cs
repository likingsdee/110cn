using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FateProtocolTests
{
    private sealed record VisibilitySeed(LocalAccountSnapshot Account):SessionCommand;
    private sealed record VisibilityOutcome(LocalAccountSnapshot Account):IModuleOutcome
    {
        public string Status=>"seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account];
    }
    private sealed class VisibilityOwner:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("seed",new VisibilityOutcome(((VisibilitySeed)command).Account)));
    }
    private sealed class VisibilityCatalog:ILocalFateCatalog
    {public LocalFateDefinition? Definition{get;}=FateRulesTests.Definition();}
    private sealed class VisibilityEntry(List<WirePacket> frames):IFrameHandler
    {
        public int Calls;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {Check.Equal(1,frames.Count);Calls++;return ValueTask.FromResult(new RouteResult("VisibilityProbe"));}
    }
    private static async Task HostEventVisibility()
    {
        foreach(var schedule in new LocalBattlePassSchedule?[]{null,LocalBattlePassSchedule.Permanent,new(1,1900000000)})
        {
            await using var session=new GameSession(8,new VisibilityOwner());
            var character=new LocalCharacter(1,0,"visibility",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,1,0,0,0,0,"");
            var account=LocalAccountSnapshot.Empty(session.Id) with {Phase=LocalEntryPhase.Selected,Characters=[character],Selected=character};
            await session.SubmitAsync(new VisibilitySeed(account));
            var frames=new List<WirePacket>();var inner=new VisibilityEntry(frames);
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
            var handler=LocalFateModule.Routes([new(key,inner)],new VisibilityCatalog(),schedule).Single(row=>row.Key==key).Value;
            var context=new RouteContext(session,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,317,[]),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(request,context,default);
            Check.Equal(1,inner.Calls);Check.Equal(1,frames.Count);var frame=frames[0];
            Check.Equal((byte)0,frame.Class);Check.Equal((ushort)108,frame.Opcode);Check.Equal((ushort)317,frame.Sequence);
            var body=frame.Body;int count=BinaryPrimitives.ReadUInt16LittleEndian(body);
            ushort[] expected=schedule is null?[4171,2554,2156,266,2535,414,2284,462,482,2449]:[4171,2520,2554,2156,266,2535,414,2284,462,482,2449];
            Check.Equal(expected.Length,count);
            for(int index=0;index<count;index++)
            {
                int offset=2+15*index;Check.Equal(expected[index],BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset)));
                Check.True(body.AsSpan(offset+2,13).IndexOfAnyExcept((byte)0)<0);
            }
            bool timed=schedule?.ActivityEndsAt is not null;
            int extra=2+15*count;Check.Equal((byte)(timed?1:0),body[extra]);
            Check.Equal(extra+(timed?51:1),body.Length);
            if(timed)
            {
                Check.Equal((ushort)2520,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(extra+1)));
                Check.Equal(schedule!.ActivityEndsAt!.Value,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(extra+3)));
                Check.True(body.AsSpan(extra+7).IndexOfAnyExcept((byte)0)<0);
            }
            Check.True(ReferenceEquals(account,session.Snapshot.Get<LocalAccountSnapshot>()));
        }
    }
}

using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BattlePassExperienceItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass experience item complete resource family rejects unknown qualifiers",Resources);
        yield return("Battle Pass experience item native507 action245 reaches the account owner instead of quest-ticket fallback",Routing);
    }
    private sealed class ProbeExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Synthetic experience-item owner reached");
    }
    private sealed class Fallback:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("SyntheticWrongQuestTicketFallback"));
    }
    private static async Task Routing()
    {
        await using var session=new GameSession(8,new ProbeExecutor());
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,507);
        var route=LocalBattlePassModule.Routes([new(key,new Fallback())],()=>null).Single(row=>row.Key==key).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,279,
            Convert.FromHexString("57000000000000F50000000000000000000000")),TransportKind.Game,PacketDirection.ClientToServer);
        var context=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        foreach(uint action in new uint[]{65,72,77,136,239,241})
        {
            var body=packet.Body.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),action);
            var other=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,280,body),TransportKind.Game,PacketDirection.ClientToServer);
            Check.Equal("SyntheticWrongQuestTicketFallback",(await route.HandleAsync(other,context,default)).Outcome);
        }
        string? failure=null;
        try{await route.HandleAsync(packet,context,default);}
        catch(InvalidOperationException error){failure=error.Message;}
        Check.Equal("Synthetic experience-item owner reached",failure!);
    }
}

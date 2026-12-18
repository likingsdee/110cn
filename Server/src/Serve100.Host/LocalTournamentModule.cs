using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Included inside LocalRevivalModule's existing scene projection gate.
public static class LocalTournamentModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:449 or 450})yield return route;
        foreach(ushort opcode in new ushort[]{449,450})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    public static byte[] Information(LocalDungeonState run)
    {
        var tournament=LocalTournamentRules.Validate(run);
        var display=new List<IReadOnlyList<LocalTournamentWireDisplay>>(4);
        for(int round=0;round<4;round++)
        {
            int count=16>>round,step=1<<round;
            var rows=new List<LocalTournamentWireDisplay>(count){new(0,0)};
            for(int index=1;index<count;index++)rows.Add(new(tournament.Bracket[(index+1)*step-2].Code,0));
            display.Add(rows);
        }
        var opponents=run.Definition!.Start.Monsters.Select((m,i)=>new LocalTournamentWireOpponent(
            checked((ushort)(run.ActorFirst+i)),m.Code,m.Level,m.Type)).ToArray();
        return LocalTournamentPackets.Info(run.Definition.Id,run.Definition.Difficulty,display,opponents);
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==449){LocalTournamentPackets.ReadCards(packet.Body);command=new LocalTournamentCardsCommand();}
            else{var claim=LocalTournamentPackets.ReadClaim(packet.Body);command=new LocalTournamentClaimCommand(claim.Group,claim.Card);}
            var response=await context.Session.SubmitAsync(command,token);
            var outcome=response.Outcome as LocalTournamentOutcome??throw new ProtocolException("Unexpected tournament owner result");
            await context.RecordResultAsync("LocalTournament"+outcome.Result,$"run={outcome.Run.RunId}; group={outcome.Group}; card={outcome.Card}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            switch(outcome.Result)
            {
                case LocalTournamentStatus.Cards:
                    await Reply(LocalTournamentPackets.CardsAccepted());break;
                case LocalTournamentStatus.Claimed:
                case LocalTournamentStatus.Replay:
                    var assets=outcome.Assets??throw new ProtocolException("Tournament claim omitted committed assets");
                    byte[] bagBody=context.Client110Bridge?Client110DungeonModule.BuildBagN13(assets):LocalAssetsModule.BagPacket(assets);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,bagBody),token);
                    await Reply(LocalTournamentPackets.ClaimAccepted(outcome.Card));break;
                case LocalTournamentStatus.Rejected:
                case LocalTournamentStatus.PersistenceFailure:
                    await Reply(packet.Opcode==449?LocalTournamentPackets.CardsRejected(4):[0,4,0]);break;
                default:throw new ProtocolException(outcome.Reason??"Tournament owner lost");
            }
            return new("LocalTournament"+outcome.Result,outcome.Reason);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
        }
    }
}

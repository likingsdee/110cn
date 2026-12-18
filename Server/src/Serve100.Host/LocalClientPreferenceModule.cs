using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalClientPreferenceModule
{
    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        SessionCommand command;
        if(context.Client110Bridge)
        {
            if(packet.Opcode==Client110PreferencePackets.CinematicSkipOpcode)
            {
                ushort movie=Client110PreferencePackets.ReadCinematicSkip(packet.Body);
                if(movie>=30000)return new("Client110CinematicSkipAccepted");
                command=new LocalCinematicSkipCommand(movie);
            }
            else if(packet.Opcode==Client110PreferencePackets.QuestNotificationsOpcode)
            {
                var quests=Client110PreferencePackets.ReadQuestNotifications(packet.Body);
                if(quests.Any(id=>id>=30000))return new("Client110QuestNotificationsAccepted");
                command=new LocalQuestNotificationsCommand(quests);
            }
            else throw new ProtocolException("Unknown client preference request");
        }
        else
        {
            command=packet.Opcode switch
            {
                LocalClientPreferencePackets.CinematicSkipOpcode=>new LocalCinematicSkipCommand(LocalClientPreferencePackets.ReadCinematicSkip(packet.Body)),
                LocalClientPreferencePackets.QuestNotificationsOpcode=>new LocalQuestNotificationsCommand(LocalClientPreferencePackets.ReadQuestNotifications(packet.Body)),
                _=>throw new ProtocolException("Unknown client preference request")
            };
        }
        var effect=await context.Session.SubmitAsync(command,token);
        if(effect.Outcome is not LocalGameplayOutcome outcome)throw new ProtocolException("Unexpected client preference owner result");
        if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Client preference owner was retired");
        // Both native writers continue locally without an ACK consumer. A skip
        // records only the preference; it never advances a movie quest or combat.
        return new(packet.Opcode==1417?"LocalCinematicSkip"+outcome.Result:"LocalQuestNotifications"+outcome.Result,outcome.Reason);
    }
}

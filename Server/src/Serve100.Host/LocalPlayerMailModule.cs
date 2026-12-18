using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native ordinary player-mail adapter; its shared Game transaction remains the only asset owner.</summary>
public static class LocalPlayerMailModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(byte group=6)
    {
        foreach(ushort opcode in new ushort[]{94,315,324})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode,group));
    }
    private sealed class Handler(ushort opcode,byte group) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalPlayerMailCommand command;
            try
            {
                if(opcode==324)
                {
                    var query=LocalPlayerMailPackets.ReadRecipient(packet.Body,LocalMailBodyForm.NativeFields);
                    RequireLocalServer(query.RecipientServer);
                    command=new LocalPlayerMailRecipientCommand(packet.Sequence,query.Name);
                }
                else
                {
                    var send=LocalPlayerMailPackets.ReadSend(opcode,packet.Body,LocalMailBodyForm.NativeFields);
                    RequireLocalServer(send.RecipientServer);
                    command=new LocalPlayerMailSendCommand(packet.Sequence,send.Recipient,send.Gold,
                        send.Attachments.Select(a=>new LocalPlayerMailAttachmentInput(a.Space,a.Slot,a.TemplateId,a.Count)).ToImmutableArray(),
                        send.Body,send.SpecialRecipient);
                }
            }
            catch(ProtocolException ex)
            {
                await Record("Rejected",ex.Message,LocalPlayerMailError.Invalid);
                await Ack(LocalCommercePackets.Rejected(Error(LocalPlayerMailError.Invalid,opcode)));
                return new("LocalPlayerMailRejected",ex.Message);
            }
            var before=command is LocalPlayerMailSendCommand?context.Session.Snapshot.Get<LocalAssetsSnapshot>():null;
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalPlayerMailOutcome??throw new ProtocolException("Player mail owner omitted its result");
            await Record(outcome.Result.ToString(),outcome.Reason,outcome.Error);
            if(outcome.Result==LocalPlayerMailStatus.LeaseLost)throw new ProtocolException("Player mail account owner is retired");
            if(outcome.Result is LocalPlayerMailStatus.Rejected or LocalPlayerMailStatus.PersistenceFailure)
            {
                await Ack(LocalCommercePackets.Rejected(Error(outcome.Error,opcode)));
                return new("LocalPlayerMail"+outcome.Result,outcome.Reason);
            }
            if(command is LocalPlayerMailRecipientCommand)
            {
                var recipient=outcome.Recipient??throw new ProtocolException("Player mail recipient query omitted its admitted character");
                await Ack(LocalPlayerMailPackets.RecipientAccepted(recipient.Name,group,recipient.Level,recipient.Job,recipient.Gameplay.Progression.GrowType));
            }
            else
            {
                var assets=outcome.Assets??throw new ProtocolException("Player mail send omitted its committed sender assets");
                await Ack(LocalPlayerMailPackets.Accepted());
                if(outcome.Result==LocalPlayerMailStatus.Sent&&before is not null&&LocalInventoryAcquisitionModule.CanProjectDelta(before,assets))
                    await LocalInventoryAcquisitionModule.SendDeltaAsync(context,packet.Sequence,before,assets,token);
                else
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)),token);
            }
            return new("LocalPlayerMail"+outcome.Result);
            // Native 4032A30 resolves zero to the current player's server. A selected
            // explicit server must match the same server advertised by our query ACK.
            void RequireLocalServer(byte server)
            {if(server!=0 && server!=group)throw new ProtocolException("Player mail recipient server is not hosted here");}
            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            ValueTask Record(string status,string? reason,LocalPlayerMailError error)=>context.RecordResultAsync("LocalPlayerMail"+status,
                System.Text.Json.JsonSerializer.Serialize(new{Opcode=opcode,Reason=reason,Error=error,ClientUI="NOT_OBSERVED"}));
        }
    }
    // Source-derived native UI error branches. No unsupported special-recipient mode is acknowledged as a send.
    private static ushort Error(LocalPlayerMailError error,ushort opcode)=>checked((ushort)(opcode==324
        ?error switch{LocalPlayerMailError.RecipientMissing=>21,LocalPlayerMailError.SelfSend=>7,_=>2}
        :error switch
        {
            LocalPlayerMailError.RecipientMissing=>3,LocalPlayerMailError.SelfSend=>7,LocalPlayerMailError.InsufficientGold=>10,
            LocalPlayerMailError.ReceiverGoldLimit=>14,LocalPlayerMailError.Empty=>22,LocalPlayerMailError.NotTradable=>23,
            LocalPlayerMailError.DailyGoldLimit=>95,LocalPlayerMailError.ItemLocked=>214,LocalPlayerMailError.AccountBound=>217,
            LocalPlayerMailError.LimitedPeriod=>219,LocalPlayerMailError.SenderLevel=>227,LocalPlayerMailError.ExpiredItem=>235,_=>17
        }));
}

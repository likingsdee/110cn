using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalAvatarConversionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<uint,uint> prepare)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.AvatarConversion,new Handler(prepare))):route;
    }
    private static string FailureMessage(string? reason)=>reason switch
    {
        "This ticket does not list the selected avatar" or "Conversion input is not listed by this ticket's PVF"
            =>"所选装扮不在该变更券的转换清单中，请核对券说明和目标装扮。",
        "Conversion requires a ready town" or "Conversion requires a living town character"=>"请在城镇中使用装扮变更券。",
        "Conversion source identity or qualification changed"=>"变更券状态或使用条件已变化，请重新确认道具。",
        _=>"装扮无法变更，请选择该券支持的永久、未锁定装扮，并放入装扮栏。"
    };
    private sealed class Handler(Action<uint,uint> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalItemActionModule.Request(context);
            bool replay=context.Session.Snapshot.Get<LocalAvatarConversionReplay>()?.Request is {} previous
                &&previous.Sequence==packet.Sequence&&previous.SourceSlot==dto.Slot&&previous.AvatarSlot==dto.Argument1
                &&previous.List==dto.List&&previous.Reserved==dto.Reserved&&previous.Action==dto.Action&&previous.TargetList==dto.Argument0;
            if(!replay)try
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()??throw new InvalidDataException("Conversion has no account");
                var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Conversion has no inventory");
                var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==dto.Slot)
                    ??throw new InvalidDataException("Conversion source slot is empty");
                var target=account.Selected?.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==dto.Argument1)
                    ??throw new InvalidDataException("Conversion target slot is empty");
                await Task.Run(()=>prepare(source.Template.TemplateId,target.Template.TemplateId),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,LocalQuestTicketPackets.Rejected(dto)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,
                    LocalServerNoticePackets.Announcement(FailureMessage(ex.Message))),token);
                await context.RecordResultAsync("LocalAvatarConversionRejected",ex.Message);return new("LocalAvatarConversionRejected",ex.Message);
            }
            if(dto.Argument1>ushort.MaxValue)throw new ProtocolException("Conversion target exceeds native slot width");
            var result=await context.Session.SubmitAsync(new LocalAvatarConversionCommand(packet.Sequence,dto.Slot,(ushort)dto.Argument1,dto.List,dto.Reserved,dto.Action,dto.Argument0),token);
            var outcome=result.Outcome as LocalAvatarConversionOutcome??throw new ProtocolException("Conversion owner omitted its result");
            if(outcome.Result==LocalAvatarConversionStatus.LeaseLost)throw new ProtocolException("Conversion account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            bodies.Add((1,507,outcome.Result==LocalAvatarConversionStatus.Used?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto)));
            if(outcome.Result is LocalAvatarConversionStatus.Rejected or LocalAvatarConversionStatus.PersistenceFailure)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    outcome.Result==LocalAvatarConversionStatus.PersistenceFailure?"装扮变更保存失败，请稍后重试。":FailureMessage(outcome.Reason))));
            if(outcome.Result is LocalAvatarConversionStatus.Used or LocalAvatarConversionStatus.Replay)
            {
                var character=outcome.Account.Selected??throw new ProtocolException("Conversion omitted its character");
                var assets=outcome.Assets??throw new ProtocolException("Conversion omitted its inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAvatarConversion"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.Slot,dto.Argument1,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarConversion"+outcome.Result,outcome.Reason);
        }
    }
}

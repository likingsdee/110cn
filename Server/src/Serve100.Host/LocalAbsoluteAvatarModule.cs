using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAbsoluteAvatarModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,uint,IEnumerable<uint>> prepare,bool client110=false)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1113),new Handler(prepare,client110));}
    private sealed class Handler(Action<byte,uint,IEnumerable<uint>> prepare,bool client110):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAbsoluteAvatarPackets.Read(packet.Body);
            var request=new LocalAbsoluteAvatarCompoundCommand(packet.Sequence,dto.Source,dto.Product,dto.Ability,dto.Inputs.Select(x=>new LocalAbsoluteAvatarInput(x.Slot,x.TemplateId)).ToImmutableArray());
            try
            {
                var snapshot=context.Session.Snapshot;
                var character=snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("Absolute compound has no selected character");
                var assets=snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Absolute compound has no source bag");
                uint source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==dto.Source)?.Template.TemplateId
                    ??throw new InvalidDataException("Absolute compound source is absent");
                await Task.Run(()=>prepare(character.Job,source,dto.Inputs.Select(x=>x.TemplateId)),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1113,packet.Sequence,LocalAbsoluteAvatarPackets.Rejected()),token);
                await context.RecordResultAsync("LocalAbsoluteAvatarRejected",ex.Message);return new("LocalAbsoluteAvatarRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalAbsoluteAvatarOutcome??throw new ProtocolException("Absolute compound omitted its owner result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Absolute compound owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,1113,result.Result==LocalAvatarCompoundStatus.Used?LocalAbsoluteAvatarPackets.Accepted(dto,result.Product!.Slot):LocalAbsoluteAvatarPackets.Rejected())};
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c=result.Account.Selected!;
                if(client110)
                {
                    bodies.Add((0,13,Client110FestivalItemsModule.OrdinaryBagPacket188(result.Assets!)));
                    bodies.Add((0,13,Client110FestivalItemsModule.AvatarBagPacket188(c)));
                }
                else
                {
                    bodies.Add((0,13,LocalAssetsModule.BagPacket(result.Assets!)));
                    bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)));
                }
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAbsoluteAvatar"+result.Result,result.Reason??"Committed authoritative result; ClientUI NOT_OBSERVED");
            return new("LocalAbsoluteAvatar"+result.Result,result.Reason);
        }
    }
}

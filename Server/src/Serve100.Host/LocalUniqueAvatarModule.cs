using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalUniqueAvatarModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,IEnumerable<uint>> prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1787),new Handler(prepare));}
    public static KeyValuePair<RouteKey,IFrameHandler> WithGauge(KeyValuePair<RouteKey,IFrameHandler> route,ILocalAssetsStore store)
        =>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
            ?new(route.Key,new GaugeHandler(route.Value,store)):route;
    private sealed class GaugeHandler(IFrameHandler inner,ILocalAssetsStore store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered"&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{},Phase:LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady} account)
            {
                var gauge=await store.ReadUniqueAvatarGaugeAsync(account,token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1929,packet.Sequence,LocalUniqueAvatarPackets.Gauge(gauge)),token);
            }
            return result;
        }
    }
    private sealed class Handler(Action<byte,IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalUniqueAvatarPackets.Read(packet.Body);
            var request=new LocalUniqueAvatarCommand(packet.Sequence,dto.Mode,dto.Material,dto.First,dto.Second,dto.Target,dto.Product,dto.Ability,dto.Season);
            try
            {
                var snapshot=context.Session.Snapshot;
                var character=snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("Unique avatar has no selected character");
                int[] slots=dto.Mode switch {0=>[dto.Target],1=>[dto.Target,dto.First,dto.Second],2=>[dto.First,dto.Second],_=>[]};
                var ids=character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1&&slots.Contains(x.Slot)).Select(x=>x.Template.TemplateId).ToArray();
                await Task.Run(()=>prepare(character.Job,ids),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1787,packet.Sequence,LocalUniqueAvatarPackets.Rejected()),token);
                await context.RecordResultAsync("LocalUniqueAvatarRejected",ex.Message);return new("LocalUniqueAvatarRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalUniqueAvatarOutcome??throw new ProtocolException("Unique avatar omitted its owner result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Unique avatar owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,1787,result.Result==LocalAvatarCompoundStatus.Used?LocalUniqueAvatarPackets.Accepted(result.Upgraded,result.Product,result.Upgraded?checked((uint)result.Ability):result.Count):LocalUniqueAvatarPackets.Rejected())};
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                bodies.Add((0,1929,LocalUniqueAvatarPackets.Gauge(result.Assets!.UniqueAvatarGauge)));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(result.Assets!)));
                var c=result.Account.Selected!;
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalUniqueAvatar"+result.Result,result.Reason??"Committed authoritative result; ClientUI NOT_OBSERVED");
            return new("LocalUniqueAvatar"+result.Result,result.Reason);
        }
    }
}

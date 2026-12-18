using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPotionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,44),new Handler());}
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalPotionPackets.Read(packet.Body);
            var command=new LocalPotionUseCommand(packet.Sequence,use.Slot,use.List,use.NativeReference,use.TemplateId,use.Reserved)
                {NativeRequestPosition=context.NativeRequestPosition,NativeRequestIsNew=context.NativeRequestIsNew};
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalPotionOutcome??throw new ProtocolException("Potion owner omitted its result");
            if(outcome.Result==LocalPotionStatus.LeaseLost)throw new ProtocolException("Potion account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,44,outcome.Result==LocalPotionStatus.Used?LocalPotionPackets.Accepted(use):LocalPotionPackets.Rejected(use))};
            if(outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                var assets=outcome.Assets??throw new ProtocolException("Potion omitted its committed inventory");
                // Complete the native callback while its old source still exists; effect timing depends on the native item kind.
                // Replace the bag only afterwards. A repeated request must not execute that callback again.
                if(outcome.PetFed)
                {
                    var pet=outcome.Account.Selected!.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26)?.Pet;
                    if(pet is not null)bodies.Add((0,103,LocalSpecialAssetsPackets.Satiety(pet.NativeSerial,pet.Satiety)));
                    bodies.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets)));
                }
                else bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,use.Slot)));
                if(outcome.Result==LocalPotionStatus.Used&&outcome.WatcherGaugeChanged)
                    bodies.Add((0,2086,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(outcome.Account.Selected!.Gameplay))));
            }
            else if(outcome.Result==LocalPotionStatus.Rejected&&outcome.Reason is LocalPotionRules.ReturningToTown or LocalPotionRules.DungeonSettling)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason)));
            else if(outcome.Result==LocalPotionStatus.Rejected&&outcome.Reason==LocalPotionRules.SharedDungeonSummonsUnavailable
                &&LocalPotionNativeApcSummon.IsCraftedDoll(use.TemplateId))
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("组队副本暂不支持使用该人偶，道具未消耗。")));
            else if(LocalPrionPotionRules.IsItem(use.TemplateId)&&outcome.Result==LocalPotionStatus.Rejected)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(PrionFailure(outcome.Reason))));
            else if(LocalWisdomBuffPotionRules.IsItem(use.TemplateId)&&outcome.Result==LocalPotionStatus.Rejected)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(WisdomFailure(outcome.Reason))));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalPotion"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.TemplateId,use.Slot,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalPotion"+outcome.Result,outcome.Reason);
        }
    }

    internal static string PrionFailure(string? reason)=>reason switch
    {
        "Prion potion still has unused entries"=>"普利昂追击药水仍有剩余次数，用完后可再次使用。",
        "Potion cooldown has not elapsed"=>"普利昂追击药水还在冷却中，请稍后再试。",
        "Prion potion requires a ready town"=>"请返回城镇，等待加载完成后再使用普利昂追击药水。",
        "Prion potion level is too low"=>"角色达到100级后可使用普利昂追击药水。",
        "Potion source slot is empty"=>"该栏位中没有普利昂追击药水。",
        "Potion resource is unavailable or requires unsupported effects" or "Prion potion requires its complete five-entry town resource"=>"普利昂追击药水的效果暂不可用。",
        "Potion source, resource identity, expiry, lock or core is not qualified"=>"该栏位中的药水当前无法使用，请检查道具状态。",
        _=>"当前无法使用普利昂追击药水。"
    };
    internal static string WisdomFailure(string? reason)=>reason switch
    {
        "Wisdom buff still has unused entries"=>"智慧的引导增益仍有剩余次数，用完后可再次使用。",
        "Potion cooldown has not elapsed"=>"智慧的引导增益药剂还在冷却中，请稍后再试。",
        "Wisdom buff potion requires a ready town"=>"请返回城镇，等待加载完成后再使用增益药剂。",
        "Wisdom tracking potion requires a public town area"=>"请到城镇公共区域使用智慧史诗追踪药剂。",
        "Potion source slot is empty"=>"该栏位中没有智慧的引导增益药剂。",
        "Potion resource is unavailable or requires unsupported effects" or "Wisdom buff potion requires its complete town resource"=>"智慧的引导增益药剂的效果暂不可用。",
        _=>"当前无法使用智慧的引导增益药剂。"
    };
}

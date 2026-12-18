using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeaponRentalModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in routes)yield return route.Key is {Transport:TransportKind.Game,Class:1,Opcode:120 or 143}
            ?new(route.Key,new Project(route.Value,sent)):route;
        foreach(ushort op in new ushort[]{993,994})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),LocalSessionProjectionGate.Serialize(new Purchase(op)));
    }
    internal static byte[] State(LocalAssetsSnapshot assets)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var rows=LocalItemRules.All(assets).Where(i=>i.Template.RentalWeapon&&i.Attributes.ExpiresAt>now)
            .GroupBy(i=>i.Template.TemplateId).Select(g=>(g.Key,checked((uint)g.Max(i=>i.Attributes.ExpiresAt!.Value)))).ToArray();
        return LocalWeaponRentalPackets.State(assets.RentalPoints,rows);
    }
    private sealed class Purchase(ushort opcode):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalWeaponRentalPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalWeaponRentalCommand(opcode,dto.Value,dto.Argument,
                context.Session.Id.ToString("N")+"-"+packet.Sequence+"-"+context.Session.Snapshot.ProcessedCommands){NativeSequence=packet.Sequence},token);
            var outcome=effect.Outcome as LocalWeaponRentalOutcome??throw new ProtocolException("Rental outcome absent");
            if(outcome.Result==LocalWeaponRentalStatus.LeaseLost)throw new ProtocolException("Rental owner retired");
            bool accepted=outcome.Result is LocalWeaponRentalStatus.Accepted or LocalWeaponRentalStatus.Replay;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,
                accepted?LocalWeaponRentalPackets.Accepted(opcode,outcome.Assets!.RentalPoints):LocalWeaponRentalPackets.Rejected()),token);
            if(outcome.Assets is {} assets)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,976,packet.Sequence,State(assets)),token);
            }
            if(!accepted)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                packet.Sequence,LocalServerNoticePackets.Announcement(Failure(outcome.Result,outcome.Reason))),token);
            await context.RecordResultAsync("LocalWeaponRental"+outcome.Result,outcome.Reason);
            return new("LocalWeaponRental"+outcome.Result,outcome.Reason);
        }
    }
    internal static string Failure(LocalWeaponRentalStatus status,string? reason)
    {
        if(status==LocalWeaponRentalStatus.PersistenceFailure)
            return reason=="租赁保存失败，未扣除费用"?reason:"租赁操作保存失败，请稍后再试。";
        return reason switch
        {
            "Asset destination category is full"=>"装备栏空间不足，请整理背包后再租赁。",
            "Carried inventory weight would exceed the character limit"=>"租赁后会超过角色负重上限。",
            "租赁需要已选择的角色" or "请先选择角色" or "请进入城镇后再租赁" or "请在普通城镇中操作"
                or "租赁请求编号无效" or "租赁请求编号冲突" or "幸运星充值数量无效或已达上限" or "金币不足，无法兑换幸运星"
                or "租赁职业与当前角色不符" or "租赁档位与当前角色等级不符" or "幸运星不足，无法租赁"
                or "这把武器已在租赁中，请等待到期后再租赁" or "该武器不属于当前职业和等级的租赁列表"=>reason,
            _=>"当前无法完成武器租赁操作。"
        };
    }
    private sealed class Projection {public (Guid,long,ushort)? Last;}
    private sealed class Project(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} c||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            if(account.Phase!=LocalEntryPhase.TownReady||context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Current(account)!=true)return result;
            var stamp=(account.OwnerGuid,account.Epoch,c.Id);var projection=sent.GetOrCreateValue(context.Session);
            if(projection.Last==stamp)return result;
            var effect=await context.Session.SubmitAsync(new LocalWeaponRentalReadCommand(),token);
            if(effect.Outcome is LocalWeaponRentalOutcome {Result:LocalWeaponRentalStatus.Replay,Assets:{} assets})
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,976,packet.Sequence,State(assets)),token);
                projection.Last=stamp;
            }
            return result;
        }
    }
}

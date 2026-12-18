using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPremiumModule
{
    // This is a sent-projection cache, not another account owner. Weak keys retain
    // at most one tiny entry per live session; disconnect releases the session.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<DateTimeOffset>? clock=null)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Handler(handler,sent,clock??(()=>DateTimeOffset.UtcNow)))):route;
    }
    private sealed record Stamp(Guid Owner,long Epoch,int Character,long Deadline,bool Active,bool Duel);
    private sealed class Projection { public Dictionary<byte,Stamp> Last { get; }=[]; }
    private sealed class Handler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            bool duel=LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>());
            var projection=sent.GetOrCreateValue(context.Session);
            // 84 成长契约也要推：90 版 premium.CanNotifyActivation 允许 1..255 的类型走 class0/op66，
            // 客户端靠这条包把契约显示为已激活。
            foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.BlackDiamond,LocalPremiumRules.Crystal,LocalPremiumRules.Growth})
            {
                ulong remaining=duel&&type!=LocalPremiumRules.Crystal?0:LocalPremiumRules.Remaining(account.Premium,type,clock());
                long deadline=LocalPremiumRules.Deadline(account.Premium,type);
                var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,deadline,remaining!=0,duel);
                var last=projection.Last.GetValueOrDefault(type);
                if(last==stamp)continue;
                // C4 carries selection. The first subsequent owner input also
                // clears an expired native flag; refunds follow PVF on reconnect.
                if(deadline!=0||last is {Active:true})
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,66,packet.Sequence,
                        LocalPremiumPackets.Status(type,remaining)),token);
                projection.Last[type]=stamp;
            }
            // Both cash services and contract-grant items pass this wrapper.
            // Send the new native contract flag before its committed automatic
            // skill ranks; normal learning is deliberately locked at zero SP.
            if(!duel&&character.Gameplay.Initialized&&before is {Selected:{} previous}&&previous.Id==character.Id
                &&before.OwnerGuid==account.OwnerGuid&&before.Epoch==account.Epoch
                &&before.Premium.SkillMasterExpiresAt!=account.Premium.SkillMasterExpiresAt)
            {
                var recovered=await context.Session.SubmitAsync(new LocalAutomaticAwakeningRecoverCommand(PreserveCommerceReplay:true),token);
                if(recovered.Outcome is not LocalGameplayOutcome outcome
                    ||outcome.Result is not (LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged))
                    throw new ProtocolException("Contract automatic awakening synchronization failed after the committed premium change");
                if(outcome.Result==LocalGameplayStatus.Initialized)
                    await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
            }
            return result;
        }
    }
}

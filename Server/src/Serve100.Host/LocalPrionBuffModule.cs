using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalPrionBuffModule
{
    private sealed class Projection
    {
        public ushort Character;
        public long Epoch;
        public byte PrionRemaining;
        public byte WisdomRemaining;
    }

    internal static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,TimeProvider? clock=null)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in inner)
        {
            // Character selection/return, town load, dungeon admission, item use and heartbeat.
            if(route.Key is {Transport:TransportKind.Game,Class:1,Opcode:4 or 7 or 15 or 16 or 44 or 120 or 1715})
                yield return new(route.Key,new Handler(route.Value,sent,clock??TimeProvider.System));
            else yield return route;
        }
    }

    private sealed class Handler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,TimeProvider clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var session=context.Session;
            var account=session.Snapshot.Get<LocalAccountSnapshot>();
            if(account is null||!LocalEntryRules.Owns(account,session.Id))return result;
            sent.TryGetValue(session,out var last);
            var character=account.Selected;
            byte prion=character is not null&&account.Phase==LocalEntryPhase.TownReady
                ?LocalPrionPotionRules.Remaining(character.Gameplay,clock.GetUtcNow().ToUnixTimeSeconds()):(byte)0;
            // The crafted tracking potion uses the native C44 effect315 callback.
            byte wisdom=character is not null&&account.Phase==LocalEntryPhase.TownReady
                &&character.Gameplay.WisdomBuffPotion?.SourceTemplate!=LocalWisdomBuffPotionRules.TrackingItem
                ?LocalWisdomBuffPotionRules.Remaining(character.Gameplay,clock.GetUtcNow().ToUnixTimeSeconds()):(byte)0;
            if(prion==0&&wisdom==0&&last is null)return result;
            bool same=last is not null&&character is not null&&last.Character==character.Id&&last.Epoch==account.Epoch;
            if(!same||last!.PrionRemaining!=prion)
            {
                if(prion!=0||last is {PrionRemaining:>0})
                {
                    var (opcode,body)=LocalWatcherPackets.PrionBuff(prion);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
                }
            }
            if(!same||last!.WisdomRemaining!=wisdom)
            {
                if(wisdom!=0||last is {WisdomRemaining:>0})
                {
                    var (opcode,body)=LocalWatcherPackets.WisdomBuff(wisdom);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
                }
            }
            if(prion==0&&wisdom==0)sent.Remove(session);
            else
            {
                last=sent.GetOrCreateValue(session);
                last.Character=character!.Id;
                last.Epoch=account.Epoch;
                last.PrionRemaining=prion;
                last.WisdomRemaining=wisdom;
            }
            return result;
        }
    }
}

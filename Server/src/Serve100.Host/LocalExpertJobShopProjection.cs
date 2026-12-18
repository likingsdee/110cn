using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// The town actor module owns actors. This projection tracks only stalls a peer may have seen.
internal sealed class LocalExpertJobShopProjection(LocalExpertJobShopModule shops)
{
    private sealed record Scene(Guid Owner,long Epoch,long Selection,ushort Character,int Channel,ushort Town,ushort Area)
    {
        internal bool SameArea(Scene other)=>Channel==other.Channel&&Town==other.Town&&Area==other.Area;
    }

    private sealed record Stall(RouteContext Source,Scene Scene,LocalExpertJobShopState State,byte Level,byte[] Rarities);
    private sealed record Intent(Stall? Desired);
    private sealed class Receiver
    {
        public readonly object Gate=new();
        public readonly Dictionary<ushort,Stall> Sent=[];
        public readonly Dictionary<ushort,Intent> Pending=[];
        public Scene? Scene;
    }

    private readonly ConditionalWeakTable<GameSession,Receiver> _receivers=new();
    private readonly object _refreshGate=new();

    internal static bool SceneOrStallChanged(RouteContext context,SessionSnapshot before)
    {
        var after=context.Session.Snapshot;
        if(ReferenceEquals(before,after))return false;
        if(TownScene(context,before)!=TownScene(context,after))return true;
        var old=before.Get<LocalExpertJobShopState>();var current=after.Get<LocalExpertJobShopState>();
        if(!SameDisplay(old,current)||before.Get<LocalPlayerTradeState>()?.Active!=after.Get<LocalPlayerTradeState>()?.Active)return true;
        return current is {Active:true}&&!LocalExpertJobRules.Same(
            before.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.ExpertJob,
            after.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.ExpertJob);
    }

    internal void RefreshAll(Func<IReadOnlyList<RouteContext>> online)
    {
        // Snapshot the actual directory in refresh order. Admission and sending stay on the bounded transport.
        lock(_refreshGate)
        {
            var peers=online().DistinctBy(peer=>peer.Session).ToArray();
            var stalls=peers.Select(Capture).OfType<Stall>().ToArray();
            foreach(var peer in peers)
            {
                if(peer.TrySendProjection is null)continue;
                var receiver=_receivers.GetValue(peer.Session,static _=>new());
                var scene=TownScene(peer,peer.Session.Snapshot);
                lock(receiver.Gate)
                {
                    if(scene!=receiver.Scene)
                    {
                        receiver.Scene=scene;
                        receiver.Sent.Clear();
                        receiver.Pending.Clear();
                    }
                    if(scene is null)continue;
                    var desired=stalls.Where(stall=>stall.Source.Session!=peer.Session&&scene.SameArea(stall.Scene))
                        .GroupBy(stall=>stall.State.Character)
                        .Where(group=>group.Count()==1)
                        .ToDictionary(group=>group.Key,group=>group.Single());
                    foreach(ushort id in desired.Keys.Concat(receiver.Sent.Keys).Concat(receiver.Pending.Keys).Distinct().ToArray())
                        Queue(peer,receiver,scene,id,desired.GetValueOrDefault(id));
                }
            }
        }
    }

    private void Queue(RouteContext peer,Receiver receiver,Scene scene,ushort id,Stall? next)
    {
        bool superseding=receiver.Pending.TryGetValue(id,out var prior);
        var sent=receiver.Sent.GetValueOrDefault(id);
        if(superseding?Same(prior!.Desired,next):Same(sent,next))return;

        // A superseded frame may have reached the socket before its completion callback.
        // Reconcile with a close and, if applicable, a full open instead of a partial update.
        var frames=new List<byte[]>(2);
        bool replacing=superseding||sent is not null&&(next is null||sent.State.ShopId!=next.State.ShopId);
        if(replacing)frames.Add(Frame(526,LocalExpertJobShopPackets.Closed(id)));
        if(next is {} stall)
        {
            byte kind=stall.State.Job==3?(byte)0:(byte)3;
            frames.Add(!replacing&&sent is not null
                ?Frame(531,LocalExpertJobShopPackets.Updated(kind,id,stall.Level,stall.Rarities))
                :Frame(525,LocalExpertJobShopPackets.Opened(kind,id,stall.Level,stall.State.Town,stall.State.Area,
                    stall.State.X,stall.State.Y,checked((int)stall.State.Fee),LocalExpertJobShopPackets.DeployedState,stall.Rarities)));
        }

        var intent=new Intent(next);
        receiver.Pending[id]=intent;
        bool Current()
        {
            lock(receiver.Gate)
                return receiver.Pending.TryGetValue(id,out var pending)&&ReferenceEquals(pending,intent)
                    &&TownScene(peer,peer.Session.Snapshot)==scene&&(next is null||Same(next,Capture(next.Source)));
        }
        void Sent()
        {
            lock(receiver.Gate)
            {
                if(!receiver.Pending.TryGetValue(id,out var pending)||!ReferenceEquals(pending,intent))return;
                receiver.Pending.Remove(id);
                if(next is null)receiver.Sent.Remove(id);else receiver.Sent[id]=next;
            }
        }
        if(!peer.TrySendProjection!(frames,Current,Sent)&&receiver.Pending.TryGetValue(id,out var pending)&&ReferenceEquals(pending,intent))
            receiver.Pending.Remove(id);
    }

    private Stall? Capture(RouteContext source)
    {
        var snapshot=source.Session.Snapshot;
        var scene=TownScene(source,snapshot);
        if(scene is null||snapshot.Get<LocalPlayerTradeState>() is {Active:true}
            ||snapshot.Get<LocalExpertJobShopState>() is not {} state
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account||!state.Current(account)
            ||account.Selected!.Gameplay.ExpertJob is not {Durability:>0} expert)return null;
        return new(source,scene,state,LocalExpertJobModule.ServiceLevel(expert),state.Job==1?shops.Rarities(expert):[]);
    }

    private static Scene? TownScene(RouteContext peer,SessionSnapshot snapshot)
    {
        if(!LocalPartyAuthority.Ready(snapshot)||snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} channel
            ||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} account
            ||account.OwnerGuid!=peer.Session.Id)return null;
        return new(account.OwnerGuid,account.Epoch,channel.SelectionGeneration,character.Id,peer.ChannelId,character.Town,character.Area);
    }

    private static bool Same(Stall? left,Stall? right)=>left is null?right is null:right is not null
        &&left.Scene==right.Scene&&SameDisplay(left.State,right.State)&&left.Level==right.Level&&left.Rarities.AsSpan().SequenceEqual(right.Rarities);
    // Anchor updates do not change the advertised position or quote.
    private static bool SameDisplay(LocalExpertJobShopState? left,LocalExpertJobShopState? right)
        =>left==right||left is not null&&right is not null
            &&(left with {AnchorX=right.AnchorX,AnchorY=right.AnchorY})==right;
    private static byte[] Frame(ushort opcode,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body);
}

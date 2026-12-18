using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRaidP2pModule
{
    internal sealed record Projection(byte[] Body,byte HostSlot,Func<bool> Current);
    private sealed record Peer(LocalPlayerIdentity Identity,LocalPartyPeerState State,LocalPartyP2pPeerView Row,long Revision);

    public sealed class RegisterHandler(LocalRaidRecruitDelivery? delivery) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalPartyP2pPackets.ReadRegister(packet.Body);
            bool accepted=false;
            if(context.NativePeerIdentify is not null&&context.Players?.NativePeerKey(context.Session)>0)
            {
                var previous=context.Session.Snapshot.Get<LocalPartyPeerState>();
                var effect=await context.Session.SubmitAsync(new LocalPartyPeerRegisterCommand(new(request.InnerAddress,
                    request.OuterAddress,request.Port,request.NatType,request.Mtu)),token);
                var outcome=effect.Outcome as LocalPartyPeerOutcome??throw new ProtocolException("Missing real peer owner result");
                accepted=outcome.Accepted;
                if(accepted)
                {
                    context.RecordRelaySource(request.OuterAddress,request.Port,request.NatType);
                    if(outcome.Changed&&previous!=null&&previous.Endpoint!=outcome.Peer?.Endpoint)
                        context.PeerRoutes?.ResetLearnedPort(context.Session.Id);
                }
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,2,packet.Sequence,
                LocalPartyP2pPackets.RegisterReply(accepted)),token);
            if(accepted)delivery?.Publish();
            return new(accepted?"LocalRaidPeerRegistered":"LocalRaidPeerRejected");
        }
    }

    public static bool PeersReady(LocalSharedRaidParty party,LocalPlayerConnections players)=>ReadPeers(party,players)!=null;

    private static Peer[]? ReadPeers(LocalSharedRaidParty party,LocalPlayerConnections players)
    {
        if(party.Members.IsDefaultOrEmpty||party.Members.Length>4||party.Members.Any(member=>member.Slot>3)
            ||party.Members.Select(member=>member.Slot).Distinct().Count()!=party.Members.Length
            ||!party.Members.Any(member=>member.Identity==party.Leader))return null;
        var peers=new List<Peer>(party.Members.Length);
        foreach(var member in party.Members)
        {
            if(!players.TryGet(member.Identity.Session,out var view)||view.Identity!=member.Identity||view.Identity.ChannelId!=party.ChannelId
                ||view.Snapshot.Get<LocalPartyPeerState>() is not {} peer||peer.Owner!=view.Identity.OwnerGuid||peer.Epoch!=view.Identity.Epoch
                ||!peer.Endpoint.Valid||view.Account.Selected is not {} actor)return null;
            uint key=players.NativePeerKey(member.Identity.Session);
            if(key==0||peers.Any(row=>row.Row.PeerKey==key))return null;
            var endpoint=peer.Endpoint;
            peers.Add(new(member.Identity,peer,new(member.Identity.Uid,endpoint.InnerAddress,endpoint.OuterAddress,endpoint.Port,key,
                endpoint.NatType,endpoint.Mtu,LocalEntryModule.View(actor).Stats[84]),actor.Revision));
        }
        return peers.ToArray();
    }

    private sealed record Permission(WeakReference<LocalRaidRecruitingState> Recruiting,long DirectoryVersion,
        Guid PartyId,Guid RaidId,Guid[] Members);
    private sealed class PermissionSlot {public Permission? Last;}
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,PermissionSlot> Permissions=new();

    private static Permission PermissionFor(RouteContext context,LocalRaidRecruiting recruiting,LocalPlayerConnections players,
        LocalRaidRecruitingState state,long directoryVersion)
    {
        var slot=Permissions.GetValue(context.Session,static _=>new());
        var saved=Volatile.Read(ref slot.Last);
        if(saved!=null&&saved.DirectoryVersion==directoryVersion&&saved.Recruiting.TryGetTarget(out var previous)
            &&ReferenceEquals(previous,state))return saved;
        var party=LocalRaidRecruitDelivery.ActualParty(context);
        // Cache only session IDs, never socket handles or retained raid history. C2, movement,
        // a re-selection, a new login or any party/run change invalidates the observation.
        var members=party?.Members.Where(member=>member.Identity.Session.Snapshot.Get<LocalPartyPeerState>() is {} peer
            &&peer.Owner==member.Identity.OwnerGuid&&peer.Epoch==member.Identity.Epoch&&peer.Endpoint.Valid)
            .Select(member=>member.Identity.Session.Id).ToArray()??[];
        var result=new Permission(new(state),directoryVersion,party?.PartyId??Guid.Empty,party?.RaidId??Guid.Empty,members);
        if(ReferenceEquals(recruiting.Snapshot,state)&&players.NativeViewVersion()==directoryVersion)
            Volatile.Write(ref slot.Last,result);
        return result;
    }

    internal static bool ArePeers(RouteContext first,RouteContext second,Guid? expectedParty=null)
    {
        if(first.Session==second.Session||first.ChannelId!=second.ChannelId||first.Players is not {} players
            ||!ReferenceEquals(players,second.Players)||first.NativePeerKey==0||second.NativePeerKey==0
            ||players.NativePeerKey(first.Session)!=first.NativePeerKey||players.NativePeerKey(second.Session)!=second.NativePeerKey
            ||LocalRaidRecruitDelivery.ResolveRecruiting(first) is not {} recruiting)return false;
        var state=recruiting.Snapshot;long version=players.NativeViewVersion();
        var a=PermissionFor(first,recruiting,players,state,version);
        if(a.PartyId==Guid.Empty||expectedParty.HasValue&&a.PartyId!=expectedParty.Value
            ||Array.IndexOf(a.Members,first.Session.Id)<0||Array.IndexOf(a.Members,second.Session.Id)<0)return false;
        var b=PermissionFor(second,recruiting,players,state,version);
        return a.PartyId==b.PartyId&&a.RaidId==b.RaidId
            &&Array.IndexOf(b.Members,first.Session.Id)>=0&&Array.IndexOf(b.Members,second.Session.Id)>=0;
    }

    internal static Projection? Capture(LocalSharedRaidParty party,LocalPlayerConnections players,RouteContext recipient)
    {
        var peers=ReadPeers(party,players);
        if(peers==null)return null;
        var receiver=Array.Find(peers,peer=>peer.Identity.Session==recipient.Session);
        if(receiver==null)return null;
        var rows=peers.Select(peer=>peer.Row).ToArray();
        if(recipient.PeerRoutes is {} routes)
        {
            var first=new LocalPartyPeerRoutes.Member(recipient,receiver.State.Endpoint,receiver.Row);
            for(int i=0;i<peers.Length;i++)
            {
                var peer=peers[i];
                if(peer==receiver)continue;
                if(recipient.OnlinePeer(peer.Identity.Session.Id) is not {} target||target.NativePeerKey!=peer.Row.PeerKey)return null;
                bool PairCurrent()=>ArePeers(recipient,target,party.PartyId)
                    &&ReferenceEquals(recipient.Session.Snapshot.Get<LocalPartyPeerState>(),receiver.State)
                    &&ReferenceEquals(target.Session.Snapshot.Get<LocalPartyPeerState>(),peer.State);
                if(!PairCurrent())return null;
                rows[i]=routes.Pair(party.PartyId,first,new(target,peer.State.Endpoint,peer.Row),PairCurrent).ForFirst;
            }
        }
        bool Current()=>peers.All(peer=>players.TryGet(peer.Identity.Session,out var view)&&view.Identity==peer.Identity
            &&ReferenceEquals(view.Snapshot.Get<LocalPartyPeerState>(),peer.State)&&view.Account.Selected?.Revision==peer.Revision
            &&players.NativePeerKey(peer.Identity.Session)==peer.Row.PeerKey);
        return new(LocalPartyP2pPackets.Peers(rows),party.Members.Single(member=>member.Identity==party.Leader).Slot,Current);
    }
}

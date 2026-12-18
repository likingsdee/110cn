using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalPartyModule
{
    private void RefreshRaidPeers(SessionSnapshot before,RouteContext source,ushort opcode)
    {
        var previous=before.Get<LocalAccountSnapshot>();var prior=previous?.Selected;
        var after=source.Session.Snapshot;var account=after.Get<LocalAccountSnapshot>();
        var identity=LocalPartyIdentity.Capture(source.Session,source.ChannelId);
        bool retired=prior is not null&&(account?.Selected?.Id!=prior.Id||account.OwnerGuid!=previous!.OwnerGuid
            ||account.Epoch!=previous.Epoch||before.Get<LocalChannelState>()?.SelectionGeneration!=after.Get<LocalChannelState>()?.SelectionGeneration);
        if(identity is null)
        {if(prior is not null&&(retired||LocalPartyAuthority.Ready(before)))Depart(prior.Id,source);return;}
        if(retired)Depart(prior!.Id,source);
        var point=after.Get<LocalChannelState>()!.Position!;var old=before.Get<LocalChannelState>()?.Position;
        var character=account!.Selected!;
        bool first=retired||!LocalPartyAuthority.Ready(before);
        bool area=old is null||old.Town!=point.Town||old.Area!=point.Area;
        bool moved=old?.X!=point.X||old?.Y!=point.Y||old?.Direction!=point.Direction;
        bool condition=MayChangeActor(before,after,prior,character,opcode);
        if(!first&&!area&&!moved&&!condition)return;
        List<byte[]>? frames=null;
        byte[]? areaFrame=null;
        foreach(var peer in source.OnlinePeers?.Invoke()??[])
        {
            if(peer.Session==source.Session||peer.ChannelId!=source.ChannelId)continue;
            var other=LocalPartyIdentity.Capture(peer.Session,peer.ChannelId);
            var target=peer.Session.Snapshot.Get<LocalChannelState>()?.Position;
            if(other is null||target is null)continue;
            bool Current()=>identity.IsCurrent()&&other.IsCurrent()
                &&source.Session.Snapshot.Get<LocalChannelState>()?.Position is {} current
                &&current.Town==point.Town&&current.Area==point.Area;
            if(!LocalTownRules.SameArea(target,point))
            {
                if(area&&old is not null&&LocalTownRules.SameArea(target,old))
                    peer.TrySendBatch?.Invoke([areaFrame??=PeerArea(character,point)],()=>LeftArea(identity,other,old));
                continue;
            }
            bool SameArea()=>Current()&&peer.Session.Snapshot.Get<LocalChannelState>()?.Position is {} current
                &&current.Town==point.Town&&current.Area==point.Area;
            frames??=TownPeerFrames(source,before,character,point,first||area,condition,moved,opcode);
            if(frames.Count>0)peer.TrySendBatch?.Invoke(frames,SameArea);
            if((first||area)&&peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} otherCharacter)
            {
                source.TrySendBatch?.Invoke([..Actor(peer),PeerArea(otherCharacter,target)],SameArea);
            }
        }
    }
}

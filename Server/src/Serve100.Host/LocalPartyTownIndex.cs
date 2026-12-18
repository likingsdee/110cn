using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalPartyModule
{
    // Projection candidates only: account state and qualification stay in each
    // GameSession. The transport supplies the initial view; subsequent routes
    // update their own membership and ClosedAsync removes the connection.
    private readonly TownPeerIndex _townPeers=new();
    private sealed class TownPeerIndex
    {
        private readonly object _gate=new();
        private readonly Dictionary<GameSession,((int Channel,ushort Town,ushort Area) Scene,RouteContext Context)> _members=[];
        private readonly Dictionary<(int,ushort,ushort),Dictionary<GameSession,RouteContext>> _scenes=[];
        private readonly Dictionary<int,Dictionary<GameSession,RouteContext>> _channels=[];
        private bool _initialized;

        public void Observe(RouteContext source){lock(_gate){Initialize(source);Update(source);}}

        public RouteContext[] Neighbours(RouteContext source,LocalTownPoint? before,LocalTownPoint? after)
        {
            lock(_gate)
            {
                if(before is null||after is null||before.Town==after.Town&&before.Area==after.Area)
                {
                    var point=after??before;
                    return point is not null&&!LocalTownVisibility.PrivateRoom(point.Town,point.Area)
                        &&_scenes.TryGetValue((source.ChannelId,point.Town,point.Area),out var current)
                        ?current.Values.Where(peer=>peer.Session!=source.Session).ToArray():[];
                }
                var peers=new Dictionary<GameSession,RouteContext>();
                Add(before);if(after!=before)Add(after);
                peers.Remove(source.Session);return peers.Values.ToArray();
                void Add(LocalTownPoint? point)
                {
                    if(point is null||LocalTownVisibility.PrivateRoom(point.Town,point.Area))return;
                    if(_scenes.TryGetValue((source.ChannelId,point.Town,point.Area),out var scene))
                        foreach(var peer in scene)peers[peer.Key]=peer.Value;
                }
            }
        }
        public RouteContext[] Channel(RouteContext source)
        {
            lock(_gate)
            {
                Initialize(source);
                return _channels.TryGetValue(source.ChannelId,out var channel)?channel.Values.ToArray():[];
            }
        }
        public bool HasCharacter(int channel,ushort character)
        {
            lock(_gate)return _channels.TryGetValue(channel,out var peers)
                &&peers.Values.Any(peer=>CaptureScope(peer.Session,channel)?.Character==character);
        }
        public void Remove(GameSession session){lock(_gate)RemoveCore(session);}
        private void Initialize(RouteContext source)
        {
            if(_initialized)return;
            foreach(var peer in source.OnlinePeers?.Invoke()??[])Update(peer);
            _initialized=true;
        }
        private void Update(RouteContext peer)
        {
            var identity=CaptureScope(peer.Session,peer.ChannelId);
            var snapshot=peer.Session.Snapshot;var character=snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(identity is null||character is null){RemoveCore(peer.Session);return;}
            var point=VisiblePoint(snapshot,character);var key=(peer.ChannelId,point.Town,point.Area);
            if(_members.TryGetValue(peer.Session,out var previous)&&previous.Scene!=key)RemoveCore(peer.Session);
            if(!_scenes.TryGetValue(key,out var scene))_scenes.Add(key,scene=[]);
            if(!_channels.TryGetValue(peer.ChannelId,out var channel))_channels.Add(peer.ChannelId,channel=[]);
            scene[peer.Session]=peer;channel[peer.Session]=peer;_members[peer.Session]=(key,peer);
        }
        private void RemoveCore(GameSession session)
        {
            if(!_members.Remove(session,out var previous))return;
            var scene=_scenes[previous.Scene];scene.Remove(session);if(scene.Count==0)_scenes.Remove(previous.Scene);
            var channel=_channels[previous.Scene.Channel];channel.Remove(session);if(channel.Count==0)_channels.Remove(previous.Scene.Channel);
        }
    }
}

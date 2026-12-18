using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPlayerConnections
{
    private long _nativeViewVersion;
    private int _nativeViewCount;
    // CurrentPlayers resolves selection/epoch collisions across the entire live directory.
    // Preserve that fence for cached relay decisions. The unchanged path reads only the
    // bounded session publication counters without rebuilding player views or allocating.
    internal long NativeViewVersion()
    {
        lock(_gate)
        {
            bool changed=_nativeViewCount!=_sessions.Count;
            _nativeViewCount=_sessions.Count;
            foreach(var row in _sessions.Values)
            {
                var snapshot=row.Session.Snapshot;
                bool admitted=row.Binding is {Transport:TransportKind.Game,Retired:false,Admitted:true};
                if(row.PeerCommands==snapshot.ProcessedCommands&&row.PeerActive==snapshot.Active&&row.PeerAdmitted==admitted)continue;
                row.PeerCommands=snapshot.ProcessedCommands;row.PeerActive=snapshot.Active;row.PeerAdmitted=admitted;
                changed=true;
            }
            return changed?++_nativeViewVersion:_nativeViewVersion;
        }
    }

    // One stable, nonzero key per authenticated Game connection. Generation
    // never repeats in this directory. This is transport metadata, not a UID.
    public uint NativePeerKey(GameSession session)
    {
        lock(_gate)
            return !_stopping&&_sessions.TryGetValue(session.Id,out var registration)
                &&ReferenceEquals(registration.Session,session)&&registration.Binding is {Retired:false,Transport:TransportKind.Game} binding
                ?binding.NativePeerKey:0;
    }
}

using System.Collections.Immutable;

namespace Serve100.Game;

// IPv4 values retain the original four octets in little-endian wire order.
// A reported address is transport metadata, never authority to act as a peer.
public sealed record LocalPartyPeerEndpoint(uint InnerAddress,uint OuterAddress,ushort Port,byte NatType,uint Mtu)
{
    // NAT 5 can report its local address without an observed public UDP port.
    public bool Valid=>Usable(InnerAddress)&&Usable(OuterAddress)&&(Port!=0||NatType==5)&&Mtu is >=68 and <=65507;
    private static bool Usable(uint address)=>(byte)address is >0 and <224&&address!=uint.MaxValue;
}
public sealed record LocalPartyPeerState(Guid Owner,long Epoch,LocalPartyPeerEndpoint Endpoint,long Version) : IModuleState
{
    public static bool Ready(LocalPartyIdentity identity)
        =>identity.IsCurrent(false)&&identity.Session.Snapshot.Get<LocalPartyPeerState>() is {} peer
            &&peer.Owner==identity.Owner&&peer.Epoch==identity.Epoch&&peer.Endpoint.Valid;
}
public sealed record LocalPartyPeerRegisterCommand(LocalPartyPeerEndpoint Endpoint) : SessionCommand;
public sealed record LocalPartyPeerOutcome(bool Accepted,LocalPartyPeerState? Peer,bool Changed=false) : IModuleOutcome
{
    public string Status=>Accepted?"Registered":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Changed&&Peer is not null?[Peer]:[];
}
public static class LocalPartyPeerRegistration
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalPartyPeerRegisterCommand command,
        CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        if(account.Selected is null)await store.ValidateLocalOwnerAsync(account,token);
        else await store.ValidateLocalCharacterAsync(account,token);
        token.ThrowIfCancellationRequested();
        if(!command.Endpoint.Valid)return new("LocalPartyPeer",new LocalPartyPeerOutcome(false,null));
        var previous=context.Snapshot.Get<LocalPartyPeerState>();
        if(previous is not null&&previous.Owner==account.OwnerGuid&&previous.Epoch==account.Epoch&&previous.Endpoint==command.Endpoint)
            return new("LocalPartyPeer",new LocalPartyPeerOutcome(true,previous));
        var next=new LocalPartyPeerState(account.OwnerGuid,account.Epoch,command.Endpoint,checked((previous?.Version??0)+1));
        return new("LocalPartyPeer",new LocalPartyPeerOutcome(true,next,true));
    }
}

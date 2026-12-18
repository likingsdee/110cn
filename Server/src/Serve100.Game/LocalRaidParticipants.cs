namespace Serve100.Game;

/// <summary>A fence for one authenticated connection and one current character selection, not copied player state.</summary>
public sealed record LocalPlayerIdentity(GameSession Session,string Account,Guid OwnerGuid,long Epoch,ushort Uid,
    long SelectionGeneration,int ChannelId,byte ChannelType,long BindingGeneration);

/// <summary>Current participants are resolved from the real session owner's immutable snapshot.</summary>
public interface ILocalRaidParticipants
{
    bool TryGetIdentity(GameSession session,out LocalPlayerIdentity identity);
    bool TryGetIdentity(Guid sessionId,out LocalPlayerIdentity identity);
    bool IsCurrent(LocalPlayerIdentity identity);
    bool TryFindUid(ushort uid,int channelId,out LocalPlayerIdentity identity){identity=null!;return false;}
}

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class Client110CommunityStatusModule(LocalPartyWorld? parties,ILocalGuildStore? guilds) : IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalCommunityStatusOutcome? result=null;
        var actor=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        byte[]? frame=null;
        if(actor is not null&&Client110SocialPackets.TryReadCommunityStatus(packet.Body,out byte state)
            &&(frame=TryNotice(actor.Name,state)) is not null)
        {
            var command=new LocalCommunityStatusCommand(state,context.NativeRequestPosition??packet.Sequence,context.NativeRequestIsNew??true);
            result=(await context.Session.SubmitAsync(command,token)).Outcome as LocalCommunityStatusOutcome;
        }
        var applied=result?.Applied;
        var snapshot=context.Session.Snapshot;
        if(applied is not null&&frame is not null&&snapshot.Get<LocalAccountSnapshot>()?.Selected?.Name==actor?.Name
            &&LocalCommunityStatus.Current(snapshot)==applied)
        {
            await context.SendAsync(frame,token);
            if(result!.Changed&&context.Players is {} players&&players.TryGet(context.Session,out var source))
                await PublishAsync(context,players,source,frame,applied.Value,token);
        }
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
            applied is null?[0,3,0]:[1]),token);
        return new("Client110CommunityStatus"+(result?.Status??"Rejected"));
    }

    public IFrameHandler WrapEntry(IFrameHandler inner)=>new EntrySync(this,inner);

    private sealed class EntrySync(Client110CommunityStatusModule status,IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalEntryTownReady" or "LocalEntryTownEntered" or "LocalEntrySpecialLobbyReady"
                &&context.Players is {} players&&players.TryGet(context.Session,out var receiver))
                await status.SynchronizeAsync(context,players,receiver,token);
            return result;
        }
    }

    private async ValueTask PublishAsync(RouteContext context,LocalPlayerConnections players,LocalPlayerConnectionView source,
        byte[] frame,byte value,CancellationToken token)
    {
        var guildMembers=await ReadGuildMembersAsync(source.Account,token);
        foreach(var peer in players.CurrentPlayers())
        {
            if(peer.Identity==source.Identity||!Related(source,peer,guildMembers))continue;
            if(context.OnlinePeer(peer.Identity.Session.Id) is not {Client110Bridge:true,TrySendProjection:{} send})continue;
            send([frame],()=>CurrentRelationship(players,source,peer,guildMembers,value),static ()=>{});
        }
    }

    private async ValueTask SynchronizeAsync(RouteContext context,LocalPlayerConnections players,LocalPlayerConnectionView receiver,
        CancellationToken token)
    {
        var guildMembers=await ReadGuildMembersAsync(receiver.Account,token);
        byte ownStatus=LocalCommunityStatus.Current(receiver.Snapshot)?.Value??LocalCommunityStatus.Online;
        byte[]? ownFrame=TryNotice(receiver.Account.Selected!.Name,ownStatus);
        foreach(var peer in players.CurrentPlayers())
        {
            if(peer.Identity==receiver.Identity)continue;
            byte value=LocalCommunityStatus.Current(peer.Snapshot)?.Value??LocalCommunityStatus.Online;
            if(Related(peer,receiver,guildMembers)&&TryNotice(peer.Account.Selected!.Name,value) is {} frame
                &&CurrentRelationship(players,peer,receiver,guildMembers,value))
                await context.SendAsync(frame,token);
            if(ownFrame is not null&&Related(receiver,peer,guildMembers)
                &&context.OnlinePeer(peer.Identity.Session.Id) is {Client110Bridge:true,TrySendProjection:{} send})
                send([ownFrame],()=>CurrentRelationship(players,receiver,peer,guildMembers,ownStatus),static ()=>{});
        }
    }

    private bool CurrentRelationship(LocalPlayerConnections players,LocalPlayerConnectionView source,LocalPlayerConnectionView receiver,
        HashSet<ushort>? guildMembers,byte value)
    {
        var currentPeers=players.CurrentPlayers();
        var current=currentPeers.SingleOrDefault(peer=>peer.Identity==source.Identity);
        var target=currentPeers.SingleOrDefault(peer=>peer.Identity==receiver.Identity);
        if(current is null||target is null)return false;
        return (LocalCommunityStatus.Current(current.Snapshot)?.Value??LocalCommunityStatus.Online)==value
            &&current.Account.Selected?.Name==source.Account.Selected?.Name&&Related(current,target,guildMembers);
    }

    private bool Related(LocalPlayerConnectionView source,LocalPlayerConnectionView target,HashSet<ushort>? guildMembers)
    {
        if(Client110FriendModule.Follows(target.Account,source.Account))return true;
        uint? guild=source.Account.Selected?.Gameplay.Guild?.Id;
        if(guild is >0&&guild==target.Account.Selected?.Gameplay.Guild?.Id
            &&guildMembers is not null&&guildMembers.Contains(source.Identity.Uid)&&guildMembers.Contains(target.Identity.Uid))return true;
        if(parties is null||source.Identity.ChannelId!=target.Identity.ChannelId
            ||LocalPartyIdentity.CaptureSelection(source.Identity.Session,source.Identity.ChannelId) is not {} sourceParty
            ||LocalPartyIdentity.CaptureSelection(target.Identity.Session,target.Identity.ChannelId) is not {} targetParty)return false;
        return parties.For(sourceParty)?.Members.Any(member=>member.Identity==targetParty)==true;
    }

    private async ValueTask<HashSet<ushort>?> ReadGuildMembersAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(guilds is null||account.Selected?.Gameplay.Guild is null)return null;
        try {return (await guilds.ReadGuildChatMembersAsync(account,token)).ToHashSet();}
        catch(Exception error) when(error is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
        {return null;}
    }

    private static byte[]? TryNotice(string name,byte status)
    {
        try
        {
            return PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110SocialPackets.CommunityStatusNoticeOpcode,0,
                Client110SocialPackets.CommunityStatusNotice((byte)Client110ChannelDirectoryPackets.DefaultServerGroup,name,status));
        }
        catch(ProtocolException){return null;}
    }
}

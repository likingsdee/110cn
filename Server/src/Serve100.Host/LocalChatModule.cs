using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalChatModule(LocalPartyWorld parties,ILocalGuildStore? guilds=null,bool linkedMegaphonesEnabled=false)
{
    // N358 must only be broadcast after the matching launcher update is in use.
    private readonly bool _linkedMegaphonesEnabled=linkedMegaphonesEnabled;
    private sealed record Identity(RouteContext Context,string Account,Guid Owner,long Epoch,ushort Character,long Selection,
        LocalCharacter View,LocalChannelState Channel,LocalDungeonPhase DungeonPhase,Guid? RaidAudience);
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{LocalChatPackets.Opcode,LocalChatPackets.LinkedOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
    }
    private static Identity? Capture(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
        if(!LocalChatRules.Ready(snapshot)||account is null||!LocalEntryRules.Owns(account,context.Session.Id))return null;
        var channel=snapshot.Get<LocalChannelState>()!;
        return new(context,account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,
            channel.SelectionGeneration,account.Selected,channel,
            snapshot.Get<LocalDungeonState>()?.Phase??LocalDungeonPhase.Idle,
            LocalTownVisibility.RaidAudience(snapshot,account,channel,context.ChannelId));
    }
    private static bool Matches(Identity identity,Identity? current)=>current is not null
        &&identity.Context.Session==current.Context.Session&&identity.Account==current.Account&&identity.Owner==current.Owner
        &&identity.Epoch==current.Epoch&&identity.Character==current.Character&&identity.Selection==current.Selection;
    private static bool Current(Identity identity)=>Matches(identity,Capture(identity.Context));
    private static LocalCharacter Character(Identity identity)=>identity.View;
    private static bool SameArea(Identity first,Identity second)
    {
        if(first.Context.ChannelId!=second.Context.ChannelId)return false;
        var a=Capture(first.Context);var b=Capture(second.Context);
        if(!Matches(first,a)||!Matches(second,b))return false;
        if(a!.DungeonPhase!=LocalDungeonPhase.Idle||b!.DungeonPhase!=LocalDungeonPhase.Idle)
            return first.Context.Session==second.Context.Session;
        var origin=Area(first);
        if(origin is null||origin!=Area(second)||origin!=Area(a)||origin!=Area(b!))return false;
        var point=origin.Value;
        return first.Context.Session==second.Context.Session||!LocalTownVisibility.PrivateRoom(point.Town,point.Area);
    }
    private static (LocalChannelKind Kind,ushort Town,ushort Area,Guid? Raid)? Area(Identity identity)
    {
        var channel=identity.Channel;
        var point=channel.Kind==LocalChannelKind.Town?LocalTownRules.Point(identity.View):channel.Position;
        if(point is null||LocalRaidLobbyRules.TryGetType(channel.Kind,out _)&&identity.RaidAudience is null)return null;
        return (channel.Kind,point.Town,point.Area,identity.RaidAudience);
    }
    private async ValueTask<RouteResult> Party(LocalChatRequest request,Identity sender,ushort sequence,CancellationToken token)
    {
        var context=sender.Context;
        var identity=LocalPartyModule.CaptureScope(context.Session,context.ChannelId,false);
        var party=identity is null?null:parties.For(identity);
        var speaker=party?.Members.FirstOrDefault(member=>member.Identity==identity);
        var frame=Frame(12,LocalChatPackets.Area(request.Kind,sender.Character,request.Text));
        await Reply(context,sequence,true,token);
        await context.SendAsync(frame,token);
        int count=1;
        if(party is not null&&speaker is not null)
        {
            foreach(var member in party.Members)
            {
                if(member==speaker)continue;
                var peer=context.OnlinePeer(member.Identity.Session.Id);
                if(peer is null||Capture(peer) is not {} receiver)continue;
                bool InOriginalParty()=>parties.For(speaker.Identity) is {} current&&current.Generation==party.Generation
                    &&current.Members.Any(row=>ReferenceEquals(row,speaker))&&current.Members.Any(row=>ReferenceEquals(row,member))
                    &&member.Identity.IsCurrent(false);
                if(await Deliver(sender,receiver,frame,InOriginalParty,token))count++;
            }
        }
        await context.RecordResultAsync("LocalChatForwarded",$"kind={request.Kind}; recipients={count}; UI=NOT_OBSERVED");
        return new("LocalChatForwarded");
    }
    private static bool SameGuild(Identity first,Identity second,uint guild)
    {
        var a=Capture(first.Context);var b=Capture(second.Context);
        return Matches(first,a)&&Matches(second,b)&&a!.View.Gameplay.Guild?.Id==guild&&b!.View.Gameplay.Guild?.Id==guild;
    }
    private async ValueTask<HashSet<ushort>?> ReadGuild(Identity sender,CancellationToken token)
    {
        if(guilds is null||sender.View.Gameplay.Guild is not {} membership)return null;
        var current=sender.Context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(current is null||!Current(sender)||current.Selected?.Gameplay.Guild?.Id!=membership.Id)return null;
        var members=(await guilds.ReadGuildChatMembersAsync(current,token)).ToHashSet();
        return members.Contains(sender.Character)?members:null;
    }
    private static byte[] Frame(ushort opcode,byte[] body,ushort sequence=0,byte cls=0)
        =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,sequence,body);
    private static ValueTask Reply(RouteContext context,ushort sequence,bool accepted,CancellationToken token,ushort opcode=LocalChatPackets.Opcode)
        =>context.SendAsync(Frame(opcode,LocalChatPackets.Reply(accepted),sequence,1),token);
    private static async ValueTask Reject(RouteContext context,ushort sequence,string message,CancellationToken token,ushort opcode=LocalChatPackets.Opcode)
    {
        await Reply(context,sequence,false,token,opcode);
        await context.SendAsync(Frame(488,LocalServerNoticePackets.Announcement(message)),token);
    }
    private static async ValueTask<bool> Authorize(RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalChatAuthorizeCommand(),token);
        return result.Outcome is LocalChatOutcome {Accepted:true};
    }
    private static async ValueTask<bool> Deliver(Identity source,Identity recipient,byte[] frame,Func<bool> scope,CancellationToken token)
    {
        bool Guard()=>Current(source)&&Current(recipient)&&scope();
        if(!Guard())return false;
        if(recipient.Context.TrySendBatch is {} enqueue)return enqueue([frame],Guard);
        await LocalSocialDelivery.SendFramesAsync(recipient.Context,[frame],token);
        return true;
    }
    internal static async ValueTask SendAreaEffect(RouteContext context,ushort character,byte[] frame,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.Session.Id)||account.Selected?.Id!=character)return;
        var sender=Capture(context);
        await context.SendAsync(frame,token);
        if(sender is null||sender.Character!=character)return;
        foreach(var peer in (context.OnlinePeers?.Invoke()??[]).DistinctBy(peer=>peer.Session))
            if(peer.Session!=context.Session&&Capture(peer) is {} recipient&&SameArea(sender,recipient))
                await Deliver(sender,recipient,frame,()=>SameArea(sender,recipient),token);
    }
    private sealed class Handler(LocalChatModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool linked=packet.Opcode==LocalChatPackets.LinkedOpcode;
            if(linked&&!module._linkedMegaphonesEnabled)
            {
                await Reject(context,packet.Sequence,"物品详情喇叭需要配套登录器更新。",token,packet.Opcode);
                return new("LocalChatRejected","Linked megaphone requires the matching launcher");
            }
            LocalChatRequest request;
            try{request=LocalChatPackets.Read(packet.Body,linked);}
            catch(ProtocolException)when(linked)
            {await Reject(context,packet.Sequence,"物品链接数据无效，请重新发送。",token,packet.Opcode);return new("LocalChatRejected");}
            if(!await Authorize(context,token)||Capture(context) is not {} sender)
            {await Reject(context,packet.Sequence,"当前角色尚未就绪，暂时无法聊天。",token,packet.Opcode);return new("LocalChatRejected");}
            if(!LocalChatRules.ValidMessage(request.Text,request.Links?[0]??0))
            {await Reject(context,packet.Sequence,"聊天内容为空、过长或包含无效字符。",token,packet.Opcode);return new("LocalChatRejected");}
            if(linked&&LocalChatRules.MegaphoneItem(request.Kind)==0)
            {await Reject(context,packet.Sequence,"当前仅支持喇叭发送物品链接。",token,packet.Opcode);return new("LocalChatRejected");}
            if(request.Kind is 2 or 9)return await module.Party(request,sender,packet.Sequence,token);
            var candidates=(context.OnlinePeers?.Invoke()??[]).Where(peer=>peer.Session!=context.Session)
                .Append(context).DistinctBy(peer=>peer.Session)
                .Select(Capture).Where(peer=>peer is not null).Cast<Identity>().ToArray();
            if(request.Kind==6)return await Guild(request,sender,candidates,packet.Sequence,token);
            if(LocalChatPackets.NamesTarget(request.Kind))
                return await Private(request,sender,candidates,packet.Sequence,token);
            if(LocalChatRules.MegaphoneItem(request.Kind)!=0)
                return await Megaphone(request,sender,candidates,packet.Sequence,packet.Opcode,token);
            if(request.Kind is not (3 or 5 or 8 or 48 or 49))
            {await Reject(context,packet.Sequence,"当前尚不支持此聊天频道。",token);return new("LocalChatUnsupported");}
            bool Scope(Identity receiver)=>SameArea(sender,receiver);
            byte[] frame=Frame(12,LocalChatPackets.Area(request.Kind,sender.Character,request.Text));
            await Reply(context,packet.Sequence,true,token);await context.SendAsync(frame,token);
            int count=1;
            foreach(var recipient in candidates.Where(receiver=>receiver.Context.Session!=sender.Context.Session))
            {if(await Deliver(sender,recipient,frame,()=>Scope(recipient),token))count++;}
            await context.RecordResultAsync("LocalChatForwarded",$"kind={request.Kind}; recipients={count}; UI=NOT_OBSERVED");
            return new("LocalChatForwarded");
        }
        private async ValueTask<RouteResult> Guild(LocalChatRequest request,Identity sender,Identity[] candidates,ushort sequence,CancellationToken token)
        {
            if(sender.View.Gameplay.Guild is null)
            {await Reject(sender.Context,sequence,"当前角色尚未加入公会，无法发送公会聊天。",token);return new("LocalGuildChatRejected");}
            HashSet<ushort>? members;
            try{members=await module.ReadGuild(sender,token);}
            catch(Exception error)when(error is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
            {members=null;}
            if(members is null)
            {await Reject(sender.Context,sequence,"暂时无法核实公会成员资格，请稍后重试。",token);return new("LocalGuildChatRejected");}
            uint guild=sender.View.Gameplay.Guild.Id;
            if(!SameGuild(sender,sender,guild))
            {await Reject(sender.Context,sequence,"公会成员资格已变化，请重新发送。",token);return new("LocalGuildChatRejected");}
            // One authoritative membership read proves durable membership; each
            // receiving owner separately verifies its current account lease.
            var recipients=new List<Identity>();
            foreach(var candidate in candidates.Where(p=>members.Contains(p.Character)&&SameGuild(sender,p,guild)))
            {
                if(candidate.Context.Session!=sender.Context.Session)
                {
                    try{if(!await Authorize(candidate.Context,token))continue;}
                    catch(LocalEntryLeaseException){candidate.Context.Session.Cancel();continue;}
                    catch(OperationCanceledException)when(!token.IsCancellationRequested){continue;}
                }
                if(SameGuild(sender,candidate,guild))recipients.Add(candidate);
            }
            if(!SameGuild(sender,sender,guild))
            {await Reject(sender.Context,sequence,"公会成员资格已变化，请重新发送。",token);return new("LocalGuildChatRejected");}
            byte[] frame=Frame(65,LocalChatPackets.Guild(Character(sender).Name,request.Text));
            await Reply(sender.Context,sequence,true,token);
            foreach(var recipient in recipients)await Deliver(sender,recipient,frame,()=>SameGuild(sender,recipient,guild),token);
            await sender.Context.RecordResultAsync("LocalGuildChatForwarded",$"guild={guild}; recipients={recipients.Count}; UI=NOT_OBSERVED");
            return new("LocalGuildChatForwarded");
        }
        private async ValueTask<RouteResult> Private(LocalChatRequest request,Identity sender,Identity[] candidates,ushort sequence,CancellationToken token)
        {
            bool conversation=request.Kind is 38 or 42;
            string name=request.TargetName??"";
            var matches=candidates.Where(peer=>LocalEntryRules.NameKey(Character(peer).Name)==LocalEntryRules.NameKey(name)).Take(2).ToArray();
            Identity? target=matches.Length==1?matches[0]:null;
            if(request.Server is not (0 or 1)||target is not null&&request.Target is not (0 or ushort.MaxValue)&&request.Target!=target.Character)
                target=null;
            if(target is not null&&target.Context.Session!=sender.Context.Session)
            {
                var targetContext=target.Context;
                try{if(!await Authorize(target.Context,token)||!Current(target))target=null;}
                catch(LocalEntryLeaseException){targetContext.Session.Cancel();target=null;}
                catch(OperationCanceledException) when(!token.IsCancellationRequested){target=null;}
            }
            // Freeze every native string before acknowledging or delivering either side.
            if(target is null)
            {
                if(name.Length is 0 or >30||name.Any(char.IsControl))
                {await Reject(sender.Context,sequence,"私聊对象名称无效。",token);return new("LocalChatRejected");}
                var failure=LocalChatPackets.Private(conversation?(byte)38:(byte)1,1,name,"",conversation?name:null);
                await Reply(sender.Context,sequence,true,token);await sender.Context.SendAsync(Frame(65,failure),token);
                return new("LocalChatTargetOffline");
            }
            string speaker=Character(sender).Name,peerName=Character(target).Name;
            var incoming=Frame(65,LocalChatPackets.Private(conversation?(byte)38:(byte)1,0,speaker,request.Text,conversation?speaker:null));
            var outgoing=Frame(65,LocalChatPackets.Private(conversation?(byte)38:(byte)7,0,conversation?speaker:peerName,request.Text,conversation?peerName:null));
            await Reply(sender.Context,sequence,true,token);
            await sender.Context.SendAsync(outgoing,token);
            if(target.Context.Session!=sender.Context.Session)await Deliver(sender,target,incoming,static ()=>true,token);
            await sender.Context.RecordResultAsync("LocalChatPrivateForwarded",$"kind={request.Kind}; target={target.Character}; UI=NOT_OBSERVED");
            return new("LocalChatPrivateForwarded");
        }
        private static async ValueTask<RouteResult> Megaphone(LocalChatRequest request,Identity sender,Identity[] candidates,ushort sequence,ushort opcode,CancellationToken token)
        {
            var context=sender.Context;
            if(context.ChannelId is <0 or >255){await Reject(context,sequence,"当前频道不允许使用喇叭。",token,opcode);return new("LocalChatRejected");}
            if(Character(sender).Name.Length>=30)
            {await Reject(context,sequence,"角色名称超过喇叭显示长度，暂时无法发送。",token,opcode);return new("LocalChatRejected");}
            byte channel=context.NativeChannelInformation?(byte)context.ChannelId:(byte)0;
            byte[] notice=Frame(request.Links is null?LocalChatPackets.MegaphoneOpcode:LocalChatPackets.LinkedMegaphoneOpcode,
                LocalChatPackets.Megaphone(request.Kind,channel,sender.Character,Character(sender).Name,request.Text,request.Links));
            var result=await context.Session.SubmitAsync(new LocalChatMegaphoneCommand(sequence,request.Kind,request.Slot,request.Text,
                request.Links is null?"":Convert.ToBase64String(request.Links),request.Links?[0]??0),token);
            var outcome=result.Outcome as LocalChatOutcome??throw new ProtocolException("Missing chat owner result");
            if(!outcome.Accepted){await Reject(context,sequence,outcome.Reason??"无法使用喇叭。",token,opcode);return new("LocalChatRejected");}
            await Reply(context,sequence,true,token,opcode);
            if(outcome.Status=="Replay")return new("LocalChatReplay");
            // The native megaphone callback can decrement the sender's item. Reassert the absolute source slot after it.
            await context.SendAsync(notice,token);
            await context.SendAsync(Frame(14,LocalAssetsModule.ConsumableSlotPacket(outcome.Assets!,checked((ushort)request.Slot)),sequence),token);
            foreach(var recipient in candidates.Where(receiver=>receiver.Context.Session!=sender.Context.Session))
            {
                bool Scope()=>LocalChatRules.ServerWide(request.Kind)||recipient.Context.ChannelId==context.ChannelId;
                if(Scope())await Deliver(sender,recipient,notice,Scope,token);
            }
            await context.RecordResultAsync("LocalChatMegaphoneForwarded",$"kind={request.Kind}; source={request.Slot}; revision={outcome.Assets!.Revision}; UI=NOT_OBSERVED");
            return new("LocalChatMegaphoneForwarded");
        }
    }
}

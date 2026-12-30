using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalGuildCreationModule(ILocalGuildStore guilds,ILocalSocialTransferStore social,
    ILocalGuildFoundingStore founding,ILocalGuildCatalog catalog,TimeProvider? clock=null)
{
    private sealed class InvitationDenied(string message):Exception(message);
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    private sealed record Publication(ImmutableArray<IModuleState> Values):IModuleOutcome
    {public string Status=>"GuildCertification";public ImmutableArray<IModuleState> StateChanges=>Values;}
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is{Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:158 or 156}
                ?new(route.Key,new ResetHandler(this,route.Value))
                :route.Key is{Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:3 or 4 or 7 or 8 or 16 or 152}
                    ?new(route.Key,new IdentityHandler(this,route.Value)):route;
        foreach(ushort opcode in new ushort[]{68,731,733,734,735})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
    }
    private sealed class ResetHandler(LocalGuildCreationModule module,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            _=LocalGuildPackets.Read(packet.Opcode,packet.Body);
            if(context.NativeRequestIsNew==false)return new("LocalGuildCertificationStale");
            await module.ResetAsync(context,Peers(context),null,false,false,token);
            return await inner.HandleAsync(packet,context,token);
        }
    }
    private sealed class Handler(LocalGuildCreationModule module):IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>module.Handle(packet,context,token);}
    private sealed class IdentityHandler(LocalGuildCreationModule module,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=State(context.Session.Snapshot);var result=await inner.HandleAsync(packet,context,token);
            if(before.Active)
            {
                var snapshot=context.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
                if(account is null||!(before.Creator?.Matches(account)==true||before.Witness?.Matches(account)==true)
                    ||account.Selected!.Gameplay.Guild is not null||!LocalAssetsRules.CanMove(account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>()))
                    await module.ResetAsync(context,Peers(context),before.Nonce,false,false,token);
            }
            return result;
        }
    }
    private async ValueTask<RouteResult> Handle(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalGuildCreationRequest request;
        if(packet.Opcode==68){var basic=LocalGuildPackets.Read(68,packet.Body);request=new(68);if(basic.Argument!=1)return await Reject(packet,context,"Invalid create confirmation",token);}
        else request=LocalGuildCreationPackets.Read(packet.Opcode,packet.Body);
        if(context.NativeRequestIsNew==false)return await Reject(packet,context,"Old certification frame",token);
        Guid? expected=context.Session.Snapshot.Get<LocalGuildCertification>()?.Nonce;bool commitStarted=false;
        try
        {
            switch(packet.Opcode)
            {
                case 731:return await Introduction(packet,request,context,token);
                case 733:return await Invite(packet,request,context,token);
                case 734:return await Answer(packet,request,context,token);
                case 735:
                    await ResetAsync(context,Peers(context),expected,false,true,token);
                    return new("LocalGuildCertificationCanceled"); // Native735 has no ACK consumer.
                case 68:return await Create(packet,context,()=>commitStarted=true,token);
                default:throw new ProtocolException("Unsupported guild creation command");
            }
        }
        catch(Exception error) when((!commitStarted||error is LocalEntryPersistenceException)
            &&(error is InvitationDenied or InvalidDataException or LocalEntryLeaseException or LocalEntryNameTakenException or LocalEntryPersistenceException or OverflowException))
        {
            if(packet.Opcode is 733 or 734)
                await ResetAsync(context,Peers(context),expected,packet.Opcode==734,false,token);
            else if(packet.Opcode==68&&(error is InvalidDataException or LocalEntryLeaseException))
                await ResetAsync(context,Peers(context),expected,true,false,token);
            return await Reject(packet,context,error is InvitationDenied?error.Message:error.GetType().Name,token,
                error is InvitationDenied?error.Message:null);
        }
    }
    private async ValueTask<RouteResult> Introduction(WirePacket packet,LocalGuildCreationRequest request,RouteContext context,CancellationToken token)
    {
        if(!LocalGuildFoundingRules.ValidIntroduction(request.Introduction))throw new InvalidDataException("Guild introduction is invalid");
        await ResetAsync(context,Peers(context),null,false,false,token);
        await using var owners=await LocalSocialOwners.AcquireAsync([context],token);
        var snapshot=owners.Snapshot(context);var actor=await ReadReady(context,snapshot,token);
        string name=CheckedName(actor.Account,snapshot);
        var state=new LocalGuildCertification(Guid.NewGuid(),LocalGuildCertificationIdentity.Capture(actor.Account),null,name,request.Introduction,0,false,false);
        Publish(owners,new Dictionary<RouteContext,LocalGuildCertification>{{context,state}},token);
        await owners.ReleaseReservationsAsync();await Ack(packet,context,true,token);
        return new("LocalGuildIntroductionChecked");
    }
    private async ValueTask<RouteResult> Invite(WirePacket packet,LocalGuildCreationRequest request,RouteContext context,CancellationToken token)
    {
        if(request.Server!=ChannelDirectoryPackets.GuildCertificationRealm)throw new InvitationDenied("请选择本服的认证角色。");
        if(string.IsNullOrWhiteSpace(request.Name))throw new InvitationDenied("请输入认证角色的名称。");
        var target=await social.FindSocialCharacterAsync(request.Name,token)??throw new InvitationDenied("找不到这个认证角色，请核对角色名。");
        if(target.Account.Account==context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account)
            throw new InvitationDenied("认证人必须是另一个账号的角色。");
        var peers=Peers(context);var recipient=peers.SingleOrDefault(p=>p.Session.Id==target.Account.OwnerGuid
            &&p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==target.Character.Id)
            ??throw new InvitationDenied("认证角色未在线，请对方登录该角色并进入城镇后再邀请。");
        if(recipient.Session==context.Session)throw new InvitationDenied("认证人必须是另一个账号的角色。");
        await using var owners=await LocalSocialOwners.AcquireAsync([context,recipient],token);
        var actor=await ReadReady(context,owners.Snapshot(context),token);
        var witness=await ReadReady(recipient,owners.Snapshot(recipient),token,invitedWitness:true);
        if(actor.Account.Account==witness.Account.Account||witness.Account.Selected!.Id!=target.Character.Id)
            throw new InvalidDataException("Certification requires another current account");
        var state=Intent(owners.Snapshot(context),actor.Account);
        if(state.Witness is not null)
        {
            if(!state.Witness.Matches(witness.Account)||State(owners.Snapshot(recipient)).Nonce!=state.Nonce
                ||!state.Accepted&&!state.Pending(Now))throw new InvitationDenied("上次认证邀请已变更或过期，请重新邀请。");
            await owners.ReleaseReservationsAsync();await Ack(packet,context,true,token);
            if(state.Accepted)await Notify(context,673,LocalGuildCreationPackets.Result(true),state,token);
            return new("LocalGuildCertificationReplay");
        }
        var old=State(owners.Snapshot(recipient));
        bool currentOld=old.Creator?.Matches(witness.Account)==true||old.Witness?.Matches(witness.Account)==true;
        var otherIdentity=old.Creator?.Owner==recipient.Session.Id?old.Witness:old.Creator;
        if(otherIdentity is not null)currentOld&=peers.Any(p=>p.Session.Snapshot.Active&&otherIdentity.Matches(p.Session.Snapshot.Get<LocalAccountSnapshot>()));
        if(currentOld&&old.Active&&(old.Witness is null||old.Accepted||old.Expires>Now))throw new InvitationDenied("对方正在进行公会认证，请稍后再邀请。");
        var invitation=state with{Witness=LocalGuildCertificationIdentity.Capture(witness.Account),Expires=checked(Now+60)};
        Publish(owners,new Dictionary<RouteContext,LocalGuildCertification>{{context,invitation},{recipient,invitation}},token);
        await owners.ReleaseReservationsAsync();await Ack(packet,context,true,token);
        await Notify(recipient,672,LocalGuildCreationPackets.Invitation(invitation.Name,ChannelDirectoryPackets.GuildCertificationRealm,actor.Account.Selected!.Name,invitation.Introduction),invitation,token);
        return new("LocalGuildCertificationInvited");
    }
    private async ValueTask<RouteResult> Answer(WirePacket packet,LocalGuildCreationRequest request,RouteContext context,CancellationToken token)
    {
        var pending=State(context.Session.Snapshot);
        var creator=Peers(context).SingleOrDefault(p=>p.Session.Id==pending.Creator?.Owner)
            ??throw new InvalidDataException("Certification creator is no longer online");
        await using var owners=await LocalSocialOwners.AcquireAsync([creator,context],token);
        var caller=await ReadReady(context,owners.Snapshot(context),token);var source=await ReadReady(creator,owners.Snapshot(creator),token);
        var state=State(owners.Snapshot(context));
        if(!state.Active||state.Witness?.Matches(caller.Account)!=true||state.Creator?.Matches(source.Account)!=true
            ||State(owners.Snapshot(creator)).Nonce!=state.Nonce||Intent(owners.Snapshot(creator),source.Account).Nonce!=state.Nonce
            ||!state.Accepted&&!state.Pending(Now))throw new InvalidDataException("Certification reply has no current invitation");
        if(state.Accepted)
        {
            if(!request.Accepted)throw new InvalidDataException("Certification reply changed its completed answer");
            await owners.ReleaseReservationsAsync();await Ack(packet,context,true,token);
            return new("LocalGuildCertificationReplay");
        }
        var answer=request.Accepted?state with{Accepted=true}:state.Finish();
        Publish(owners,new Dictionary<RouteContext,LocalGuildCertification>{{creator,answer},{context,answer}},token);
        await owners.ReleaseReservationsAsync();await Ack(packet,context,true,token);
        await Notify(creator,673,LocalGuildCreationPackets.Result(request.Accepted),answer,token);
        await Notify(context,674,LocalGuildCreationPackets.Ended(),answer,token);
        return new(request.Accepted?"LocalGuildCertificationAccepted":"LocalGuildCertificationDeclined");
    }
    private async ValueTask<RouteResult> Create(WirePacket packet,RouteContext context,Action beginningCommit,CancellationToken token)
    {
        var preliminary=State(context.Session.Snapshot);
        if(!preliminary.Active||!preliminary.Accepted||preliminary.Creator?.Owner!=context.Session.Id||preliminary.Witness is null)
            throw new InvalidDataException("Guild creation needs a real accepted certification");
        var peer=Peers(context).SingleOrDefault(p=>p.Session.Id==preliminary.Witness.Owner)
            ??throw new InvalidDataException("Certification witness is no longer online");
        await using var owners=await LocalSocialOwners.AcquireAsync([context,peer],token);
        var creator=await ReadReady(context,owners.Snapshot(context),token);var witness=await ReadReady(peer,owners.Snapshot(peer),token);
        var state=Intent(owners.Snapshot(context),creator.Account);
        if(state.Nonce!=preliminary.Nonce||!state.Accepted||state.Witness?.Matches(witness.Account)!=true
            ||State(owners.Snapshot(peer))!=state)throw new InvalidDataException("Certification identities changed before creation");
        var plan=new LocalGuildFoundingPlan(creator,witness,state.Name,state.Introduction,catalog.Definition);
        LocalGuildFoundingRules.RequirePair(plan);
        using var prepared=await founding.PrepareGuildFoundingAsync(plan,token);
        LocalGuildFoundingRules.ValidatePrepared(plan,prepared);
        var contexts=new[]{context,peer};var actors=new[]{prepared.ProposedCreator,prepared.ProposedWitness};
        var view=LocalGuildModule.Decorate(new(prepared.Guild.Id,prepared.Guild.Name,prepared.Guild.Mark,
            prepared.Guild.Members.Select(member=>new LocalGuildMemberView(member.Id,member.Name,member.Job,member.GrowType,member.Level,member.Grade,
                LocalActorProjection.Channel(contexts[Array.FindIndex(actors,p=>p.Account.Selected!.Id==member.Id)]))).ToArray())
            {Notice=prepared.Guild.Notice},prepared.Guild);
        var creatorFrames=Created(context,prepared.ProposedCreator,view,prepared.Guild.Hall,packet.Sequence,true);
        var witnessFrames=Created(peer,prepared.ProposedWitness,view,prepared.Guild.Hall,0,false);
        var effects=new Dictionary<GameSession,CommandEffect>();
        for(int i=0;i<contexts.Length;i++)
        {
            var person=actors[i];var cleared=new LocalGuildPending(person.Account.OwnerGuid,person.Account.Epoch,person.Account.Selected!.Id,null);
            effects.Add(contexts[i].Session,new("LocalGuildFounding",new Publication([person.Account,person.Assets!,LocalGuildCertification.Empty,cleared])));
        }
        if(owners.TryCommit(effects,()=>{beginningCommit();try{prepared.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token) is null)
            throw new LocalEntryPersistenceException("GuildFoundingCommit",new InvalidDataException("The prepared guild creation was not committed"));
        await owners.ReleaseReservationsAsync();
        await Task.WhenAll(LocalSocialDelivery.SendFramesAsync(context,creatorFrames,token).AsTask(),
            LocalSocialDelivery.SendFramesAsync(peer,witnessFrames,CancellationToken.None).AsTask());
        return new("LocalGuildFoundingCreated");
    }
    private static byte[][] Created(RouteContext context,LocalSocialParticipant person,LocalGuildView guild,LocalGuildHallView? hall,ushort sequence,bool creator)
    {
        byte grade=person.Account.Selected!.Gameplay.Guild!.Grade;
        var frames=new List<byte[]>();if(creator)frames.Add(Frame(1,68,sequence,LocalGuildPackets.Accepted()));
        frames.Add(Frame(0,71,sequence,LocalGuildPackets.Created(guild)));frames.Add(Frame(0,70,sequence,LocalGuildPackets.Info(guild,grade,context.Client110Bridge)));
        frames.Add(Frame(0,127,sequence,[grade]));frames.Add(Frame(0,2,sequence,LocalActorProjection.Mode0(context,LocalEntryModule.View(person.Account.Selected))));
        if(creator)frames.Add(Frame(0,13,sequence,context.Client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(person.Assets!):LocalAssetsModule.BagPacket(person.Assets!)));
        if(hall is not null)frames.Add(LocalGuildModule.HallFrame(hall,sequence));
        if(context.Client110Bridge && !LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()))
            frames.Add(Frame(0,Client110CharacterBuffPackets.AddOpcode,sequence,
                Client110CharacterBuffPackets.AddUntimed([Client110CharacterBenefits.Guardian(1)])));
        return frames.ToArray();
    }
    private async Task<LocalSocialParticipant> ReadReady(RouteContext context,SessionSnapshot snapshot,CancellationToken token,bool invitedWitness=false)
    {
        var expected=snapshot.Get<LocalAccountSnapshot>()??throw new LocalEntryLeaseException();
        if(!snapshot.Active||!LocalEntryRules.Owns(expected,context.Session.Id))throw new LocalEntryLeaseException();
        var person=await social.ReadSocialParticipantAsync(expected,token);
        if(person.Assets is null||snapshot.Get<LocalAssetsSnapshot>() is not {} shown||!LocalItemRules.SameAssets(person.Assets,shown))
            throw new InvalidDataException("Guild certification requires current assets");
        if(!LocalAssetsRules.CanMove(person.Account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>())
            ||snapshot.Get<LocalPlayerTradeState>() is {Active:true})
        {
            if(invitedWitness)throw new InvitationDenied("请认证人回到城镇并结束交易后再邀请。");
            throw new InvalidDataException("Guild certification requires a ready town owner");
        }
        if(person.Account.Selected!.Gameplay.Guild is not null||await guilds.ReadGuildAsync(person.Account,token) is not null)
        {
            if(invitedWitness)throw new InvitationDenied("认证角色已经加入公会，请更换认证人。");
            throw new InvalidDataException("Guild certification requires an unaffiliated owner");
        }
        return person with{Assets=person.Assets with{LastMove=shown.LastMove}};
    }
    private static string CheckedName(LocalAccountSnapshot account,SessionSnapshot snapshot)
        =>snapshot.Get<LocalGuildPending>() is {} pending&&pending.Owner==account.OwnerGuid&&pending.Epoch==account.Epoch
            &&pending.Character==account.Selected?.Id&&pending.Name is {} name?name:throw new InvalidDataException("Guild name is not checked for this owner");
    private static LocalGuildCertification Intent(SessionSnapshot snapshot,LocalAccountSnapshot account)
    {
        var state=State(snapshot);
        if(!state.Active||state.Creator?.Matches(account)!=true||state.Name!=CheckedName(account,snapshot))
            throw new InvalidDataException("Guild introduction or name changed from its current certification intent");
        return state;
    }
    private static LocalGuildCertification State(SessionSnapshot snapshot)=>snapshot.Get<LocalGuildCertification>()??LocalGuildCertification.Empty;
    private static RouteContext[] Peers(RouteContext context)=>(context.OnlinePeers?.Invoke()??[]).Append(context).DistinctBy(p=>p.Session.Id).ToArray();
    private static void Publish(LocalSocialOwners owners,IReadOnlyDictionary<RouteContext,LocalGuildCertification> states,CancellationToken token)
    {
        var effects=states.ToDictionary(p=>p.Key.Session,p=>new CommandEffect("LocalGuildCertification",new Publication([p.Value])));
        if(owners.TryCommit(effects,()=>true,token) is null)throw new LocalEntryLeaseException();
    }
    private async ValueTask ResetAsync(RouteContext context,IReadOnlyList<RouteContext> peers,Guid? expected,bool notifySelf,bool clearName,CancellationToken token)
    {
        var original=State(context.Session.Snapshot);if(expected is {} nonce&&original.Nonce!=nonce)return;
        if(!original.Active){return;}
        Guid otherOwner=original.Creator?.Owner==context.Session.Id?original.Witness?.Owner??Guid.Empty:original.Creator?.Owner??Guid.Empty;
        var other=peers.FirstOrDefault(p=>p.Session!=context.Session&&p.Session.Id==otherOwner&&p.Session.Snapshot.Active);
        await using var owners=await LocalSocialOwners.AcquireAsync(other is null?[context]:[context,other],token);
        if(State(owners.Snapshot(context)).Nonce!=original.Nonce)return;
        var ended=original.Finish();var effects=new Dictionary<GameSession,CommandEffect>();
        var notifications=new List<(RouteContext Context,ushort Opcode)>();
        foreach(var recipient in other is null?new[]{context}:new[]{context,other})
        {
            var current=State(owners.Snapshot(recipient));if(current.Nonce!=original.Nonce)
            {effects.Add(recipient.Session,new("LocalGuildCertificationUnchanged",new Publication([])));continue;}
            var values=ImmutableArray.CreateBuilder<IModuleState>();values.Add(recipient==context&&!notifySelf?LocalGuildCertification.Empty:ended);
            var account=owners.Snapshot(recipient).Get<LocalAccountSnapshot>();
            if(clearName&&recipient==context&&account?.Selected is {} selected)values.Add(new LocalGuildPending(account.OwnerGuid,account.Epoch,selected.Id,null));
            effects.Add(recipient.Session,new("LocalGuildCertificationReset",new Publication(values.ToImmutable())));
            if(recipient!=context||notifySelf)
            {
                if(original.Creator?.Matches(account)==true)notifications.Add((recipient,673));
                else if(original.Witness?.Matches(account)==true)notifications.Add((recipient,674));
            }
        }
        if(owners.TryCommit(effects,()=>true,token) is null)throw new LocalEntryLeaseException();
        await owners.ReleaseReservationsAsync();
        foreach(var item in notifications)await Notify(item.Context,item.Opcode,item.Opcode==673?LocalGuildCreationPackets.Result(false):[],ended,token);
    }
    public async ValueTask ClosedAsync(GameSession session,IReadOnlyList<RouteContext> peers,CancellationToken token)
    {
        var original=State(session.Snapshot);if(!original.Active)return;
        Guid otherOwner=original.Creator?.Owner==session.Id?original.Witness?.Owner??Guid.Empty:original.Creator?.Owner??Guid.Empty;
        var other=peers.FirstOrDefault(p=>p.Session.Id==otherOwner&&p.Session.Snapshot.Active);if(other is null)return;
        await using var owners=await LocalSocialOwners.AcquireAsync([other],token);
        if(State(owners.Snapshot(other)).Nonce!=original.Nonce)return;
        var ended=original.Finish();Publish(owners,new Dictionary<RouteContext,LocalGuildCertification>{{other,ended}},token);
        await owners.ReleaseReservationsAsync();var account=other.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(original.Creator?.Matches(account)==true)await Notify(other,673,LocalGuildCreationPackets.Result(false),ended,token);
        else if(original.Witness?.Matches(account)==true)await Notify(other,674,[],ended,token);
    }
    private static ValueTask Ack(WirePacket packet,RouteContext context,bool success,CancellationToken token)
        =>LocalSocialDelivery.SendFramesAsync(context,[Frame(1,packet.Opcode,packet.Sequence,success?LocalGuildPackets.Accepted():LocalGuildPackets.Rejected())],token);
    private async ValueTask Notify(RouteContext context,ushort opcode,byte[] body,LocalGuildCertification source,CancellationToken token)
    {
        bool Current()
        {
            var current=State(context.Session.Snapshot);
            var identity=opcode==673?source.Creator:source.Witness;
            return identity?.Matches(context.Session.Snapshot.Get<LocalAccountSnapshot>())==true&&current.Nonce==source.Nonce&&(opcode switch
            {672=>current.Pending(Now),673=>source.Accepted?current.Active&&current.Accepted:current.Ended,674=>current.Ended||current.Accepted,_=>false});
        }
        if(context.TrySendProjection is {} enqueue)
        {
            var guarded=context with{TrySendProjection=(frames,current,sent)=>enqueue(frames,()=>current()&&Current(),sent)};
            await LocalSocialDelivery.SendFramesAsync(guarded,[Frame(0,opcode,0,body)],token);
        }
        else if(Current())await LocalSocialDelivery.SendFramesAsync(context,[Frame(0,opcode,0,body)],token);
    }
    private static async ValueTask<RouteResult> Reject(WirePacket packet,RouteContext context,string reason,CancellationToken token,string? notice=null)
    {
        if(packet.Opcode!=735)await Ack(packet,context,false,token);
        if(packet.Opcode==733)await LocalSocialDelivery.SendFramesAsync(context,
            [Frame(0,488,0,LocalServerNoticePackets.Announcement(notice??"认证邀请未发出，请重新确认角色状态后再试。"))],token);
        await context.RecordResultAsync("LocalGuildCertificationRejected",$"opcode={packet.Opcode}; reason={reason}");
        return new("LocalGuildCertificationRejected",reason);
    }
    private static byte[] Frame(byte kind,ushort opcode,ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,sequence,body);
}

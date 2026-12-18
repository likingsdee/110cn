using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGuildServicesModule
{
    // One active session owns at most one notice revision and 1000 memo
    // revisions. Entries disappear with the session, and reset on guild/epoch.
    private sealed class Fence
    {
        public Guid Owner;public long Epoch;public ushort Character;public uint Guild;
        public Dictionary<ushort,long> Fields {get;}=[];
    }
    private static readonly ConditionalWeakTable<GameSession,Fence> Fences=new();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{154,224,732})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalGuildServicesCommand command;
            if(packet.Opcode==732)
            {
                var edit=LocalGuildServicesPackets.ReadRecruitment(packet.Body);
                command=new(732,edit.Promotion,new(edit.Mask,edit.Webpage,edit.Tags,edit.Mode));
            }
            else command=new(packet.Opcode,LocalGuildServicesPackets.Read(packet.Opcode,packet.Body));
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalGuildServicesOutcome??throw new ProtocolException("Guild service owner omitted its result");
            if(outcome.Result==LocalGuildServicesStatus.LeaseLost)throw new ProtocolException("Guild services account lease lost");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                outcome.Result==LocalGuildServicesStatus.Accepted?[1]:LocalGuildPackets.Rejected(outcome.Result==LocalGuildServicesStatus.PermissionDenied?(ushort)7:(ushort)0)),token);
            if(packet.Opcode==732&&outcome.Result is not (LocalGuildServicesStatus.Accepted or LocalGuildServicesStatus.PermissionDenied))
            {
                string notice=outcome.Result switch
                {
                    LocalGuildServicesStatus.UnsupportedSetting=>outcome.Reason!,
                    LocalGuildServicesStatus.PersistenceFailure=>"公会设置保存失败，请稍后再试。",
                    _=>"未保存公会设置，请检查宣传文字和标签后重试。"
                };
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,0,LocalServerNoticePackets.Announcement(notice)),token);
            }
            if(outcome.Result==LocalGuildServicesStatus.Accepted&&outcome.Guild is {} guild)
            {
                if(packet.Opcode==732)
                {
                    var info=LocalGuildPackets.Info(LocalGuildModule.InfoView(guild),outcome.Account.Selected!.Gameplay.Guild!.Grade,context.Client110Bridge);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,70,packet.Sequence,info),token);
                    return new("LocalGuildRecruitmentSaved");
                }
                var actor=outcome.Account.Selected!;ushort field=packet.Opcode==154?(ushort)0:actor.Id;
                byte[] body=packet.Opcode==154?LocalGuildServicesPackets.Notice(guild.Notice)
                    :LocalGuildServicesPackets.Memo(actor.Name,guild.MemberMemos.GetValueOrDefault(actor.Id,""));
                ushort opcode=packet.Opcode==154?(ushort)141:(ushort)197;
                var frame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body);
                foreach(var peer in (context.OnlinePeers?.Invoke()??[]).Append(context).DistinctBy(p=>p.Session))
                {
                    var snapshot=peer.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
                    if(!snapshot.Active||account is not {Selected:{} member}||member.Gameplay.Guild?.Id!=guild.Id
                        ||!guild.Members.Any(m=>m.Id==member.Id)||!LocalEntryRules.Owns(account,peer.Session.Id))continue;
                    var fence=Fences.GetValue(peer.Session,static _=>new Fence());
                    bool Current()
                    {
                        var state=peer.Session.Snapshot;var current=state.Get<LocalAccountSnapshot>();
                        lock(fence)return state.Active&&current is {Selected:{} selected}&&current.OwnerGuid==account.OwnerGuid&&current.Epoch==account.Epoch
                            &&selected.Id==member.Id&&selected.Gameplay.Guild?.Id==guild.Id
                            &&fence.Fields.GetValueOrDefault(field)==guild.ServicesRevision;
                    }
                    lock(fence)
                    {
                        if(fence.Owner!=account.OwnerGuid||fence.Epoch!=account.Epoch||fence.Character!=member.Id||fence.Guild!=guild.Id)
                        {fence.Fields.Clear();fence.Owner=account.OwnerGuid;fence.Epoch=account.Epoch;fence.Character=member.Id;fence.Guild=guild.Id;}
                        foreach(ushort key in fence.Fields.Keys.Where(key=>key!=0&&!guild.Members.Any(m=>m.Id==key)).ToArray())fence.Fields.Remove(key);
                        if(fence.Fields.TryGetValue(field,out long revision)&&revision>guild.ServicesRevision)continue;
                        if(!fence.Fields.ContainsKey(field)&&fence.Fields.Count>=LocalGuildGrowthRules.MaximumMemberCapacity+1)throw new ProtocolException("Guild service receiver field budget exceeded");
                        fence.Fields[field]=guild.ServicesRevision;
                        if(peer.TrySendProjection is {} enqueue){enqueue([frame],Current,static()=>{});continue;}
                    }
                    if(Current())await LocalSocialDelivery.SendFramesAsync(peer with{SendAsync=(bytes,cancellation)=>Current()?peer.SendAsync(bytes,cancellation):ValueTask.CompletedTask},
                        [frame],ReferenceEquals(peer.Session,context.Session)?token:CancellationToken.None);
                }
            }
            await context.RecordResultAsync("LocalGuildServices"+outcome.Result,$"opcode={packet.Opcode}; guild={outcome.Guild?.Id}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalGuildServices"+outcome.Result,outcome.Reason);
        }
    }
}

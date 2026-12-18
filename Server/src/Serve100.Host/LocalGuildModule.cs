using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGuildModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{67,140,156,158,339,737,1445,1446,1447,1761})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler());
        foreach(ushort op in new ushort[]{348,349,351,352,365,736})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new LocalGuildApplicationHandler());
    }
    private static LocalGuildView MemberPageView(LocalGuildSnapshot g,RouteContext context)
    {
        var online=(context.OnlinePeers?.Invoke()??[]).Append(context).DistinctBy(p=>p.Session)
            .Where(p=>p.Session.Snapshot.Active&&p.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} c} a
                &&LocalEntryRules.Owns(a,p.Session.Id)&&c.Gameplay.Guild?.Id==g.Id)
            .GroupBy(p=>p.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id)
            .ToDictionary(p=>p.Key,p=>LocalActorProjection.Channel(p.OrderByDescending(c=>c.Session.Snapshot.Get<LocalAccountSnapshot>()!.Epoch).First()));
        return Project(g,online);
    }
    internal static LocalGuildView InfoView(LocalGuildSnapshot guild)=>Project(guild,null);
    internal static byte[] HallFrame(LocalGuildHallView hall,ushort sequence)
        =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1819,sequence,
            LocalGuildPackets.Hall(hall.Npcs.Select(npc=>new LocalGuildHallNpcRow(npc.Id,npc.Level,npc.UpgradeEndsAt)).ToArray()));
    private static LocalGuildView Project(LocalGuildSnapshot g,IReadOnlyDictionary<ushort,byte>? online)
    {
        return Decorate(new(g.Id,g.Name,g.Mark,g.Members.Select(m=>new LocalGuildMemberView(m.Id,m.Name,m.Job,m.GrowType,m.Level,m.Grade,
            online?.GetValueOrDefault(m.Id,(byte)255)??255){Memo=g.MemberMemos.GetValueOrDefault(m.Id,"")}).ToArray()){Notice=g.Notice},g);
    }
    internal static LocalGuildView Decorate(LocalGuildView view,LocalGuildSnapshot guild)
    {
        LocalGuildGrowthRules.Validate(guild.Progress);
        if(guild.Progress.GuildId!=guild.Id||guild.Progress.PurchasedContents.Any(id=>id>byte.MaxValue))
            throw new ProtocolException("Guild progress projection owner or content width differs");
        return view with{Promotion=guild.Progress.Recruitment?.Promotion??"",Tags=guild.Progress.Recruitment?.Tags??0,
            RecruitmentMode=guild.Progress.Recruitment?.Mode??0,LegacyFund=guild.Progress.LegacyGoldFund,
            Reform=new(guild.Hall?.Class??0,guild.Hall?.Level??1,guild.Progress.Experience,
                PublicFunds:guild.Progress.PublicFunds,GuildCrystal:guild.Hall?.Crystal??guild.Progress.GuildCrystal),
            Contents=guild.Progress.PurchasedContents.Order().Select(id=>new LocalGuildContentView((byte)id,0,0,0)).ToArray()};
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var r=LocalGuildPackets.Read(packet.Opcode,packet.Body);
            var search=r.Opcode==1445?new LocalGuildSearch(r.SearchMode,r.Name??"",r.Argument,r.Page):null;
            var result=await context.Session.SubmitAsync(new LocalGuildCommand(r.Opcode,r.Name,r.Argument,search),token);
            var o=result.Outcome as LocalGuildOutcome??throw new ProtocolException("Guild owner omitted its result");
            if(o.Result==LocalGuildStatus.LeaseLost)throw new ProtocolException("Guild account lease lost");
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>();
            byte[]? hallFrame=null;
            switch(o.Result)
            {
                case LocalGuildStatus.Opened:break; // The window selects its realm from Channel18. N673 is a real peer answer.
                case LocalGuildStatus.NameAvailable:packets.Add((1,156,LocalGuildPackets.Accepted()));break;
                case LocalGuildStatus.Created:
                    var created=InfoView(o.Guild!);
                    packets.Add((1,68,LocalGuildPackets.Accepted()));
                    packets.Add((0,71,LocalGuildPackets.Created(created)));
                    packets.Add((0,70,LocalGuildPackets.Info(created,1,context.Client110Bridge)));
                    packets.Add((0,127,[1]));
                    packets.Add((0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(o.Account.Selected!))));
                    packets.Add((0,13,context.Client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(o.Assets!):LocalAssetsModule.BagPacket(o.Assets!)));break;
                case LocalGuildStatus.Info:
                    if(o.Guild is {} g&&o.Account.Selected is {} actor
                        &&g.Members.FirstOrDefault(member=>member.Id==actor.Id) is {} member)
                    {
                        packets.Add((0,70,LocalGuildPackets.Info(InfoView(g),member.Grade,context.Client110Bridge)));
                        packets.Add((0,127,[member.Grade]));
                        if(g.Hall is {} hall)hallFrame=HallFrame(hall,packet.Sequence);
                    }
                    break; // Both native queries refresh notifications without a verified ACK consumer.
                case LocalGuildStatus.Members when packet.Opcode==1447:
                    foreach(var page in LocalGuildPackets.MemberGradePages(InfoView(o.Guild!)))packets.Add((1,page.Opcode,page.Body));
                    break;
                case LocalGuildStatus.Members:packets.Add((1,packet.Opcode,LocalGuildPackets.Members(MemberPageView(o.Guild!,context),packet.Opcode==140)));break;
                case LocalGuildStatus.EmptyMembers:packets.Add((1,140,LocalGuildPackets.EmptyAllMembers()));break;
                case LocalGuildStatus.Directory:
                    var directory=o.Directory!;
                    var rows=directory.Guilds.Select(DirectoryRow).ToArray();
                    var members=packet.Opcode==1446?directory.Characters.Select(c=>new LocalGuildDirectoryCharacter(c.Guild,c.Name)).ToArray():null;
                    packets.Add((1,r.Opcode,LocalGuildPackets.Directory(directory.Total,directory.Page,rows,members)));
                    break;
                case LocalGuildStatus.Detail:
                    var detail=o.Detail!;
                    packets.Add((1,r.Opcode,LocalGuildPackets.DirectoryDetail(DirectoryRow(detail.Guild),detail.Created,detail.Capacity)));
                    break;
                default:
                    if(packet.Opcode is not (158 or 339 or 1761))packets.Add((1,packet.Opcode,LocalGuildPackets.Rejected(o.Result==LocalGuildStatus.NameTaken?(ushort)107:(ushort)0)));
                    break;
            }
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(hallFrame is not null)await context.SendAsync(hallFrame,token);
            await context.RecordResultAsync("LocalGuild"+o.Result,$"opcode={packet.Opcode}; guild={o.Guild?.Id}; reason={o.Reason}; UI=NOT_OBSERVED");
            return new("LocalGuild"+o.Result,o.Reason);
        }
        private static LocalGuildDirectoryRow DirectoryRow(LocalGuildDirectoryEntry guild)
            =>new(guild.Id,guild.Name,guild.Master,guild.MemberCount,guild.Mark,guild.Promotion,guild.Tags,guild.RecruitmentMode);
    }
}

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed class SearchHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var query=LocalRaidPackets.ReadSearch(packet.Body);
            if(query.Kind==1)
            {
                // The alternate tab lists C659 waiting registrations. This server accepts none.
                await Send(LocalRaidPackets.WaitingListOpcode,new PacketWriter().U32(0).Bytes());
                return new("LocalRaidWaitingList");
            }
            var read=await context.Session.SubmitAsync(new LocalRaidRefreshCommand(),token);
            var outcome=read.Outcome as LocalRaidOutcome??throw new ProtocolException("Raid search omitted its owner result");
            LocalRaidListRow[] matches=[];
            if(outcome.Result==LocalRaidStatus.List&&query.SortRaw<=6&&query.DirectionRaw<=1
                &&query.ChannelFilterRaw<=1&&query.RecruitingFilterRaw<=1&&query.Roles<=7)
            {
                var rows=outcome.Recruiting is {} shared?LocalRaidSharedProjection.Rows(shared.Directory,context.Client110Bridge)
                    :outcome.Raid is {} own?[new LocalRaidListRow(View(own,outcome.Account,context),checked((byte)own.Members.Length))]:[];
                // The owner already restricts this directory to live recruiting rosters in the viewer's channel.
                matches=rows.Where(row=>(query.Roles==7||(row.Metadata.Flags.RecruitRolesRaw&query.Roles)!=0)
                    &&row.Metadata.TitleBytes.AsSpan().IndexOf(query.Title)>=0).ToArray();
                Array.Sort(matches,(left,right)=>
                {
                    int order=query.SortRaw switch
                    {
                        3=>left.Metadata.TitleBytes.AsSpan().SequenceCompareTo(right.Metadata.TitleBytes),
                        5=>left.ListRaw110.CompareTo(right.ListRaw110),
                        6=>(left.Metadata.Flags.SingleRaw,left.Metadata.Flags.HardRaw)
                            .CompareTo((right.Metadata.Flags.SingleRaw,right.Metadata.Flags.HardRaw)),
                        _=>0 // Channel, recruiting phase and the unset PC-room marker tie in this directory.
                    };
                    if(order!=0)return query.DirectionRaw==0?order:-order;
                    return left.Metadata.Id.CompareTo(right.Metadata.Id);
                });
            }
            int offset=(int)Math.Min((uint)matches.Length,query.Offset);
            await Send(LocalRaidPackets.SearchResultsOpcode,LocalRaidPackets.SearchResults(
                checked((uint)matches.Length),matches.AsSpan(offset,Math.Min(33,matches.Length-offset)).ToArray(),context.Client110Bridge));
            return new("LocalRaidSearch",outcome.Reason);

            ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
        }
    }
}

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    private LocalSharedRaid CapturePreyMemberLocations(LocalSharedRaid raid,LocalRaidSharedRuntime runtime)
    {
        if(raid.RaidType!=3||runtime.Phase!=LocalRaidSharedRuntimePhase.Running)return raid;
        ImmutableArray<LocalSharedRaidMember>.Builder? rows=null;
        for(int i=0;i<raid.Members.Length;i++)
        {
            var member=raid.Members[i];
            if(runtime.RetiredBindings.Contains(member.Identity)||!_participants.IsCurrent(member.Identity))continue;
            var channel=member.Identity.Session.Snapshot.Get<LocalChannelState>();
            if(channel?.SelectionGeneration!=member.Identity.SelectionGeneration)continue;
            ushort location=PreyMemberLocation(member,runtime,channel);
            if(location==member.PreyLocation)continue;
            rows??=raid.Members.ToBuilder();
            rows[i]=member with {PreyLocation=location};
        }
        return rows is null?raid:raid with {Members=rows.MoveToImmutable()};
    }

    internal static ushort PreyMemberLocation(LocalSharedRaidMember member,LocalRaidSharedRuntime runtime,LocalChannelState channel)
    {
        // The ship target can change between reservation and arrival. The run's committed
        // placement is retained through a clear until this individual leaves the result scene.
        foreach(var run in runtime.Runs.Values)
        {
            if(!run.Entered||!run.Members.Any(row=>row.Identity==member.Identity&&row.Life!=LocalRaidSharedMemberLife.Exited))continue;
            if(runtime.Mechanics.PreyPresence is {} presence)
            {
                var binding=presence.Runs.FirstOrDefault(row=>row.PartyId==run.PartyId&&row.RunId==run.RunId)
                    ??presence.PlacementHolds.FirstOrDefault(row=>row.Run.PartyId==run.PartyId&&row.Run.RunId==run.RunId)?.Run;
                if(binding is {Area:>=301 and <=320}&&binding.Members.Contains(member.Identity.Uid))
                    return checked((ushort)binding.Area);
            }
            return member.PreyLocation;
        }
        if(channel is {Kind:LocalChannelKind.Prey,Ready:true,Position:{Town:59,Area:>=2 and <=5} town})
            return town.Area;
        return member.PreyLocation;
    }
}

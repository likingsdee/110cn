using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    internal static bool ValidPreyMarks(LocalSharedRaid raid,byte maximum,bool requireAll)
    {
        var used=new HashSet<byte>();
        return raid.Members.All(member=>member.GroupNumber==0
            ?!requireAll&&member.PreySlotCode==0
            :member.GroupNumber<=maximum&&member.PreySlotCode/10==member.GroupNumber
                &&member.PreySlotCode%10 is >=1 and <=4&&used.Add(member.PreySlotCode));
    }

    public Task<LocalRaidSharedRuntimeOutcome> RefreshPreyBoardingAsync(LocalPlayerIdentity player,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.PreyBoarding,player),token);

    private CommandEffect RefreshPreyBoarding(LocalRaidRecruitingState state,LocalPlayerIdentity? player,Guid raidId)
    {
        if(player is not null)
        {
            if(!state.Memberships.TryGetValue(player.Account,out var membership)||membership.Identity!=player)
                return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped);
            raidId=membership.RaidId;
        }
        if(!state.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Phase!=LocalRaidSharedRuntimePhase.Running
            ||!state.Raids.TryGetValue(raidId,out var raid)||raid is not {RaidType:3,Mode:LocalRaidMode.Normal})
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped);
        var busy=runtime.Runs.Values.SelectMany(run=>run.Members).Where(row=>row.Life!=LocalRaidSharedMemberLife.Exited)
            .Select(row=>row.Identity).ToHashSet();
        byte Side(LocalPlayerIdentity identity)
        {
            if(busy.Contains(identity))return 0;
            var channel=identity.Session.Snapshot.Get<LocalChannelState>();
            if(channel?.Position is not {Town:59,Area:4 or 5} point||!RuntimeQualified(state,identity,runtime))return 0;
            // An exited run's client can still have its old boarding scene until its
            // town return sync commits. Do not board it again in that interval.
            if(runtime.Runs.Values.Any(run=>run.EnteredScenes.TryGetValue(identity.Uid,out var entry)
                &&ReferenceEquals(entry,channel)))return 0;
            return checked((byte)point.Area);
        }
        var sides=raid.Members.ToDictionary(row=>row.Identity,row=>Side(row.Identity));
        var arrivals=runtime.PreyBoarders.Where(row=>sides.GetValueOrDefault(row.Identity)==row.Side).ToList();
        foreach(var member in raid.Members)
        {
            if(player is not null&&member.Identity!=player)continue;
            byte side=sides[member.Identity];
            if(side!=0&&!arrivals.Any(row=>row.Identity==member.Identity))arrivals.Add((member.Identity,side));
        }
        var parties=state.Parties;
        long version=state.Version+1;
        foreach(var party in state.Parties.Values.Where(p=>p.RaidId==raidId))
        {
            var members=party.Members.Where(row=>busy.Contains(row.Identity)||sides.GetValueOrDefault(row.Identity)==party.PreyBoardingSide).ToImmutableArray();
            if(members.Length==party.Members.Length)continue;
            parties=members.Length<2?parties.Remove(party.PartyId):parties.SetItem(party.PartyId,
                party with {Members=members,Leader=members[0].Identity,Version=version});
        }
        var assigned=parties.Values.Where(p=>p.RaidId==raidId).SelectMany(p=>p.Members).Select(row=>row.Identity).ToHashSet();
        var indices=state.ChannelPartyIndices;
        ushort high=indices.GetValueOrDefault(raid.ChannelId);
        foreach(byte side in new byte[]{4,5})
        {
            var waiting=new Queue<LocalPlayerIdentity>(arrivals.Where(row=>row.Side==side&&!assigned.Contains(row.Identity)).Select(row=>row.Identity));
            foreach(var partial in parties.Values.Where(p=>p.RaidId==raidId&&p.PreyBoardingSide==side&&p.Members.Length<4
                &&p.Members.All(row=>!busy.Contains(row.Identity))).OrderBy(p=>p.Index).ToArray())
            {
                if(waiting.Count==0)break;
                var members=partial.Members.ToBuilder();
                for(byte slot=0;slot<4&&waiting.Count>0;slot++)
                    if(!members.Any(row=>row.Slot==slot))members.Add(new(waiting.Dequeue(),slot));
                parties=parties.SetItem(partial.PartyId,partial with {Members=members.ToImmutable(),Version=version});
            }
            while(waiting.Count>=2)
            {
                if(high>=ushort.MaxValue-1)throw RuntimeBad("Prey boarding party indices are exhausted");
                var members=ImmutableArray.CreateBuilder<LocalSharedRaidPartyMember>();
                while(members.Count<4&&waiting.Count>0)members.Add(new(waiting.Dequeue(),(byte)members.Count));
                byte group=1;
                while(parties.Values.Any(p=>p.RaidId==raidId&&p.GroupNumber==group))group++;
                var party=new LocalSharedRaidParty(Guid.NewGuid(),++high,raidId,raid.ChannelId,group,members[0].Identity,
                    members.ToImmutable(),[],uint.MaxValue,2,raid.SourceHash,version){PreyBoardingSide=side};
                parties=parties.Add(party.PartyId,party);
                indices=indices.SetItem(raid.ChannelId,high);
            }
        }
        if(parties==state.Parties&&arrivals.SequenceEqual(runtime.PreyBoarders))
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime,actor:player);
        var updated=runtime with {PreyBoarders=arrivals.ToImmutableArray(),Version=runtime.Version+1};
        var next=state with {Version=version,Parties=parties,ChannelPartyIndices=indices,Runtimes=state.Runtimes.SetItem(raidId,updated),
            Raids=state.Raids.SetItem(raidId,CapturePreyMemberLocations(raid,updated) with {Version=version})};
        return RuntimeEffect(state,next,LocalRaidSharedRuntimeStatus.ClockAdvanced,updated,
            validate:()=>sides.All(pair=>Side(pair.Key)==pair.Value),actor:player);
    }

    internal static byte PreyMarkerSlot(LocalSharedRaid raid,LocalPlayerIdentity leader)
        =>checked((byte)(raid.Members.Single(member=>member.Identity==leader).GroupNumber-1));

    private static bool PreyDungeonSideCurrent(LocalRaidSharedRuntime runtime,IEnumerable<LocalPlayerIdentity> members,uint dungeon,byte expectedSide)
    {
        byte side=CommonPreyDeckSide(59,members.Select(member=>member.Session.Snapshot.Get<LocalChannelState>()?.Position).ToArray());
        if(side==0||side!=expectedSide)return false;
        return runtime.Mechanics.PreyAreas is not {} layout||layout.Areas.Values.Any(slot=>(uint)slot.Dungeon==dungeon
            &&PreyDeckEntryArea(slot,runtime.Reservation.Raid.Mode)==side);
    }

    private static IEnumerable<LocalSharedRaidParty> PreyLandingParties(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime)
    {
        var parties=state.Parties.Values.Where(p=>p.RaidId==runtime.RaidId).OrderBy(p=>p.Index).ToArray();
        foreach(var party in parties)yield return party;
        var raid=state.Raids.GetValueOrDefault(runtime.RaidId);
        if(raid is not {RaidType:3,Mode:LocalRaidMode.Normal})yield break;
        foreach(var member in raid.Members)
        {
            if(runtime.DisconnectedMembers.ContainsKey(member.Identity.Account)||runtime.RetiredBindings.Contains(member.Identity)
                ||parties.Any(p=>p.Members.Any(row=>row.Identity==member.Identity))
                ||runtime.Runs.Values.Any(run=>run.Members.Any(row=>row.Identity==member.Identity&&row.Life!=LocalRaidSharedMemberLife.Exited)))continue;
            // A solo landing uses the same dungeon machinery without registering a party or advertising peers.
            yield return new(member.Identity.OwnerGuid,ushort.MaxValue,raid.RaidId,raid.ChannelId,member.GroupNumber,member.Identity,
                [new(member.Identity,0)],[],uint.MaxValue,2,raid.SourceHash,raid.Version);
        }
    }
}

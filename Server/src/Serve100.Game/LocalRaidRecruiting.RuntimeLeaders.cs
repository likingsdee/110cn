namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    private static LocalRaidSharedRuntime RecordMemberLoaded(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,LocalPlayerIdentity actor)
    {
        var history=runtime.History.Add(new LocalRaidSharedRuntimeEvent(runtime.NextCursor,LocalRaidSharedRuntimeEventKind.MemberLoaded,
            run.RunId,actor,null,[]){RunAfter=run,RunsAfter=[run],RoomGeneration=run.RoomGeneration,
                PhaseGeneration=runtime.Stage.Scope.PhaseGeneration});
        if(history.Length>256)history=history.RemoveAt(0);
        return runtime with {Runs=runtime.Runs.SetItem(run.PartyId,run),History=history,NextCursor=checked(runtime.NextCursor+1)};
    }
    private static LocalPlayerIdentity? RuntimePartyLeader(LocalSharedRaid raid,LocalRaidSharedRuntime runtime,LocalSharedRaidParty party)
        =>raid is {RaidType:3,Mode:LocalRaidMode.Normal}?party.Leader:raid.Members.FirstOrDefault(member=>!runtime.RetiredBindings.Contains(member.Identity)
            &&!runtime.DisconnectedMembers.ContainsKey(member.Identity.Account)
            &&party.Members.Any(row=>row.Identity==member.Identity))?.Identity;
    private static LocalRaidSharedRun SurvivingRunLeader(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
    {
        LocalRaidSharedRunMember? leader=null;
        if(runtime.Reservation.Raid is {RaidType:3,Mode:LocalRaidMode.Normal})
            leader=run.Members.FirstOrDefault(row=>row.Life!=LocalRaidSharedMemberLife.Exited);
        else foreach(var rosterMember in runtime.Reservation.Raid.Members)
        {
            leader=run.Members.FirstOrDefault(row=>row.Identity.Uid==rosterMember.Identity.Uid
                &&row.Life!=LocalRaidSharedMemberLife.Exited);
            if(leader is not null)break;
        }
        var phase=!run.Entered?run.Phase:leader is null?LocalDungeonPhase.Idle
            :run.Members.All(member=>member.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead or LocalRaidSharedMemberLife.Exited)
                ?LocalDungeonPhase.Ready:LocalDungeonPhase.Loading;
        return run with {Leader=leader?.Identity??run.Leader,Phase=phase};
    }
}

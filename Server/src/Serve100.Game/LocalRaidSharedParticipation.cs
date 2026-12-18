using System.Collections.Immutable;

namespace Serve100.Game;

// This key is a once-per-run reward-qualification credit. Basis distinguishes a
// real dungeon clear from the explicitly named shared-final contribution policy.
public readonly record struct LocalRaidSharedClearKey(long PhaseGeneration,Guid RunId);
public readonly record struct LocalRaidSharedDeathKey(Guid RunId,ushort Uid);
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LocalRaidSharedClearBasis>))]
public enum LocalRaidSharedClearBasis {ActualRunClear,SourceKickClear,SourceQualifiedSirocoTerminal,SharedSirocoFinalParticipationV1}
public sealed record LocalRaidSharedClearEvidence(LocalRaidSharedRunFence Fence,byte StageIndex,uint Dungeon,
    string DungeonSourceHash,ushort ActorFirst,int ActorHighWater,ImmutableArray<ushort> DeadActors,
    ImmutableArray<ushort> Participants,ushort? ReportingUid,LocalRaidSharedDeathReport? NativeDeathReport,
    ImmutableArray<LocalRaidSharedKickEffect> SourceClearProof,long AtTick,long RuntimeVersion)
{
    public LocalRaidSharedClearBasis Basis {get;init;}=LocalRaidSharedClearBasis.ActualRunClear;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRaidSharedSirocoTerminalWitness? SharedTerminalWitness {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRaidSharedSirocoFinalParticipationProof? SharedTerminalSuccess {get;init;}
}
public sealed record LocalRaidSharedParticipation(
    ImmutableHashSet<LocalRaidSharedClearKey> ClearedRuns,
    ImmutableDictionary<byte,ImmutableDictionary<ushort,uint>> PhaseClears,
    ImmutableDictionary<ushort,uint> DeathCounts,
    ImmutableDictionary<LocalRaidSharedDeathKey,uint> DeathCycles)
{
    public ImmutableDictionary<LocalRaidSharedClearKey,LocalRaidSharedClearEvidence> ClearEvidence {get;init;}
        =ImmutableDictionary<LocalRaidSharedClearKey,LocalRaidSharedClearEvidence>.Empty;
    public static LocalRaidSharedParticipation Empty {get;}=new([],[],[],[]);
    public uint Clears(ushort uid,byte stage,bool cumulative)=>cumulative
        ?checked((uint)PhaseClears.Where(p=>p.Key<=stage).Sum(p=>(long)p.Value.GetValueOrDefault(uid)))
        :PhaseClears.GetValueOrDefault(stage)?.GetValueOrDefault(uid)??0;
}

public sealed partial class LocalRaidRecruiting
{
    // Called on the same central owner before the immutable runtime publication.
    // Counters retain compact run/cycle facts independently of bounded delivery history.
    private static LocalRaidSharedRuntime CountParticipation(LocalRaidSharedRuntime before,LocalRaidSharedRuntime after,
        LocalRaidSharedRun? proposed,ImmutableArray<LocalRaidSharedSourceEffect> effects,
        LocalRaidSharedDeathReport? nativeDeathReport,ushort? reportingUid,long atTick,bool requireNativeEvidence)
    {
        var count=before.Participation;
        var original=before.Runs.Values.ToDictionary(run=>run.RunId);
        var candidates=after.Runs.Values.ToDictionary(run=>run.RunId);
        var clearCandidates=proposed is null?candidates.Values.AsEnumerable():candidates.Values.Append(proposed);
        var cleared=clearCandidates.Where(run=>run.Cleared&&original.TryGetValue(run.RunId,out var old)&&!old.Cleared)
            .Select(run=>run.RunId).ToHashSet();
        var sharedFinal=SharedSirocoFinalCredits(before,after,proposed,effects,nativeDeathReport,reportingUid);
        foreach(Guid runId in sharedFinal.Keys)cleared.Add(runId);
        foreach(var kick in effects.OfType<LocalRaidSharedKickEffect>().Where(kick=>kick.Policy==StageKickPolicy.Clear))
            foreach(var fence in kick.Targets)
            {
                if(fence.RaidId!=before.RaidId||fence.RuntimeGeneration!=before.Generation
                    ||fence.PhaseGeneration!=before.Stage.Scope.PhaseGeneration||!original.TryGetValue(fence.RunId,out var run)
                    ||run.PartyId!=fence.PartyId||run.RoomGeneration!=fence.RoomGeneration)
                    throw new InvalidDataException("Source clear count has a stale actual run fence");
                cleared.Add(run.RunId);
            }
        foreach(Guid runId in cleared)
        {
            var key=new LocalRaidSharedClearKey(before.Stage.Scope.PhaseGeneration,runId);
            if(count.ClearedRuns.Contains(key))continue;
            if(count.ClearedRuns.Count>=8192)throw new InvalidDataException("Raid participation counter capacity exhausted");
            // Capture participation before source KICK/phase transition makes every member Exited.
            var run=original[runId];byte stage=before.Stage.Scope.StageIndex;
            var participants=run.Members.Where(m=>m.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead)
                .Select(member=>member.Identity.Uid).ToImmutableArray();
            var sourceProof=effects.OfType<LocalRaidSharedKickEffect>().Where(kick=>kick.Policy==StageKickPolicy.Clear
                &&kick.Targets.Any(target=>target.RunId==runId)).ToImmutableArray();
            var shared=sharedFinal.GetValueOrDefault(runId);
            var report=shared is null&&proposed?.RunId==runId?nativeDeathReport:null;
            bool dummyBossProof=proposed is {} propRun&&propRun.RunId==runId&&IsDummyBossAutoClearProof(before,propRun);
            if(requireNativeEvidence&&sourceProof.IsEmpty&&report is null&&shared is null&&!dummyBossProof)
                throw new InvalidDataException("Production clear counter requires exact C39 or typed source CLEAR proof");
            var completed=proposed is {} actual&&actual.RunId==runId?actual:candidates.GetValueOrDefault(runId)??run;
            var fence=new LocalRaidSharedRunFence(before.RaidId,before.Generation,before.Stage.Scope.PhaseGeneration,run.PartyId,
                run.RunId,run.RoomGeneration,before.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
            var evidence=new LocalRaidSharedClearEvidence(fence,stage,run.Prepared.Dungeon,run.Prepared.SourceHash,run.ActorFirst,
                run.ActorHighWater,completed.DeadActors.Order().ToImmutableArray(),participants,report is null?null:reportingUid,
                report,sourceProof,atTick,checked(before.Version+1))
            {
                Basis=shared is not null?LocalRaidSharedClearBasis.SharedSirocoFinalParticipationV1
                    :proposed?.RunId==runId&&proposed.SourceQualifiedTerminal is not null?LocalRaidSharedClearBasis.SourceQualifiedSirocoTerminal
                    :!sourceProof.IsEmpty?LocalRaidSharedClearBasis.SourceKickClear:LocalRaidSharedClearBasis.ActualRunClear,
                SharedTerminalWitness=shared is not null?proposed!.SourceQualifiedTerminal
                    :proposed?.RunId==runId?proposed.SourceQualifiedTerminal:null,
                SharedTerminalSuccess=shared
            };
            var perPhase=count.PhaseClears.GetValueOrDefault(stage)??ImmutableDictionary<ushort,uint>.Empty;
            foreach(var member in run.Members.Where(m=>m.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead))
                perPhase=perPhase.SetItem(member.Identity.Uid,checked(perPhase.GetValueOrDefault(member.Identity.Uid)+1));
            count=count with {ClearedRuns=count.ClearedRuns.Add(key),PhaseClears=count.PhaseClears.SetItem(stage,perPhase),
                ClearEvidence=count.ClearEvidence.Add(key,evidence)};
        }
        foreach(var run in candidates.Values)
            foreach(var member in run.Members.Where(m=>m.DeathCycle>0))
            {
                var key=new LocalRaidSharedDeathKey(run.RunId,member.Identity.Uid);
                uint prior=count.DeathCycles.GetValueOrDefault(key);
                if(member.DeathCycle<prior)throw new InvalidDataException("Actual death cycle moved backwards");
                if(member.DeathCycle==prior)continue;
                count=count with {DeathCounts=count.DeathCounts.SetItem(member.Identity.Uid,
                    checked(count.DeathCounts.GetValueOrDefault(member.Identity.Uid)+member.DeathCycle-prior)),
                    DeathCycles=count.DeathCycles.SetItem(key,member.DeathCycle)};
            }
        return after with {Participation=count};
    }
    private static bool IsDummyBossAutoClearProof(LocalRaidSharedRuntime before,LocalRaidSharedRun run)
    {
        if(before.Stage.Scope.RaidType!=0||!run.Cleared)return false;
        var layout=run.Prepared.Layout;
        if(run.Room.X!=layout.BossX||run.Room.Y!=layout.BossY)return false;
        if(!run.Room.Monsters.Any(m=>m.Type==3&&m.Dummy)||run.Room.Monsters.Any(m=>!m.Dummy))return false;
        int offset=0,killedBlockers=0;
        foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(layout)))
        {
            if(room!=run.Room)
            {
                var blockers=room.Monsters.Select((m,idx)=>(Monster:m,Actor:checked((ushort)(run.ActorFirst+offset+idx))))
                    .Where(row=>row.Monster.BlocksRoom).ToArray();
                if(blockers.Length>0)
                {
                    if(!run.Visited.Contains((room.X,room.Y))||blockers.Any(b=>!run.DeadActors.Contains(b.Actor)))
                        return false;
                    killedBlockers+=blockers.Length;
                }
            }
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        return killedBlockers>0;
    }
    private static bool ValidParticipation(LocalRaidSharedRuntime? before,LocalRaidSharedRuntime after)
    {
        var count=after.Participation;
        var roster=after.Reservation.Raid.Members.Select(m=>m.Identity.Uid).ToHashSet();
        if(count.ClearedRuns.Count>8192||!count.ClearedRuns.SetEquals(count.ClearEvidence.Keys)
            ||count.ClearEvidence.Values.Any(evidence=>!ValidSirocoFinalEvidence(before,after,evidence))
            ||count.ClearEvidence.Any(pair=>pair.Key.RunId!=pair.Value.Fence.RunId||pair.Key.PhaseGeneration!=pair.Value.Fence.PhaseGeneration
                ||pair.Value.Fence.RaidId!=after.RaidId||pair.Value.Fence.RuntimeGeneration!=after.Generation
                ||pair.Value.Fence.SourceIdentity!=after.Stage.Scope.SourceIdentity||pair.Value.RuntimeVersion>after.Version
                ||pair.Value.Participants.Distinct().Count()!=pair.Value.Participants.Length||pair.Value.Participants.Any(uid=>!roster.Contains(uid))
                ||pair.Value.ActorFirst<402||pair.Value.ActorHighWater<=pair.Value.ActorFirst
                ||pair.Value.DeadActors.Any(actor=>actor<pair.Value.ActorFirst||actor>=pair.Value.ActorHighWater))
            ||count.PhaseClears.Any(p=>!after.Reservation.Program.Stages.Any(s=>s.WireIndex==p.Key)
            ||p.Value.Any(m=>!roster.Contains(m.Key)||m.Value==0))||count.DeathCounts.Any(p=>!roster.Contains(p.Key))
            ||count.DeathCycles.Any(p=>!roster.Contains(p.Key.Uid)||p.Key.RunId==Guid.Empty||p.Value==0))return false;
        var expectedClears=ImmutableDictionary<byte,ImmutableDictionary<ushort,uint>>.Empty;
        foreach(var evidence in count.ClearEvidence.Values)
        {
            var phase=expectedClears.GetValueOrDefault(evidence.StageIndex)??ImmutableDictionary<ushort,uint>.Empty;
            foreach(ushort uid in evidence.Participants)phase=phase.SetItem(uid,checked(phase.GetValueOrDefault(uid)+1));
            expectedClears=expectedClears.SetItem(evidence.StageIndex,phase);
        }
        if(expectedClears.Count!=count.PhaseClears.Count||expectedClears.Any(p=>!count.PhaseClears.TryGetValue(p.Key,out var actual)
            ||actual.Count!=p.Value.Count||p.Value.Any(member=>actual.GetValueOrDefault(member.Key)!=member.Value)))return false;
        var expectedDeaths=count.DeathCycles.GroupBy(pair=>pair.Key.Uid).ToDictionary(group=>group.Key,
            group=>checked((uint)group.Sum(pair=>(long)pair.Value)));
        if(expectedDeaths.Count!=count.DeathCounts.Count||expectedDeaths.Any(pair=>count.DeathCounts.GetValueOrDefault(pair.Key)!=pair.Value))return false;
        if(before is null)return count.ClearedRuns.IsEmpty&&count.PhaseClears.IsEmpty&&count.DeathCounts.IsEmpty&&count.DeathCycles.IsEmpty;
        return before.Participation.ClearedRuns.IsSubsetOf(count.ClearedRuns)
            &&before.Participation.ClearEvidence.All(pair=>ReferenceEquals(pair.Value,count.ClearEvidence.GetValueOrDefault(pair.Key)))
            &&before.Participation.PhaseClears.All(p=>p.Value.All(m=>(count.PhaseClears.GetValueOrDefault(p.Key)?.GetValueOrDefault(m.Key)??0)>=m.Value))
            &&before.Participation.DeathCounts.All(p=>count.DeathCounts.GetValueOrDefault(p.Key)>=p.Value)
            &&before.Participation.DeathCycles.All(p=>count.DeathCycles.GetValueOrDefault(p.Key)>=p.Value);
    }
}

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOculusRitualReduction(ushort Actor,uint Monster,string DeathKey,int Percent,long AtTimestamp);
public sealed record LocalOculusRitualState(long StartedAt,long Frequency,int LimitSeconds,
    ImmutableArray<LocalOculusRitualReduction> Reductions);
public sealed record LocalOculusRitualProof(string Policy,Guid RunId,ushort Mode,uint Dungeon,string ResourceHash,
    long StartedAt,long ObservedAt,long Frequency,int LimitSeconds,ImmutableArray<LocalOculusRitualReduction> Reductions,
    long RemainingMilliseconds)
{
    public bool Expired=>RemainingMilliseconds==0;
}

/// <summary>Server monotonic ritual clock. Only jointly committed named-monster
/// deaths can rewind it; early reductions clamp at the full available duration.</summary>
public static class LocalOculusRitualRules
{
    public const string Policy="OculusCommittedRitualClock/v1";
    public static LocalOculusRitualState Start(LocalOculusModeDefinition mode,long timestamp,long frequency)
    {
        var state=new LocalOculusRitualState(timestamp,frequency,mode.Rules.PlayTimeSeconds,[]);
        _=Remaining(state,timestamp);return state;
    }

    public static long Remaining(LocalOculusRitualState state,long observed)
    {
        if(state.StartedAt<0||state.Frequency<=0||state.LimitSeconds is <1 or >86400
            ||observed<state.StartedAt||state.Reductions.IsDefault||state.Reductions.Length>128)
            throw new InvalidDataException("Oculus ritual clock lacks its bounded monotonic source");
        decimal full=(decimal)state.Frequency*state.LimitSeconds,remaining=full;
        long previous=state.StartedAt;var actors=new HashSet<ushort>();var deaths=new HashSet<string>(StringComparer.Ordinal);
        foreach(var reduction in state.Reductions)
        {
            if(reduction is null||reduction.Actor<402||reduction.Monster==0||reduction.Percent is <1 or >100
                ||string.IsNullOrWhiteSpace(reduction.DeathKey)||reduction.DeathKey.Length>256
                ||reduction.AtTimestamp<previous||reduction.AtTimestamp>observed
                ||!actors.Add(reduction.Actor)||!deaths.Add(reduction.DeathKey))
                throw new InvalidDataException("Oculus ritual reduction has an invalid or repeated death source");
            remaining-=(decimal)reduction.AtTimestamp-previous;
            if(remaining<=0)throw new InvalidDataException("A late death cannot reverse an expired Oculus ritual");
            remaining=Math.Min(full,remaining+full*reduction.Percent/100);
            previous=reduction.AtTimestamp;
        }
        remaining=Math.Max(0,remaining-((decimal)observed-previous));
        return checked((long)decimal.Ceiling(remaining*1000/state.Frequency));
    }

    public static byte Progress(LocalOculusRitualState state,long observed)
    {
        long remaining=Remaining(state,observed),full=checked(state.LimitSeconds*1000L);
        return checked((byte)((full-remaining)*100/full));
    }

    public static LocalOculusRitualProof Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run,long observedTimestamp,long frequency,bool completed=false)
    {
        if(!assets.Current(account)||party.Owner!=account.OwnerGuid||party.Epoch!=account.Epoch
            ||party.CharacterId!=account.Selected?.Id||party.PartyId!=run.RunId||party.Mode!=mode.Mode
            ||party.SourceHash!=mode.SourceHash||!run.Current(account)
            ||run.DungeonCleared&&!completed||completed&&(!run.DungeonCleared||party.Phase!=LocalOculusPhase.Cleared
                ||observedTimestamp!=party.ClearedAtTimestamp)||party.Ritual is not {} state||state.StartedAt!=run.StartedAtTimestamp
            ||state.Frequency!=frequency||state.LimitSeconds!=mode.Rules.PlayTimeSeconds)
            throw new InvalidDataException("Oculus ritual proof lacks its current unchanged admitted run");
        LocalOculusSceneRules.Validate(account,assets,party,mode,run);
        foreach(var reduction in state.Reductions)
        {
            var source=mode.Rules.KillTimeoverBonuses.SingleOrDefault(row=>row.Id==reduction.Monster);
            if(source==default||source.RawValue!=reduction.Percent)
                throw new InvalidDataException("Oculus ritual reduction differs from the prepared named-monster bonus");
            var sources=LocalOculusSceneRules.Sources(party,run).Where(scene=>scene.DeadActors.Contains(reduction.Actor)).ToArray();
            if(sources.Length!=1)throw new InvalidDataException("Oculus ritual reduction lacks one retained scene lifetime");
            var sourceRun=sources[0];var room=Room(sourceRun,reduction.Actor,out var monster);
            if(monster.Code!=reduction.Monster||reduction.DeathKey!=LocalDungeonCombatRules.DeathKey(sourceRun,room,reduction.Actor))
                throw new InvalidDataException("Oculus ritual reduction differs from its frozen generated monster");
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,sourceRun,room,reduction.Actor);
        }
        var proof=new LocalOculusRitualProof(Policy,run.RunId,mode.Mode,mode.Dungeon.Id,mode.SourceHash,
            state.StartedAt,observedTimestamp,frequency,state.LimitSeconds,state.Reductions,Remaining(state,observedTimestamp));
        ValidateProof(proof);return proof;
    }

    public static void ValidateProof(LocalOculusRitualProof proof)
    {
        uint dungeon=proof.Mode switch {0=>LocalOculusRewardRules.Normal,2=>LocalOculusRewardRules.Guide,6=>LocalOculusRewardRules.Single,_=>0};
        if(proof.Policy!=Policy||proof.RunId==Guid.Empty||dungeon==0||proof.Dungeon!=dungeon
            ||proof.ResourceHash is not {Length:64}||proof.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||proof.RemainingMilliseconds!=Remaining(new(proof.StartedAt,proof.Frequency,proof.LimitSeconds,proof.Reductions),proof.ObservedAt))
            throw new InvalidDataException("Oculus ritual proof differs from its exact monotonic clock facts");
    }

    public static LocalOculusState? CommittedDeath(LocalOculusState party,LocalOculusModeDefinition mode,
        LocalDungeonCombatOutcome outcome,long observedTimestamp,long frequency)
    {
        if(outcome.Result!=LocalDungeonCombatStatus.Accepted||!outcome.Apply||outcome.Assets is null)return null;
        if(outcome.Run.DungeonCleared)return party with {Phase=LocalOculusPhase.Cleared,ClearedAtTimestamp=observedTimestamp};
        if(outcome.PassiveObjectCode is not null)return null;
        var room=Room(outcome.Run,outcome.Actor,out var monster);
        var bonus=mode.Rules.KillTimeoverBonuses.SingleOrDefault(row=>row.Id==monster.Code);
        if(bonus==default)return null;
        _=LocalDungeonCombatRules.ReadCommittedDeath(outcome.Account,outcome.Assets,outcome.Run,room,outcome.Actor);
        var state=party.Ritual??throw new InvalidDataException("Oculus admitted ritual clock is absent");
        if(state.Frequency!=frequency||Remaining(state,observedTimestamp)==0)
            throw new InvalidDataException("An expired Oculus ritual cannot receive a new reduction");
        var next=state with {Reductions=state.Reductions.Add(new(outcome.Actor,monster.Code,
            LocalDungeonCombatRules.DeathKey(outcome.Run,room,outcome.Actor),bonus.RawValue,observedTimestamp))};
        _=Remaining(next,observedTimestamp);return party with {Ritual=next};
    }

    private static LocalDungeonRoom Room(LocalDungeonState run,ushort actor,out LocalDungeonMonster monster)
    {
        foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition!))
        {
            int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
            if(index>=0&&index<room.Monsters.Length){monster=room.Monsters[index];return room;}
        }
        throw new InvalidDataException("Oculus ritual death actor is outside the admitted frozen spawns");
    }
}

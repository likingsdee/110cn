using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalExilePhase { Armed,Running,Cleared,Failed,Closed }
public sealed record LocalExileStartCommand : SessionCommand;
public sealed record LocalExileFailCommand : SessionCommand;
public sealed record LocalExileClockCommand(Guid Challenge) : SessionCommand;
public sealed record LocalExileRunIdentity(Guid Challenge,ushort Mode,Guid PartyGeneration,string SourceHash,
    Guid RunId,uint Dungeon,string DungeonHash,ImmutableArray<ushort> MemberCharacters)
{
    public bool Matches(LocalDungeonState run)=>Challenge!=Guid.Empty&&PartyGeneration!=Guid.Empty&&Mode is 0 or 2 or 6
        &&run.Gate==-72&&run.RunId==RunId&&RunId!=Guid.Empty&&run.SharedPartyGeneration==PartyGeneration
        &&run.Definition is {} definition&&definition.Id==Dungeon&&definition.ResourceHash==DungeonHash
        &&SourceHash.Length==64&&DungeonHash.Length==64&&!MemberCharacters.IsDefaultOrEmpty
        &&MemberCharacters.Length is >=1 and <=4&&MemberCharacters.Distinct().Count()==MemberCharacters.Length
        &&MemberCharacters.Contains(run.CharacterId)&&run.PartyMemberCount==MemberCharacters.Length;
}
public static class LocalExileCombatRules
{
    public static bool PeerCombat(LocalDungeonState run,LocalDungeonDeathCommand report,LocalCharacter character)
        =>report.ReportedOwnerKey!=character.Id&&SharedOwner(run,report);
    public static bool SharedOwner(LocalDungeonState run,LocalDungeonDeathCommand report)
        =>run.ExileEntry is {} source&&source.Matches(run)&&report.ReportedOwnerKey is >0 and <ushort.MaxValue
            &&source.MemberCharacters.Contains(report.ReportedOwnerKey)&&LocalDungeonCombatRules.BodyMatches(report);
}
public sealed record LocalExileState(Guid Challenge,ushort Mode,LocalExilePhase Phase,LocalPartyRoster Roster,
    LocalDungeonState Run,ImmutableHashSet<uint> ClearedDungeons,ImmutableDictionary<uint,LocalDungeonState> Runs,
    long StartedAtTimestamp,string SourceHash)
{
    public ImmutableHashSet<Guid> Loaded {get;init;}=ImmutableHashSet<Guid>.Empty;
    public long RoomGeneration {get;init;}
    public long LoadingStartedAtTimestamp {get;init;}
    public long DungeonStartedAtTimestamp {get;init;}
    public bool Admitted {get;init;}
    public Guid LastRunId {get;init;}
    public int ActiveBuffRate {get;init;}
    public int PassiveBuffRate {get;init;}
    public int CoinsUsed {get;init;}
    public ImmutableDictionary<ushort,LocalBlackExileRewardPlan> PendingRewards {get;init;}=ImmutableDictionary<ushort,LocalBlackExileRewardPlan>.Empty;
    public ImmutableDictionary<ushort,string> RewardClearProofs {get;init;}=ImmutableDictionary<ushort,string>.Empty;
    public DateTimeOffset RewardPlannedAt {get;init;}
    public bool RewardsClaimed {get;init;}
}
internal sealed record LocalExileWorldState(ImmutableDictionary<Guid,LocalExileState> Challenges) : IModuleState
{
    public static LocalExileWorldState Empty {get;}=new(ImmutableDictionary<Guid,LocalExileState>.Empty);
}
public sealed record LocalExileMemberProjection(LocalPartyIdentity Identity,IModuleOutcome Outcome)
{public LocalRevivalOutcome? Followup {get;init;}}
internal sealed record LocalExileFollowupPublication(IModuleOutcome Event,IModuleOutcome Followup) : IModuleOutcome
{
    public string Status=>Event.Status;
    public ImmutableArray<IModuleState> StateChanges=>Event.StateChanges.Concat(Followup.StateChanges).GroupBy(s=>s.GetType()).Select(g=>g.Last()).ToImmutableArray();
}
public sealed record LocalExileResult(bool Accepted,string Status,string? Reason,LocalPartyRoster? Roster,
    LocalExileState? State,ImmutableArray<LocalExileMemberProjection> Members,bool LoadingReleased=false);
internal sealed record LocalExilePublication(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
{public string Status=>"ExilePublished";}
public sealed record LocalExileMemberOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,LocalChannelState? Channel=null,LocalDungeonActorSpace? ActorSpace=null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            ImmutableArray<IModuleState> changes=[Account,Run];
            if(Assets is not null)changes=changes.Add(Assets);if(Channel is not null)changes=changes.Add(Channel);
            if(ActorSpace is not null)changes=changes.Add(ActorSpace);return changes;
        }
    }
}
public static class LocalExileProgressionRules
{
    public const string Policy="LocalExileResourceOrderRolesNativeGate/v2";
    // Native gate: role0 kind0 opens kind1, and kind1 opens kind2. Resource
    // order assigns role0/1/2 locally until the commercial shuffle is known.
    public static ImmutableArray<uint> Available(LocalExileModeDefinition mode,ImmutableHashSet<uint> cleared)
    {
        if(cleared.Any(id=>mode.GetDungeon(id) is null))throw new InvalidDataException("Exile clear set contains an unrelated dungeon");
        if(cleared.Contains(mode.FinalDungeon.Dungeon.Id))return [];
        uint role0=mode.Dungeons.First(row=>row.Kind==0).Dungeon.Id;
        uint key=mode.Dungeons.Single(row=>row.Kind==1).Dungeon.Id;
        return mode.Dungeons.Where(row=>!cleared.Contains(row.Dungeon.Id)&&(row.Kind==0
            ||row.Kind==1&&cleared.Contains(role0)||row.Kind==2&&cleared.Contains(key))).Select(row=>row.Dungeon.Id).ToImmutableArray();
    }
}
public static class LocalExileRecoveryRules
{
    public static LocalCharacter Character(LocalCharacter character)=>character with {State=0,Gameplay=character.Gameplay with
    {Progression=character.Gameplay.Progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))}}};
}

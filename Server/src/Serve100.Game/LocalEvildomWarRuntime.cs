using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEvildomWarSceneScope(Guid ChallengeId,Guid SceneRunId,long RoomGeneration);

public enum LocalEvildomWarPhase {Countdown,Running}
public sealed record LocalEvildomWarStartCommand : SessionCommand;
public sealed record LocalEvildomWarFailCommand : SessionCommand;
public sealed record LocalEvildomWarClockCommand(Guid ChallengeId) : SessionCommand;
public sealed record LocalEvildomWarRetreatCommand(Guid SceneRunId=default) : SessionCommand;

/// <summary>The existing party world owns this challenge. Player states are projections.</summary>
public sealed record LocalEvildomWarRuntime(LocalPartyRoster Roster,LocalEvildomWarModeDefinition Mode,
    Guid ChallengeId,uint Seed,LocalEvildomWarPhase Phase,long CountdownStarted,LocalEvildomWarProgress? Progress,
    LocalDungeonState Run,ImmutableHashSet<Guid> Loaded,long RoomGeneration,long LoadingStarted)
{
    public bool RewardsReleased {get;init;}
    // Only the most recently committed clear, at most four actual projections.
    // Cleared on challenge retirement; it grants no independent death fact.
    public ImmutableDictionary<Guid,LocalDungeonState> LastClearedRuns {get;init;}=ImmutableDictionary<Guid,LocalDungeonState>.Empty;
}

public sealed record LocalEvildomWarMemberState(Guid ChallengeId,Guid PartyGeneration,Guid Owner,long Epoch,
    ushort CharacterId,long SelectionGeneration) : IModuleState
{
    public static LocalEvildomWarMemberState Empty {get;}=new(Guid.Empty,Guid.Empty,Guid.Empty,0,0,0);
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>ChallengeId!=Guid.Empty&&PartyGeneration!=Guid.Empty
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&account.Phase==LocalEntryPhase.Selected
        &&channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:54}&&channel.SelectionGeneration==SelectionGeneration;
}

public sealed record LocalEvildomWarRunProof(Guid ChallengeId,Guid PartyGeneration,Guid Owner,long Epoch,
    ushort CharacterId,long SelectionGeneration,Guid SceneRunId,ushort Mode,string ResourceHash)
{
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>ChallengeId!=Guid.Empty&&PartyGeneration!=Guid.Empty
        &&Owner==account.OwnerGuid&&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&SelectionGeneration>0
        &&account.Phase==LocalEntryPhase.Selected&&PartyGeneration==run.SharedPartyGeneration&&SceneRunId==run.RunId
        &&Mode is 0 or 1 or 2 or 4 or 6&&ResourceHash is {Length:64}&&ResourceHash.All(Uri.IsHexDigit)
        &&(run.Phase==LocalDungeonPhase.Selecting?SceneRunId==Guid.Empty&&run.Definition is null:
            SceneRunId!=Guid.Empty&&run.Definition is not null&&run.Definition.ResourceHash==ResourceHash);
}

public sealed record LocalEvildomWarOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,LocalEvildomWarMemberState MemberState,bool Apply=true) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]:Assets is null?[Run,MemberState]:[Account,Assets,Run,MemberState];
}
public sealed record LocalEvildomWarSceneClearOutcome(LocalDungeonCombatOutcome Combat,
    LocalEvildomWarMemberState MemberState,bool ReturnToLobby) : IModuleOutcome
{
    public string Status=>"SceneCleared";
    public ImmutableArray<IModuleState> StateChanges=>Combat.Assets is null?throw new InvalidDataException("Scene clear lacks committed assets"):
        [Combat.Account,Combat.Assets,ReturnToLobby?LocalDungeonState.Empty:Combat.Run,MemberState];
}
public sealed record LocalEvildomWarConfirmationOutcome(ushort Actor) : IModuleOutcome
{public string Status=>"ObjectConfirmed";public ImmutableArray<IModuleState> StateChanges=>[];}
public sealed record LocalEvildomWarResult(bool Accepted,string Status,string? Reason,LocalPartyRoster? Roster,
    ImmutableArray<LocalPartyDungeonMemberProjection> Members,LocalEvildomWarRuntime? Runtime=null,bool LoadingReleased=false);

internal sealed record LocalEvildomWarWorldState(ImmutableDictionary<Guid,LocalEvildomWarRuntime> Challenges) : IModuleState
{
    public static LocalEvildomWarWorldState Empty {get;}=new(ImmutableDictionary<Guid,LocalEvildomWarRuntime>.Empty);
}
internal sealed record LocalEvildomWarPublication(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
{public string Status=>"EvildomWarPublished";}

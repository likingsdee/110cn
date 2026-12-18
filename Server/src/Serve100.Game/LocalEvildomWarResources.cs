using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalEvildomWarCatalog
{
    ImmutableArray<LocalEvildomWarModeDefinition> Modes {get;}
    LocalEvildomWarModeDefinition? Get(ushort mode);
    LocalEvildomWarRules Rules {get;}
}

public readonly record struct LocalEvildomWarAreaPosition(byte Town,byte Area,ushort X,ushort Y);

/// <summary>Ordered source fields, including unknown columns and nested reward containers.</summary>
public sealed record LocalEvildomWarRawSection(string Name,ImmutableArray<int> Values,
    ImmutableArray<LocalEvildomWarRawSection> Sections);

/// <summary>Each five-column item row is retained verbatim; column meanings are not inferred.</summary>
public sealed record LocalEvildomWarRewardGroup(int Id,ImmutableArray<ImmutableArray<int>> Items);

public sealed record LocalEvildomWarRules
{
    public bool UnlimitedChallenges {get;init;}
    public required int LimitTimeSeconds {get;init;}
    public required ushort NeedFatigue {get;init;}
    public required int DailyEntryLimit {get;init;}
    public required int WeeklyEntryLimit {get;init;}
    public required int MovieTime {get;init;}
    public required int DisconnectWaitTime {get;init;}
    public required uint DisconnectRetryItemId {get;init;}
    public required uint IncountDungeonId {get;init;}
    public required LocalEvildomWarAreaPosition RecruitingArea {get;init;}
    public required LocalEvildomWarAreaPosition WaitingArea {get;init;}
    public required int SwordDungeonBuffRate {get;init;}
    public required int ShieldDungeonBuffRate {get;init;}
    public required int ChallengeSwordDungeonBuffRate {get;init;}
    public required int ChallengeShieldDungeonBuffRate {get;init;}
    public ImmutableArray<LocalEvildomWarRewardGroup> RewardGroups {get;init;}=[];
    public ImmutableArray<LocalEvildomWarRawSection> RawSections {get;init;}=[];
    public required string SourceText {get;init;}
    public required string SourceHash {get;init;}
}

public sealed record LocalEvildomWarMapPlacement(string Kind,byte X,byte Y,ImmutableArray<uint> MapIds);
/// <summary>A fully parsed candidate scene. Selection and layer transitions belong to the run owner.</summary>
public sealed record LocalEvildomWarMapVariant(string Kind,byte X,byte Y,LocalDungeonRoom Room,string SourceHash)
{
    public required string SourceText {get;init;}
}

public sealed record LocalEvildomWarDungeonDefinition(uint DungeonId,int RawFlag,LocalDungeonDefinition Dungeon)
{
    public int? HiddenRawValue {get;init;}
    public bool UsesRootMazeGrammar {get;init;}
    public int? DungeonSubtypeRaw {get;init;}
    public int? SourceCoinLimit {get;init;}
    public ImmutableArray<LocalEvildomWarRawSection> ClearConditionsRaw {get;init;}=[];
    public ImmutableArray<LocalEvildomWarMapPlacement> MapPlacements {get;init;}=[];
    public ImmutableArray<LocalEvildomWarMapVariant> MapVariants {get;init;}=[];
    public required string SourceText {get;init;}
    public required string SourceHash {get;init;}
}

public sealed record LocalEvildomWarModeDefinition(ushort Mode,byte MinimumLevel,byte MemberCount,
    ImmutableArray<LocalEvildomWarDungeonDefinition> Dungeons,LocalEvildomWarDungeonDefinition HiddenDungeon,
    LocalEvildomWarRules Rules,string SourceHash)
{
    public ImmutableArray<int> RewardGroupIds {get;init;}=[];
    public ImmutableArray<uint> RewardPreviewItemIds {get;init;}=[];
}

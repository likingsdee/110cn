using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalBlackPurgatoryCatalog
{
    ImmutableArray<LocalBlackPurgatoryModeDefinition> Modes {get;}
    LocalBlackPurgatoryModeDefinition? Get(ushort mode);
}
public readonly record struct LocalBlackPurgatoryGridPosition(byte X,byte Y);
public readonly record struct LocalBlackPurgatoryAreaPosition(byte Town,byte Area,ushort X,ushort Y);
public readonly record struct LocalBlackPurgatoryEventPosition(int X,int Y,int Z);
public sealed record LocalBlackPurgatoryEntryQuota(byte DailyLimit,byte WeeklyLimit,ImmutableArray<int> RawColumns,string SourceHash);
public sealed record LocalBlackPurgatoryWarpCondition(LocalBlackPurgatoryGridPosition Source,LocalBlackPurgatoryGridPosition Destination);
public sealed record LocalBlackPurgatoryMazeRules(
    ImmutableArray<int> BreakInRatesRaw,ImmutableArray<uint> BreakInMapIds,
    ImmutableArray<uint> DarkMonsterMapIds,ImmutableArray<uint> SelectApcMapIds,
    ImmutableArray<uint> FixedApcMapIds,ImmutableArray<uint> BreakInMonsterIds,string SourceHash);
public sealed record LocalBlackPurgatoryModeRules
{
    public bool UnlimitedChallenges {get;init;}
    public LocalBlackPurgatoryEntryQuota? EntryQuota {get;init;}
    public required ushort NeedFatigue {get;init;}
    public required int PlayTimeSeconds {get;init;}
    public required int WarningPlayTimeSeconds {get;init;}
    public required byte MinimumMembers {get;init;}
    public required LocalBlackPurgatoryAreaPosition RecruitingArea {get;init;}
    public required LocalBlackPurgatoryAreaPosition WaitingArea {get;init;}
    public required int MovieTime {get;init;}
    public required int EnterTime {get;init;}
    public required int DisconnectWaitTime {get;init;}
    public required uint DisconnectRetryItemId {get;init;}
    public required uint BossMonsterId {get;init;}
    public ImmutableArray<uint> DarkMonsterIds {get;init;}=[];
    public ImmutableArray<uint> FollowerMonsterIds {get;init;}=[];
    public ImmutableArray<uint> ChieftainMonsterIds {get;init;}=[];
    public ImmutableArray<uint> NamedMonsterIds {get;init;}=[];
    public required uint RescueTriggerMonsterId {get;init;}
    public required int SourceCoinLimit {get;init;}
    public ImmutableArray<int> SourcePathgateObjectsRaw {get;init;}=[];
    public required string SourceHash {get;init;}
}
public sealed record LocalBlackPurgatoryMazeDefinition(LocalDungeonDefinition Dungeon,
    ImmutableArray<LocalBlackPurgatoryGridPosition> StartMaps,
    ImmutableArray<LocalBlackPurgatoryWarpCondition> WarpConditions,uint ClearMapId,int ClearMapRawValue,
    ImmutableDictionary<uint,ImmutableArray<LocalBlackPurgatoryEventPosition>> EventPositions,
    LocalBlackPurgatoryMazeRules Rules,string SourceHash);
public sealed record LocalBlackPurgatoryModeDefinition(ushort Mode,uint DungeonId,LocalBlackPurgatoryModeRules Rules,
    ImmutableArray<LocalBlackPurgatoryMazeDefinition> Mazes)
{
    public LocalDungeonDefinition Dungeon=>Mazes[0].Dungeon;
    public string SourceHash=>Rules.SourceHash;
}

using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalExileCatalog
{
    ImmutableArray<LocalExileModeDefinition> Modes {get;}
    LocalExileModeDefinition? Get(ushort mode);
    LocalExileDungeonDefinition? FindDungeon(uint id);
}

public readonly record struct LocalExileAreaPosition(byte Town,byte Area,ushort X,ushort Y);

public sealed record LocalExileActiveBuffRules(string Symbol,int MaximumGauge,int MaximumCount,int StartGauge,
    int DecreaseDelayMilliseconds,int CooltimeMilliseconds,int EnableDeadConditionRaw,
    ImmutableArray<uint> PassiveObjectIds);

public sealed record LocalExileSharedRules
{
    public required uint LastBossMonsterId {get;init;}
    public required int MovieTimeSeconds {get;init;}
    public required int DisconnectWaitTimeSeconds {get;init;}
    public required uint DisconnectRetryItemId {get;init;}
    public required int ReturnToVillageTimeSeconds {get;init;}
    public required int SubDungeonActiveBuffRate {get;init;}
    public required int SubDungeonPassiveBuffRate {get;init;}
    public required LocalExileActiveBuffRules ActiveBuff {get;init;}
    // Exact decoded source is retained: unknown tags are not assigned gameplay semantics.
    public required string SourceText {get;init;}
    public required string SourceHash {get;init;}
}

public sealed record LocalExileModeRules
{
    public bool UnlimitedChallenges {get;init;}
    public required int PlayTimeSeconds {get;init;}
    public required ushort NeedFatigue {get;init;}
    public required int DailyEntryLimit {get;init;}
    public required int WeeklyEntryLimit {get;init;}
    public required int WeeklyBossRewardLimit {get;init;}
    public required byte MinimumMembers {get;init;}
    public required byte MinimumLevel {get;init;}
    public required uint EntryCountDungeonId {get;init;}
    public required LocalExileAreaPosition RecruitingArea {get;init;}
    public required LocalExileAreaPosition WaitingArea {get;init;}
    public ImmutableArray<uint> ExpectationRewardIds {get;init;}=[];
    public required string SourceHash {get;init;}
}

// Kind is the native list value: three kind0 entries, one kind1, one kind2.
// The catalog does not assign random symbols or authorize progression.
public sealed record LocalExileDungeonDefinition(byte Slot,byte Kind,LocalDungeonDefinition Dungeon)
{
    public required int SourceCoinLimit {get;init;}
    public required int TimeLimitSeconds {get;init;}
    public ImmutableArray<ImmutableArray<uint>> SourceDifficultyDropItems {get;init;}=[];
    public required string SourceHash {get;init;}
}

public sealed record LocalExileModeDefinition(ushort Mode,ImmutableArray<LocalExileDungeonDefinition> Dungeons,
    LocalExileModeRules Rules,LocalExileSharedRules SharedRules)
{
    public required string SourceHash {get;init;}
    public LocalExileDungeonDefinition? GetDungeon(uint id)=>Dungeons.SingleOrDefault(row=>row.Dungeon.Id==id);
    public LocalExileDungeonDefinition FinalDungeon=>Dungeons.Single(row=>row.Kind==2);
}

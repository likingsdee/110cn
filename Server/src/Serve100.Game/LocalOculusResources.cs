using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalOculusCatalog
{
    ImmutableArray<LocalOculusModeDefinition> Modes { get; }
    LocalOculusModeDefinition? Get(ushort mode);
}

public readonly record struct LocalOculusGridPosition(byte X,byte Y)
{
    public byte Floor=>X<10&&Y<6?(byte)(X/5+2*(Y/3))
        :throw new InvalidDataException("Oculus position leaves the native floor grid");
}
public readonly record struct LocalOculusAreaPosition(byte Town,byte Area,ushort X,ushort Y);
public readonly record struct LocalOculusResourceValue(uint Id,int RawValue);

/// <summary>A declared resource edge, not permission to perform a warp.</summary>
public sealed record LocalOculusWarpCondition(LocalOculusGridPosition Source,LocalOculusGridPosition Destination);

/// <summary>The eighteen source columns retain their order and unknown semantics.</summary>
public sealed record LocalOculusSpawnPlan(ImmutableArray<int> RawColumns,string SourceHash);

public sealed record LocalOculusModeRules
{
    public bool UnlimitedChallenges {get;init;}
    public required int PlayTimeSeconds { get; init; }
    public required ushort NeedFatigue { get; init; }
    public required int DailyEntryLimit { get; init; }
    public required int WeeklyEntryLimit { get; init; }
    public required int WeeklyBossRewardLimit { get; init; }
    public required byte MinimumMembers { get; init; }
    public required LocalOculusAreaPosition RecruitingArea { get; init; }
    public required LocalOculusAreaPosition WaitingArea { get; init; }
    public required uint ShopNpcId { get; init; }
    public required uint ShopOpenMonsterId { get; init; }
    public required uint BossMonsterId { get; init; }
    public required uint LuiseMonsterId { get; init; }
    public required uint RoseberyRonMonsterId { get; init; }
    public ImmutableArray<uint> SoryunMonsterIds { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> GrimSeekers { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> Imposters { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> Kaiju { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> MoveObjects { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> KillCoinLimitBonuses { get; init; }=[];
    public ImmutableArray<LocalOculusResourceValue> KillTimeoverBonuses { get; init; }=[];
    public required uint NayuPassiveObjectId { get; init; }
    public required int QuestClearCondition { get; init; }
}

public sealed record LocalOculusSharedRules
{
    public ImmutableArray<int> ImpostersBuffRaw { get; init; }=[];
    public ImmutableArray<int> AttackBonusDamageRateRaw { get; init; }=[];
    public ImmutableArray<int> ExtraAttackBonusDamageRateRaw { get; init; }=[];
    public required int DisconnectWaitTime { get; init; }
    public required uint DisconnectRetryItemId { get; init; }
    public required int MovieTime { get; init; }
    public required int EnterTime { get; init; }
    public required uint EffectPassiveObjectId { get; init; }
    public ImmutableArray<int> EffectSettingRaw { get; init; }=[];
    public required uint RepairMachineIndex { get; init; }
    public ImmutableArray<int> WarningPrayerRates { get; init; }=[];
    public required string SourceHash { get; init; }
}

public sealed record LocalOculusModeDefinition(ushort Mode,LocalDungeonDefinition Dungeon,
    LocalOculusModeRules Rules,LocalOculusSharedRules SharedRules)
{
    public bool UsesPublishedLayout { get; init; }
    public ImmutableHashSet<uint> EventSpawnMaps { get; init; }=ImmutableHashSet<uint>.Empty;
    public ImmutableArray<LocalOculusGridPosition> StartMaps { get; init; }=[];
    public ImmutableArray<LocalOculusWarpCondition> WarpConditions { get; init; }=[];
    public required uint ClearMapId { get; init; }
    public required int ClearMapRawValue { get; init; }
    public required string SpawnPlanKind { get; init; }
    public ImmutableArray<LocalOculusSpawnPlan> SpawnPlans { get; init; }=[];
    public required ushort SourceDungeonEntryFatigue { get; init; }
    public required int SourceCoinLimit { get; init; }
    public ImmutableArray<int> SourcePathgateObjectsRaw { get; init; }=[];
    public required string SourceHash { get; init; }
}

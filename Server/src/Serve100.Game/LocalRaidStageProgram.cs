using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalRaidStageCatalog
{
    bool TryGetOrdinary(byte raidType, out StageProgram program);
    bool TryGet(byte raidType,LocalRaidMode mode,out StageProgram program)
    {if(mode==LocalRaidMode.Normal)return TryGetOrdinary(raidType,out program);program=null!;return false;}
}

// No mutable run/party/player/timer state lives in this resource contract.
public sealed record StageProgram(
    byte RaidType,
    StageResourceIdentity Source,
    ImmutableDictionary<string, StageSymbol> Symbols,
    StageCommonConfiguration Common,
    StageSpecialConfiguration Special,
    ImmutableArray<StageDefinition> Stages,
    ImmutableHashSet<StageMechanic> RequiredMechanics)
{
    public LocalRaidMode Mode {get;init;}=LocalRaidMode.Normal;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalRaidEntryCost>? ModeEntryCosts {get;init;}
    public PredicateCombination PredicateCombination => PredicateCombination.OrderedAndInferred;
}
public enum PredicateCombination { OrderedAndInferred }
public sealed record StageResourceIdentity(string RulePath, string RuleEntrySha256, string RuleTextUtf8Sha256,
    string SymbolPath, string SymbolEntrySha256, string SymbolTextUtf8Sha256)
{
    public StageArchiveIdentity? Archive { get; init; }
}
public sealed record StageArchiveIdentity(string Sha256, long Bytes);
public sealed record StageSourceSpan(string ResourcePath, int StartLine, int EndLine, string NormalizedLfUtf8Sha256);
public readonly record struct StageSymbol(int Key, string Name);
public readonly record struct StageDungeonId(int Value);
public readonly record struct StageMapId(int Value);
// Native values verified by notice-research/r04-state-hp-sanity-report.md.
// Host still owns conversion to Protocol DTOs; Game does not reference Protocol.
public enum StageDungeonState { Open = 0, Closed = 1, Hidden = 2, Cleared = 3 }
public enum StageTimerFamily { Ordinary, Raid, Named }
public readonly record struct StageTimerKey(StageTimerFamily Family, int RawA, int RawB, string? Name = null);
public enum StageMechanic
{
    AuthoritativeDungeonEvents, AuthoritativeSymbolInputs, ScriptSymbolEffects,
    PreySlenikon, PreySpawn, PreyIsysDebuff, SirocoBossType, SirocoSharedHp,
    OzmaSanity, OzmaPatterns, OzmaSubtractMax, OzmaMapAdmission,
    AntonMechanics, LukeMechanics, FiendwarMechanics
}
public sealed record StageCommonConfiguration(int PhaseMax, ImmutableArray<int> PhaseTimeOverRaw,
    int? PhaseTotalTimeOverRaw, int PhaseBreakTimeRaw, int StartDelayTimeRaw,
    ImmutableArray<int> MovieEndTimeRaw, int? TotalMinimalDungeonClearCount,
    int RaidMemberMax, int? RaidPartyMax, int RaidStartMinimumMember,
    ImmutableArray<int> WaitingRoomRaw, int DisconnectedMemberWaitTimeRaw,
    ImmutableArray<StageRawRow> PreludeOpaque);
public sealed record StageSpecialConfiguration(StagePreyShipConfiguration? PreyShip,
    ImmutableArray<StageRawRow> PreyIsysDebuffRaw, ImmutableArray<StageSharedHpBinding> SharedHp,
    ImmutableArray<StageRawRow> OzmaSanityRaw, ImmutableArray<StageRawRow> OzmaCheckEnterDungeonRaw,
    ImmutableArray<StageRawRow> OzmaCheckMoveMapRaw)
{
    public StageAntonConfiguration? Anton { get; init; }
    public StageLukeConfiguration? Luke { get; init; }
    public StageFiendwarConfiguration? Fiendwar { get; init; }
    public LocalRaidEntryCost? RetryCost { get; init; }
}
public sealed record StageFiendwarConfiguration(
    ImmutableArray<int> DieImprisonTimeSeconds,
    ImmutableArray<(int Kind, int Weight)> EnemyCreateRates,
    ImmutableArray<(int Area, int X, int Y)> MerchantCreatePositions,
    ImmutableArray<(int From, int To, int Weight)> GuideInfo,
    int RadarBonusRate,
    int BatteryDebuffRate);
public sealed record StageAntonConfiguration(int ShieldChargeRateA, int ShieldChargeRateB,
    int HatcheryPoolSize, int HatcheryPickCount, ImmutableArray<StageDungeonId> HatcheryDungeons,
    StageDungeonId? ExceptCheatDungeon);
public sealed record StageLukeConfiguration(int SanctumTimerCount, int BirthDefaultCount, int ExtinctionDefaultCount,
    int SpreadDefaultCount, ImmutableArray<int> CardSetMapInfo, ImmutableArray<int> Phase1ObjDestroyThresholds,
    ImmutableArray<int> DungeonRandomMaxBuffCount);
public sealed record StagePreyShipConfiguration(int MaxHpRaw, ImmutableArray<int> HpDecreaseRaw,
    int DefenceFailRaw, int SingleDefenceFailRaw, int IsysFailRaw,
    ImmutableArray<int> ArmorLevelHpBoundaryRaw, ImmutableArray<StageRawRow> ChangeActionListRaw,
    StageSourceSpan Source);
public sealed record StageSharedHpBinding(StageDungeonId Dungeon, StageSymbol DamageSymbol,
    bool IncludedInOrdinaryScope, StageSourceSpan Source);
public sealed record StageDefinition(byte WireIndex, string Name, StageTitleImage TitleImageRaw,
    int? MinimalDungeonClearCount, ImmutableArray<StageDungeonDefinition> Dungeons,
    ImmutableArray<StageRawRow> RankDefinitionsOpaque, ImmutableArray<StageRawRow> RewardDefinitionsOpaque,
    ImmutableArray<StageRule> Rules, ImmutableArray<int> PurePredicateRuleOrdinals,
    ImmutableArray<int> ClearRuleOrdinals, ImmutableHashSet<StageMechanic> RequiredMechanics,
    StageSourceSpan Source)
{
    public bool RewardsAuthorizeGrant => false;
    public bool RankDefinitionsPresent { get; init; }
    public bool RewardDefinitionsPresent { get; init; }
    public int? CoinLimit { get; init; }
    public ImmutableArray<StageAreaDefinition> Areas { get; init; } = ImmutableArray<StageAreaDefinition>.Empty;
}
public sealed record StageAreaDefinition(int Index, int WorldMapIndex, int DungeonId, int? LimitTimeRaw,
    string InitialStateRaw, StageSymbol? StateSymbol, ImmutableArray<int> MoveAvailableAreas, int MemberMax,
    ImmutableArray<string> Flags, StageSourceSpan Source);
public sealed record StageTitleImage(string Path, int RawIndex);
public sealed record StageHpBinding(StageSymbol Symbol, int InitialValueRaw);
public sealed record StageDungeonDefinition(StageDungeonId Id, string? TypeRaw, StageHpBinding? HpBinding,
    StageDungeonState InitialState, int PartyMax, int? RateRaw, int? MemberRetryTimeRaw,
    int? ReturnVillageTimeRaw, int? RetryTimeGroupRaw, StageSourceSpan Source)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SingleType {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StageSymbol? DestroyObjectSymbol {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public (int TypeRaw, int ValueRaw)? LockoutType {get;init;}
}
public sealed record StageRule(int Ordinal, StageEvent? EventFilter,
    ImmutableArray<StagePredicate> AllPredicates, ImmutableArray<StageAction> OrderedActions,
    StageSourceSpan Source);

public abstract record StageEvent
{
    private protected StageEvent(StageSourceSpan source) { Source = source; }
    public StageSourceSpan Source { get; }
}
public enum StageDungeonEventKind { StateChanged, Cleared, Entered, GaveUp, KickedOut }
public sealed record StageDungeonEvent(StageDungeonEventKind Kind, StageDungeonId Dungeon, StageSourceSpan At) : StageEvent(At);
public sealed record StageBossKilledEvent(uint Monster,StageSourceSpan At) : StageEvent(At);
public sealed record StageMapEnteredEvent(StageMapId Map, StageSourceSpan At) : StageEvent(At);
public sealed record StageSymbolChangedEvent(StageSymbol Symbol, StageSourceSpan At) : StageEvent(At);
public sealed record StageTimerEndedEvent(StageTimerKey Key, StageSourceSpan At) : StageEvent(At);
public enum StageAreaEventKind { StateChanged, GaveUp }
public sealed record StageAreaEvent(StageAreaEventKind Kind, int AreaIndex, StageSourceSpan At) : StageEvent(At);

public abstract record StagePredicate
{
    private protected StagePredicate(StageSourceSpan source) { Source = source; }
    public StageSourceSpan Source { get; }
}
public enum StageComparison { Equal, Less, LessOrEqual, Greater, GreaterOrEqual }
public sealed record StageSymbolComparison(StageSymbol Symbol, StageComparison Comparison,
    int Constant, StageSourceSpan At) : StagePredicate(At);
public sealed record StageDungeonStateEquals(StageDungeonId Dungeon, StageDungeonState State,
    StageSourceSpan At) : StagePredicate(At);
public sealed record StageDungeonTypeInCountEquals(string TypeRaw, int Count,
    StageSourceSpan At) : StagePredicate(At);
public sealed record StageAreaStateEquals(int AreaIndex, string StateRaw, StageSourceSpan At) : StagePredicate(At);
public sealed record StagePhaseEndCondition(int ValueRaw, StageSourceSpan At) : StagePredicate(At);

public abstract record StageOperand { private protected StageOperand() { } }
public sealed record StageConstantOperand(int Value) : StageOperand;
public sealed record StageSymbolOperand(StageSymbol Symbol) : StageOperand;
public enum StageSetOperation { AssignConstant, Add, Subtract }
public enum StageKickPolicy { Normal, NoPenalty, Clear }
public abstract record StageAction
{
    private protected StageAction(StageSourceSpan source) { Source = source; }
    public StageSourceSpan Source { get; }
}
public sealed record StageSetSymbol(StageSymbol Target, StageSetOperation Operation, StageOperand Operand, StageSourceSpan At) : StageAction(At);
public sealed record StageAssignSymbol(StageSymbol Target, StageSymbol SourceSymbol, StageSourceSpan At) : StageAction(At);
public sealed record StageSubtractSymbol(StageSymbol Target, StageSymbol SourceSymbol, StageSourceSpan At) : StageAction(At);
public sealed record StageSubtractMax(StageSymbol MaxHp, StageSymbol PatternHp, StageSymbol FirstDamage, StageSymbol LastDamage, StageSourceSpan At) : StageAction(At);
public sealed record StageSetDungeonState(StageDungeonId Dungeon, StageDungeonState State, StageSourceSpan At) : StageAction(At);
public sealed record StageReserveDungeonState(StageDungeonId Dungeon, StageDungeonState State, int DelayRaw, StageSourceSpan At) : StageAction(At);
public sealed record StageSetTimer(StageTimerKey Key, int DurationRaw, StageSourceSpan At) : StageAction(At);
public sealed record StageResetTimer(StageTimerKey Key, StageSourceSpan At) : StageAction(At);
public sealed record StageKickDungeon(StageDungeonId Dungeon, StageKickPolicy Policy, StageSourceSpan At) : StageAction(At);
public sealed record StageClearPhase(StageSourceSpan At) : StageAction(At);
public sealed record StagePreyReserveSpawn(int RawA, int RawB, StageSourceSpan At) : StageAction(At);
public sealed record StagePreySpawn(int RawValue, StageSourceSpan At) : StageAction(At);
public sealed record StagePreySlenikon(StageSourceSpan At) : StageAction(At);
public sealed record StageSirocoSetBossType(StageSourceSpan At) : StageAction(At);
public sealed record StageSirocoChangeBossType(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaSanityRecoveryAlways(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaInitSanity(int RawValue, StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaSetSanityMax(int RawValue, StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaSanityRecovery(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaSanityFullRecovery(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaEmblemAdventRandomParty(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaPatternCounterStartTime(StageSourceSpan At) : StageAction(At);
public sealed record StageOzmaLastPatternStart(StageSourceSpan At) : StageAction(At);
public sealed record StageAntonOpenRandomHatchery(StageSourceSpan At) : StageAction(At);
public sealed record StageLukeFailPhase(StageSourceSpan At) : StageAction(At);
public sealed record StageLukePhaseEnd(int ValueRaw, StageSourceSpan At) : StageAction(At);
public sealed record StageLukeResetSanctumObject(StageDungeonId Dungeon, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarCreateEnemy(int AreaIndex, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarCreateMonsters(StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarCreateMerchant(StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarDeleteAllEnemy(StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarDeleteMonster(int RawValue, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarMoveEnemy(int FromArea, int ToArea, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarWarningEnemy(int AreaIndex, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarFail(StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarBossPatternInit(StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarSingleCreateEnemy(int AreaIndex, int EnemyTypeRaw, StageSourceSpan At) : StageAction(At);
public sealed record StageFiendwarSingleCreateMonster(int AreaIndex, int EnemyTypeRaw, StageSourceSpan At) : StageAction(At);

public abstract record StageRawAtom(string Raw, int Line) { private protected StageRawAtom() : this("", 0) { } }
public sealed record StageRawInteger(int Value, string Token, int AtLine) : StageRawAtom(Token, AtLine);
public sealed record StageRawString(string Value, string Token, int AtLine) : StageRawAtom(Token, AtLine);
public sealed record StageRawRow(string Tag, ImmutableArray<StageRawAtom> Atoms, StageSourceSpan Source);

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record StageInitialHpSource(StageDungeonId Dungeon,StageHpBinding HpBinding,
    StageDungeonState InitialState,StageSourceSpan Source)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SingleType {get;init;}
}
public sealed record StageInitialSymbolValue(StageSymbol Symbol,int Value,string SourceKind);
public sealed record StageInitialDungeonState(StageDungeonId Dungeon,StageDungeonState Before,
    StageDungeonState After,string SourceKind);
public sealed record LocalRaidInitializationImage(string Policy,string Identity,StageResourceIdentity Source,
    StageExecutionScope Scope,Guid EvidenceId,long ClockTick,DateTimeOffset ActivatedAtUtc,long TimestampFrequency,
    ulong OwnerSeed,ImmutableArray<ushort> Members,ImmutableArray<StageInitialHpSource> HpSources,
    ImmutableArray<StageInitialSymbolValue> Symbols,ImmutableArray<StageInitialDungeonState> Dungeons,
    LocalRaidMechanicsSnapshot Mechanics)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
}
public sealed partial class LocalRaidInitialization
{
    private LocalRaidInitialization(StageProgram program,StageExecutionState before,LocalRaidInitializationImage image)
    {Program=program;Before=before;Mechanics=image.Mechanics;Image=image;}
    internal StageProgram Program {get;}
    public StageExecutionState Before {get;}
    public LocalRaidMechanicsSnapshot Mechanics {get;}
    public LocalRaidInitializationImage Image {get;}
    public static LocalRaidInitialization Prepare(StageProgram program,StageExecutionScope scope,
        ImmutableArray<ushort> members,Guid evidenceId,long clockTick,DateTimeOffset activatedAtUtc,
        long timestampFrequency,ulong ownerSeed,CancellationToken token=default)
        =>PrepareCore(program,scope,members,evidenceId,clockTick,activatedAtUtc,timestampFrequency,ownerSeed,token);
    public static void ValidateImage(LocalRaidInitializationImage image)
        =>ValidateImageCore(image);
}

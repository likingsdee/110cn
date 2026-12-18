using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Prepared ordinary raid resources only. The current stage and
/// actual party owner must still authorize each separate dungeon attempt.</summary>
public sealed record LocalRaidDungeonDefinition(byte RaidType,byte StageIndex,uint Dungeon,string SourceHash,
    LocalDungeonDefinition Layout,string? LocalPlacementPolicy)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? CoinLimit {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool MoveMapEvenEnemy {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<LocalRaidDungeonDefinition> Variants {get;init;}
    public LocalRaidDungeonDefinition ForSeed(uint seed)=>Variants.IsDefaultOrEmpty?this:Variants[(int)(seed%(uint)Variants.Length)];
}
public interface ILocalRaidDungeonCatalog
{
    bool TryGetOrdinary(byte raidType,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition);
    bool TryGet(byte raidType,LocalRaidMode mode,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition)
    {if(mode==LocalRaidMode.Normal)return TryGetOrdinary(raidType,stageIndex,dungeon,out definition);definition=null!;return false;}
}

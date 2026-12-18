using System.Collections.Immutable;

namespace Serve100.Game;

// Read-only PVF facts. Weights deliberately have no implied denominator or
// sampling policy; upgrade columns and buff operands retain their native order.
public sealed record LocalWeiyangDungeonSource(string Path,string Sha256);
public sealed record LocalWeiyangCompassTemplate(uint ItemId,uint DungeonId,byte Floor,int CompassType,uint StackLimit,
    ImmutableArray<long> UpgradeValues,LocalWeiyangDungeonSource Source);
public sealed record LocalWeiyangBuffWeight(int BuffId,ulong Weight);
public sealed record LocalWeiyangCompassOptionGroup(ulong Weight,ImmutableArray<LocalWeiyangBuffWeight> Entries);
public sealed record LocalWeiyangFloorResource(byte Number,int OptionCount,int AlterCount,int OddPowerRequired,
    ImmutableArray<decimal> UpgradePrefix,ImmutableArray<LocalWeiyangCompassTemplate> Compasses,
    ImmutableArray<LocalWeiyangCompassOptionGroup> CompassOptions,LocalWeiyangDungeonSource Source,LocalWeiyangDungeonSource OptionSource);
public sealed record LocalWeiyangBuffResource(int Id,string Kind,ImmutableArray<string> NativeTokens,LocalWeiyangDungeonSource Source);
public sealed record LocalWeiyangDropEntry(uint ItemId,ulong Weight);
public sealed record LocalWeiyangDropGroup(string Tag,ImmutableArray<LocalWeiyangDropEntry> Entries);
public sealed record LocalWeiyangMonsterDropGroups(string Tag,ImmutableArray<LocalWeiyangDropGroup> Groups);
public sealed record LocalWeiyangDropResources(byte Floor,ImmutableArray<LocalWeiyangMonsterDropGroups> Roles,LocalWeiyangDungeonSource Source);
public sealed record LocalWeiyangGridPoint(byte X,byte Y);
public sealed record LocalWeiyangEventPosition(int X,int Y,int Z);
public sealed record LocalWeiyangMapResource(uint Id,ImmutableArray<LocalWeiyangEventPosition> EventPositions,
    string MonsterDeclaration,LocalWeiyangDungeonSource Source);
public sealed record LocalWeiyangMapPlacement(string Kind,byte X,byte Y,ImmutableArray<LocalWeiyangMapResource> Resources);
public sealed record LocalWeiyangMazeResource(byte Index,uint? ChanceWeight,int Width,int Height,string Greed,
    ImmutableArray<LocalWeiyangMapPlacement> Maps,ImmutableArray<LocalWeiyangGridPoint> Starts,ImmutableArray<LocalWeiyangGridPoint> Bosses);
public sealed record LocalWeiyangDungeonResource(uint Id,string Type,byte MinimumLevel,byte BasisLevel,byte Difficulty,
    int? PartyLimit,ushort EntryFatigue,ushort MinimumFatigue,int? RewardCard,int? ResultBoard,bool DisableClearReward,
    ImmutableArray<LocalWeiyangMazeResource> Mazes,ImmutableDictionary<string,int> MonsterCounts,
    ImmutableDictionary<string,ImmutableArray<uint>> MonsterPools,ImmutableArray<long> NativeAlterMapValues,
    LocalWeiyangDungeonSource Source,string Hash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SourceCoinLimit {get;init;}
}
public interface ILocalWeiyangDungeonCatalog
{
    bool IsClient110=>false;
    string Hash {get;}
    ImmutableArray<LocalWeiyangFloorResource> Floors {get;}
    ImmutableArray<LocalWeiyangCompassTemplate> Compasses {get;}
    ImmutableArray<LocalWeiyangDungeonResource> Dungeons {get;}
    ImmutableArray<LocalWeiyangBuffResource> Buffs {get;}
    LocalWeiyangFloorResource? GetFloor(byte floor);
    LocalWeiyangCompassTemplate? GetCompassTemplate(uint item);
    LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon);
    LocalWeiyangDropResources? GetDropResources(byte floor);
    LocalWeiyangBuffResource? GetBuff(int id);
}

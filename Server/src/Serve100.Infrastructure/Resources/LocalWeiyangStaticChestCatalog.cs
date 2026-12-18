using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalWeiyangStaticChestCatalog(LocalWeiyangDungeonCatalog dungeons,LocalWeiyangRuntimeCatalog runtime):ILocalWeiyangStaticChestCatalog
{
    private readonly object _gate=new();
    private ImmutableDictionary<(uint,byte),LocalDungeonDefinition>? _snapshot;
    private ImmutableDictionary<(uint,byte),LocalDungeonDefinition> Current=>Volatile.Read(ref _snapshot)
        ??throw new InvalidOperationException("Weiyang static chest sources must be prepared before use");
    public ImmutableArray<LocalDungeonDefinition> PreparedStaticChestDefinitions=>Current.Values.OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ToImmutableArray();
    public LocalDungeonDefinition? Get(uint dungeon,byte maze)=>Current.GetValueOrDefault((dungeon,maze));
    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is {} prepared)return prepared.Count;
            runtime.Prepare();var next=ImmutableDictionary.CreateBuilder<(uint,byte),LocalDungeonDefinition>();
            foreach(var dungeon in dungeons.Dungeons)foreach(var maze in dungeon.Mazes)
            {
                var source=runtime.GetStaticProjection(dungeon.Id,maze.Index);
                if(source.StaticChests.IsDefaultOrEmpty)continue;
                next.Add((dungeon.Id,maze.Index),source.Definition with {UsesOrdinaryRewards=true,UsesOrdinaryMonsterDrops=true});
            }
            Volatile.Write(ref _snapshot,next.ToImmutable());return next.Count;
        }
    }
}

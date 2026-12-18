using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    public ImmutableArray<LocalDungeonDefinition> BlackPurgatoryDailyDefinitions()
        =>Current().Farming.Where(row=>row.Gate==162).Select(row=>row.Dungeon).ToImmutableArray();

    private ImmutableArray<FarmingBranch> BuildBlackPurgatoryDaily(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters,ResourceIndex aics)
    {
        if(!worlds.Entries.TryGetValue(162,out string? worldPath))return [];
        string world=resources.ReadText(worldPath,Budget);
        var rows=ImmutableArray.CreateBuilder<FarmingBranch>();
        foreach(uint id in new uint[]{100000522,100000523,100000524,100000525})
        {
            if(!dungeons.Entries.TryGetValue(id,out string? path))
                throw new InvalidDataException($"Black Purgatory daily dungeon {id} is missing");
            var variants=ParseBlackPurgatoryDaily(id,world,resources.ReadText(path,Budget),
                map=>maps.Entries.TryGetValue(map,out string? mapPath)?resources.ReadDungeonMapText(mapPath,Budget)
                    :throw new InvalidDataException($"Black Purgatory daily map {map} is missing"),
                monster=>monsters.Entries.ContainsKey(monster),aic=>aics.Entries.ContainsKey(aic));
            rows.AddRange(variants.Select(definition=>new FarmingBranch(162,12392,definition)));
        }
        return rows.ToImmutable();
    }

    internal static ImmutableArray<LocalDungeonDefinition> ParseBlackPurgatoryDaily(uint id,string world,string dungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null)
    {
        if(id is not (100000522 or 100000523 or 100000524 or 100000525))
            throw new InvalidDataException("Unknown Black Purgatory daily identity");
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==id).ToArray();
        if(selector is not [{Quest:12392,InProgress:false}])
            throw new InvalidDataException("Black Purgatory daily requires its completed native unlock quest");
        if(!Numbers(Section(dungeon,"difficulty level")).SequenceEqual(new long[]{1,0,1,0,0}))
            throw new InvalidDataException("Black Purgatory daily requires the native normal and adventure flags");
        int count=Regex.Matches(dungeon,@"(?im)^\[maze info\]\s*$").Count;
        if(count is <1 or >16)throw new InvalidDataException("Black Purgatory daily maze count exceeds preparation bounds");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(count);
        for(int maze=0;maze<count;maze++)
        {
            var definition=ParseDefinition(id,dungeon,readMap,knownMonster,maze,true,knownAic)
                ??throw new InvalidDataException("Black Purgatory daily maze is missing");
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            if(definition.MinimumLevel!=100||!definition.QuestConnections.IsEmpty||definition.Difficulty!=0)
                throw new InvalidDataException("Black Purgatory daily cannot replace an episode or fixed difficulty maze");
            // The dedicated native reward table owns acquisition for these
            // dungeons; ordinary global cards and ground pools cannot substitute.
            result.Add(definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false});
        }
        return result.MoveToImmutable();
    }
}

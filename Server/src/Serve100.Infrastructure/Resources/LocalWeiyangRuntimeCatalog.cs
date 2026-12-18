using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalWeiyangRuntimeCatalog:ILocalWeiyangRuntimeCatalog
{
    private const int Budget=1048576;
    private readonly object _gate=new();
    private readonly ILocalWeiyangDungeonCatalog _catalog;
    private readonly PvfResourceProvider? _resources;
    private readonly IReadOnlyCollection<uint>? _knownMonsters;
    private readonly Func<uint,byte,LocalWeiyangStaticProjection>? _projection;
    private sealed record Snapshot(ImmutableDictionary<(uint,byte),LocalWeiyangStaticProjection> Projections,ImmutableHashSet<uint> Monsters);
    private Snapshot? _snapshot;
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Weiyang runtime resources must be prepared before use");

    public LocalWeiyangRuntimeCatalog(PvfResourceProvider resources,LocalWeiyangDungeonCatalog catalog)
    {_resources=resources;_catalog=catalog;}
    internal LocalWeiyangRuntimeCatalog(ILocalWeiyangDungeonCatalog catalog,IReadOnlyCollection<uint> knownMonsters,
        Func<uint,byte,LocalWeiyangStaticProjection> projection)
    {_catalog=catalog;_knownMonsters=knownMonsters;_projection=projection;}

    public LocalWeiyangStaticProjection GetStaticProjection(uint dungeon,byte maze)
        =>Current.Projections.TryGetValue((dungeon,maze),out var value)?value:throw new InvalidDataException("Weiyang static dungeon maze is unavailable");
    public bool IsKnownMonster(uint code)=>Current.Monsters.Contains(code);

    public void Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return;
            if(_resources is not null)((LocalWeiyangDungeonCatalog)_catalog).Prepare();
            Volatile.Write(ref _snapshot,PrepareCore());
        }
    }

    private Snapshot PrepareCore()
    {
            ImmutableHashSet<uint> monsters;Func<uint,byte,LocalWeiyangStaticProjection> project;
            if(_resources is not null)
            {
                var monsterIndex=_resources.ReadIndex("monster",Budget);var dungeonIndex=_resources.ReadIndex("dungeon",Budget);var mapIndex=_resources.ReadIndex("map",Budget);
                monsters=monsterIndex.Entries.Keys.Where(id=>id>0&&id<=uint.MaxValue).Select(id=>(uint)id).ToImmutableHashSet();
                var maps=new Dictionary<uint,string>();var dungeons=new Dictionary<uint,string>();
                var fixtureSources=new Dictionary<uint,(string Categories,LocalWeiyangDungeonSource Source)>();
                (string Categories,LocalWeiyangDungeonSource Source) Fixture(uint code)
                {
                    if(fixtureSources.TryGetValue(code,out var known))return known;
                    if(!monsterIndex.Entries.TryGetValue(code,out string? path))throw new InvalidDataException("Weiyang static monster template is unavailable");
                    string text=_resources.ReadText(path,Budget);
                    var category=Regex.Match(text,@"\[category\]([\s\S]*?)\[/category\]",RegexOptions.CultureInvariant);
                    string categories=string.Join(' ',Regex.Matches(category.Groups[1].Value,"`([^`]*)`",RegexOptions.CultureInvariant).Select(m=>m.Groups[1].Value));
                    var result=(categories,new LocalWeiyangDungeonSource(path,_resources.Probe(path).Sha256));fixtureSources.Add(code,result);return result;
                }
                string ReadMap(uint id)
                {
                    if(maps.TryGetValue(id,out string? cached))return cached;
                    if(!mapIndex.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Weiyang static map reference is unavailable");
                    string text=_resources.ReadDungeonMapText(path,Budget);maps.Add(id,text);return text;
                }
                project=(id,maze)=>
                {
                    if(!dungeons.TryGetValue(id,out string? text))
                    {
                        if(!dungeonIndex.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Weiyang static dungeon reference is unavailable");
                        text=_resources.ReadText(path,Budget);dungeons.Add(id,text);
                    }
                    var facts=_catalog.GetDungeonResource(id)??throw new InvalidDataException("Weiyang dungeon facts are unavailable");
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,ReadMap,monsters.Contains,maze,mainline:true)
                        ??throw new InvalidDataException("Weiyang static dungeon could not be strictly parsed");
                    var chests=ImmutableArray.CreateBuilder<LocalWeiyangStaticChestQualification>();
                    foreach(var room in definition.Rooms)for(int index=0;index<room.Monsters.Length;index++)
                    {
                        var monster=room.Monsters[index];
                        if(monster is not {Type:0,Dummy:false,BlocksRoom:true,NativeSpawnIndex:null,AiScriptIndex:null,HellPhase:0})continue;
                        var fixture=Fixture(monster.Code);
                        if(!fixture.Categories.Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains("[fixture]",StringComparer.Ordinal))continue;
                        chests.Add(new(id,maze,room.X,room.Y,room.MapId,index,monster,fixture.Categories,fixture.Source));
                    }
                    return new(facts.Hash,definition){StaticChests=chests.Count==0?default:chests.ToImmutable()};
                };
            }
            else
            {
                monsters=(_knownMonsters??throw new InvalidOperationException("Weiyang runtime monster source is unavailable")).ToImmutableHashSet();
                project=_projection??throw new InvalidOperationException("Weiyang runtime projection source is unavailable");
            }
            if(_catalog.Dungeons.IsDefaultOrEmpty||_catalog.Compasses.IsDefaultOrEmpty)
                throw new InvalidDataException("Weiyang runtime resource snapshot is empty");
            var result=ImmutableDictionary.CreateBuilder<(uint,byte),LocalWeiyangStaticProjection>();
            foreach(var facts in _catalog.Dungeons)
            {
                if(facts.Mazes.IsDefaultOrEmpty)throw new InvalidDataException("Weiyang dungeon has no static maze");
                foreach(var maze in facts.Mazes)
                {
                    var parsed=project(facts.Id,maze.Index)??throw new InvalidDataException("Weiyang runtime projection is absent");
                    if(parsed.SourceHash!=facts.Hash||parsed.Definition.Id!=facts.Id||parsed.Definition.MazeIndex!=maze.Index
                        ||parsed.Definition.Rooms.IsDefaultOrEmpty||parsed.Definition.Rooms.SelectMany(r=>r.Monsters).Any(m=>!monsters.Contains(m.Code))
                        ||!result.TryAdd((facts.Id,maze.Index),parsed))
                        throw new InvalidDataException("Weiyang runtime projection differs from its frozen resource source");
                    LocalDungeonNavigation.OrderedRooms(parsed.Definition);
                }
            }
            foreach(var compass in _catalog.Compasses)
            {
                var dungeon=_catalog.GetDungeonResource(compass.DungeonId)??throw new InvalidDataException("Weiyang compass references an unprepared dungeon");
                if(dungeon.Mazes.Any(m=>!result.ContainsKey((dungeon.Id,m.Index))))throw new InvalidDataException("Weiyang compass maze is absent from the runtime snapshot");
            }
            return new(result.ToImmutable(),monsters);
    }
}

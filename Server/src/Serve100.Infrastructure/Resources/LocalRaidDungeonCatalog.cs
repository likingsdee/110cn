using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public readonly record struct LocalRaidRandomBossCoordinates(byte RawA,byte RawB,byte RawC,byte RawD);
public sealed record LocalRaidRandomBossDeclaration(uint Monster,ImmutableArray<LocalRaidRandomBossCoordinates> Coordinates);
public sealed record LocalRaidDungeonResource(byte RaidType,byte Stage,uint Dungeon,string Path,string EntrySha256,
    string SourceHash,LocalDungeonDefinition? StaticLayout,LocalRaidRandomBossDeclaration? DynamicBoss)
{
    public LocalRaidMode Mode {get;init;}
    public LocalRaidLocalBossLayout? LocalPlacement {get;init;}
    public ImmutableArray<LocalRaidLocalBossLayout> LocalPlacements {get;init;}=[];
    public int? CoinLimit {get;init;}
    public LocalRaidRoomMapSelection? MapSelection {get;init;}
    public bool MoveMapEvenEnemy {get;init;}
    public LocalDungeonDefinition? PreparedLayout=>StaticLayout??LocalPlacement?.Definition;
}
public sealed record LocalRaidLocalBossLayout(LocalDungeonDefinition Definition,string Policy,int CoordinateRow,
    LocalRaidRandomBossCoordinates Raw,uint Monster,string MonsterEntrySha256,int ExistingType3Count,int ExistingBlockingType3Count)
{
    public string SourceHash {get;init;}="";
}

/// <summary>Frozen ordinary raid sources and explicit local placements.
/// Preparing layouts never authorizes admission or starts a raid.</summary>
public sealed class LocalRaidDungeonCatalog(PvfResourceProvider resources,LocalRaidResourceCatalog raids,
    ILocalRaidStageCatalog stages) : ILocalRaidDungeonCatalog
{
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private ImmutableArray<LocalRaidDungeonResource> _layouts;
    public ImmutableArray<LocalRaidDungeonResource> AllLayouts
    {get {lock(_gate)return _layouts.IsDefault?throw new InvalidOperationException("Raid layouts must be prepared before querying"):_layouts;}}
    public ImmutableArray<LocalRaidDungeonResource> Layouts=>AllLayouts.Where(row=>row.Mode==LocalRaidMode.Normal).ToImmutableArray();

    public bool TryGetOrdinary(byte raidType,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition)
        =>TryGet(raidType,LocalRaidMode.Normal,stageIndex,dungeon,out definition);
    public bool TryGet(byte raidType,LocalRaidMode mode,byte stageIndex,uint dungeon,out LocalRaidDungeonDefinition definition)
    {
        var row=AllLayouts.SingleOrDefault(layout=>layout.RaidType==raidType&&layout.Mode==mode&&layout.Stage==stageIndex&&layout.Dungeon==dungeon);
        if(row?.PreparedLayout is not {} layout){definition=null!;return false;}
        var variants=row.LocalPlacements.IsDefaultOrEmpty?default
            :row.LocalPlacements.Select(item=>new LocalRaidDungeonDefinition(raidType,stageIndex,dungeon,
                string.IsNullOrEmpty(item.SourceHash)?row.SourceHash:item.SourceHash,item.Definition,item.Policy)
                {CoinLimit=row.CoinLimit,Mode=mode,MoveMapEvenEnemy=row.MoveMapEvenEnemy}).ToImmutableArray();
        definition=new(raidType,stageIndex,dungeon,row.SourceHash,layout,row.LocalPlacement?.Policy??row.MapSelection?.Policy)
            {CoinLimit=row.CoinLimit,Mode=mode,MoveMapEvenEnemy=row.MoveMapEvenEnemy,Variants=variants};return true;
    }

    public int Prepare()
    {
        lock(_gate)
        {
            if(!_layouts.IsDefault)return Layouts.Length;
            raids.Prepare();
            var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);
            var aic=resources.ReadIndex("aicharacter",Budget);
            var objectTypes=new LocalMonsterObjectTypes(resources,monsters.Entries);
            var next=ImmutableArray.CreateBuilder<LocalRaidDungeonResource>();
            var seen=new HashSet<(byte,LocalRaidMode,byte,uint)>();
            foreach(var raid in raids.Definitions)
            {
                byte type=checked((byte)raid.Type);
                var modes=new[]{LocalRaidMode.Normal,LocalRaidMode.Guide,LocalRaidMode.Hard}.Where(mode=>stages.TryGet(type,mode,out _));
                foreach(var mode in modes)
                {
                if(!stages.TryGet(type,mode,out var program)||program.RaidType!=type||program.Mode!=mode||program.Source.RuleEntrySha256!=raid.Hash)
                    throw new InvalidDataException("Raid layouts require their exact prepared mode source");
                var indexed=raid.Dungeons.ToDictionary(dungeon=>dungeon.Id);
                foreach(var stage in program.Stages)
                foreach(uint id in stage.Dungeons.Select(declared=>(uint)declared.Id.Value)
                    .Concat(stage.Areas.Where(area=>area.DungeonId>0).Select(area=>(uint)area.DungeonId)).Distinct())
                {
                    if(!seen.Add((type,mode,stage.WireIndex,id))||!indexed.TryGetValue(id,out var source))
                        throw new InvalidDataException("Raid layout has a duplicate or unavailable dungeon identity");
                    var hashes=new SortedDictionary<string,string>(StringComparer.Ordinal)
                    {
                        [source.Path]=source.Hash,[program.Source.RulePath]=program.Source.RuleEntrySha256,
                        [program.Source.SymbolPath]=program.Source.SymbolEntrySha256
                    };
                    string ReadMap(uint map)
                    {
                        if(!maps.Entries.TryGetValue(map,out string? path))
                        {
                            if(type!=0||!AntonResourceFallbacks.Maps.TryGetValue(map,out path))
                                throw new InvalidDataException("Raid map is missing from its index: "+map);
                        }
                        string text=resources.ReadDungeonMapText(path,Budget);hashes[path]=resources.Probe(path).Sha256;return text;
                    }
                    string text=resources.ReadText(source.Path,Budget);
                    var dynamic=ParseRandomBoss(text,code=>monsters.Entries.ContainsKey(code));
                    LocalDungeonDefinition? definition=null;LocalRaidLocalBossLayout? placement=null;
                    var placements=ImmutableArray<LocalRaidLocalBossLayout>.Empty;
                    LocalRaidRoomMapSelection? selection=null;
                    string ComputeSourceHash()=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
                        hashes.Select(row=>row.Key.ToLowerInvariant()+":"+row.Value)))));
                    if(dynamic is null)
                    {
                        selection=LocalRaidOzmaGuideMapSelection.Prepare(program,id,text,ReadMap);
                        definition=LocalDungeonCatalog.ParseRaidDefinition(type,id,text,ReadMap,
                            code=>monsters.Entries.ContainsKey(code),mode,selection,code=>aic.Entries.ContainsKey(code),objectTypes.Lookup);
                        if(selection is not null)hashes["local-map-selection:"+id]=selection.Identity;
                    }
                    else
                    {
                        if(type!=6)throw new InvalidDataException("Random raid boss grammar is only prepared for the observed Siroco source");
                        string path=monsters.Entries[dynamic.Monster];
                        _=resources.ReadText(path,Budget);hashes[path]=resources.Probe(path).Sha256;
                        // Preserve the declaration; the dedicated local policy
                        // explicitly validates every actual placement candidate.
                        bool KnownAndRecord(uint monster)
                        {
                            if(!monsters.Entries.TryGetValue(monster,out string? entry))return false;
                            _=resources.ReadText(entry,Budget);hashes[entry]=resources.Probe(entry).Sha256;return true;
                        }
                        string MonsterHash(uint monster)=>KnownAndRecord(monster)?hashes[monsters.Entries[monster]]
                            :throw new InvalidDataException("Random boss source is absent from the actual monster index");
                        var preparedVariants=LocalDungeonCatalog.ParseSirocoLocalRandomBossDefinitions(type,id,text,ReadMap,KnownAndRecord,
                            MonsterHash,code=>aic.Entries.ContainsKey(code),objectTypes.Lookup);
                        placements=preparedVariants.Select(item=>
                        {
                            hashes["local-placement:"+id]=item.Definition.ResourceHash;
                            return new LocalRaidLocalBossLayout(item.Definition,item.Policy,item.CoordinateRow,item.OriginalRaw,
                                item.Monster,item.MonsterEntrySha256,item.ExistingType3Count,item.ExistingBlockingType3Count)
                                {SourceHash=ComputeSourceHash()};
                        }).ToImmutableArray();
                        // A derived identity, not a PVF path: the layout hash
                        // binds policy, chosen row and real monster source.
                        hashes["local-placement:"+id]=preparedVariants[0].Definition.ResourceHash;
                        placement=placements[0];
                    }
                    int? coinLimit=ParseCoinLimit(text,allowLastOverride:type==0);
                    if(coinLimit is null && stage.CoinLimit is null && type==7 && mode==LocalRaidMode.Normal
                        && definition is not null && stage.Dungeons.Any(d=>d.Id.Value==id && d.TypeRaw=="area"))
                    {
                        coinLimit=OzmaAreaCoinLimit(program,stage,definition,childId=>
                        {
                            var child=indexed[childId];
                            hashes[child.Path]=child.Hash;
                            return ParseCoinLimit(resources.ReadText(child.Path,Budget));
                        });
                    }
                    string hash=ComputeSourceHash();
                    next.Add(new(type,stage.WireIndex,id,source.Path,source.Hash,hash,definition,dynamic)
                        {Mode=mode,LocalPlacement=placement,LocalPlacements=placements,MapSelection=selection,CoinLimit=coinLimit,MoveMapEvenEnemy=LocalRaidOzmaGuideNavigation.ReadSourceFlag(type,mode,id,text)});
                }
            }
            }
            _layouts=next.ToImmutable();return Layouts.Length;
        }
    }

    // Ordinary Ozma area DGN files contain the rooms of several battle dungeons.
    // Use their shared limit only when the entrances in this layout agree.
    private static int? OzmaAreaCoinLimit(StageProgram program,StageDefinition stage,LocalDungeonDefinition layout,Func<uint,int?> readLimit)
    {
        var rooms=layout.Rooms.Select(room=>room.MapId).ToHashSet();
        var admissions=program.Special.OzmaCheckEnterDungeonRaw;
        if(admissions.IsDefaultOrEmpty)return null;
        var limits=new HashSet<int?>();
        foreach(var pair in admissions[0].Atoms.Cast<StageRawInteger>().Chunk(2))
        {
            int target=pair[0].Value;
            if(!rooms.Contains((uint)pair[1].Value))continue;
            if(!stage.Dungeons.Any(d=>d.Id.Value==target))return null;
            limits.Add(readLimit((uint)target));
        }
        return limits.Count==1?limits.Single():null;
    }

    internal static int? ParseCoinLimit(string text)=>ParseCoinLimit(text,allowLastOverride:false);
    internal static int? ParseCoinLimit(string text,bool allowLastOverride)
    {
        if(text.Length>Budget)throw new InvalidDataException("Raid coin source exceeds text budget");
        var tagMatches=Rows(text,@"(?i)^\s*\[coin limit\]\s*$");
        int tags=tagMatches.Count;
        if(tags==0)return null;
        var matches=Regex.Matches(text,@"^\s*\[coin limit\]\s*\r?\n([^\r\n]*)",
            RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!allowLastOverride&&tags!=1||matches.Count!=tags||matches.Count==0)
            throw new InvalidDataException("Raid coin limit requires one supported bounded nonnegative source integer");
        int result=0;
        foreach(Match value in matches)
        {
            if(!int.TryParse(value.Groups[1].Value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count>255)
                throw new InvalidDataException("Raid coin limit requires one supported bounded nonnegative source integer");
            result=count;
        }
        return result;
    }

    internal static LocalRaidRandomBossDeclaration? ParseRandomBoss(string text,Func<uint,bool> knownMonster)
    {
        if(text.Length>Budget)throw new InvalidDataException("Raid random boss declaration exceeds text budget");
        const string tag="random boss map";
        int openings=Rows(text,@"(?i)^\s*\["+tag+@"\]").Count;
        int closings=Rows(text,@"(?i)^\s*\[/"+tag+@"\]").Count;
        if(openings==0&&closings==0)return null;
        if(openings!=1||closings!=1)throw new InvalidDataException("Raid random boss block is incomplete or duplicated");
        string body=Block(text,tag);
        var match=Regex.Match(body,@"\A\s*\[boss index\]\s*(\d+)\s*\[/boss index\]\s*\[coordinates\]\s*((?:\d+\s*)+)\[/coordinates\]\s*\z",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success||!uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint monster)
            ||monster==0||!knownMonster(monster))throw new InvalidDataException("Raid random boss grammar or monster reference is unsupported");
        var values=Rows(match.Groups[2].Value,@"\d+").Select(row=>byte.TryParse(row.Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte value)
            ?value:throw new InvalidDataException("Raid random boss coordinate exceeds its room width")).ToArray();
        if(values.Length==0||values.Length%4!=0||values.Length>4*65536)
            throw new InvalidDataException("Raid random boss coordinates require bounded complete four-atom rows");
        var result=ImmutableArray.CreateBuilder<LocalRaidRandomBossCoordinates>();var seen=new HashSet<LocalRaidRandomBossCoordinates>();
        for(int at=0;at<values.Length;at+=4)
        {
            var row=new LocalRaidRandomBossCoordinates(values[at],values[at+1],values[at+2],values[at+3]);
            if(!seen.Add(row))throw new InvalidDataException("Raid random boss coordinates are duplicated");result.Add(row);
        }
        return new(monster,result.ToImmutable());
    }
    private static MatchCollection Rows(string text,string expression)=>Regex.Matches(text,expression,RegexOptions.Multiline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static string Block(string text,string tag)
    {
        var match=Regex.Match(text,@"^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]\s*$",
            RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return match.Success?match.Groups[1].Value:throw new InvalidDataException("Raid block is missing: "+tag);
    }
}

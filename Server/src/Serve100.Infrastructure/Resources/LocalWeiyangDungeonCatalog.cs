using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWeiyangDungeonCatalog : ILocalWeiyangDungeonCatalog
{
    private const int Budget=1024*1024;
    private const string Prefix="etc/gcontents/200618_miangdevilpalace/";
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate=new();
    private readonly Func<string,Document>? _read;
    private readonly IReadOnlyDictionary<long,string>? _items,_dungeons,_maps;
    private readonly Func<uint,bool>? _knownItem,_knownMonster;
    internal sealed record Document(string Path,string Text,string Sha256)
    {public LocalWeiyangDungeonSource Source=>new(Path,Sha256);}
    private sealed record Snapshot(string Hash,ImmutableArray<LocalWeiyangFloorResource> Floors,
        ImmutableArray<LocalWeiyangCompassTemplate> Compasses,ImmutableArray<LocalWeiyangDungeonResource> Dungeons,
        ImmutableArray<LocalWeiyangDropResources> Drops,ImmutableArray<LocalWeiyangBuffResource> Buffs)
    {
        // 保留原始数组的顺序用于抽样，掉落、拾取及每个成员的凭据复验共用只读索引。
        public FrozenDictionary<uint,LocalWeiyangCompassTemplate> CompassById {get;}=Compasses.ToFrozenDictionary(row=>row.ItemId);
        public FrozenDictionary<uint,LocalWeiyangDungeonResource> DungeonById {get;}=Dungeons.ToFrozenDictionary(row=>row.Id);
        public FrozenDictionary<int,LocalWeiyangBuffResource> BuffById {get;}=Buffs.ToFrozenDictionary(row=>row.Id);
    }
    private Snapshot? _snapshot;
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Weiyang dungeon resources must be prepared before use");
    public bool IsClient110=>_resources?.BudgetPolicy.IsClient110==true;
    public string Hash=>Current.Hash;
    public ImmutableArray<LocalWeiyangFloorResource> Floors=>Current.Floors;
    public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>Current.Compasses;
    public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>Current.Dungeons;
    public ImmutableArray<LocalWeiyangBuffResource> Buffs=>Current.Buffs;
    public LocalWeiyangFloorResource? GetFloor(byte floor)=>Current.Floors.FirstOrDefault(row=>row.Number==floor);
    public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>Current.CompassById.GetValueOrDefault(item);
    public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon)=>Current.DungeonById.GetValueOrDefault(dungeon);
    public LocalWeiyangDropResources? GetDropResources(byte floor)=>Current.Drops.FirstOrDefault(row=>row.Floor==floor);
    public LocalWeiyangBuffResource? GetBuff(int id)=>Current.BuffById.GetValueOrDefault(id);
    public LocalWeiyangDungeonCatalog(PvfResourceProvider resources)=>_resources=resources;
    internal LocalWeiyangDungeonCatalog(Func<string,Document> read,IReadOnlyDictionary<long,string> items,
        IReadOnlyDictionary<long,string> dungeons,IReadOnlyDictionary<long,string> maps,Func<uint,bool> knownItem,Func<uint,bool> knownMonster)
    {_read=read;_items=items;_dungeons=dungeons;_maps=maps;_knownItem=knownItem;_knownMonster=knownMonster;}

    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is {} prior)return prior.Floors.Length;
            var items=_items??_resources!.ReadCommerceIndex("stackable").Entries;
            var dungeons=_dungeons??_resources!.ReadIndex("dungeon",Budget).Entries;
            var maps=_maps??_resources!.ReadIndex("map",Budget).Entries;
            var equipment=_resources?.ReadCommerceIndex("equipment").Entries;
            var monsters=_resources?.ReadIndex("monster",Budget).Entries;
            bool KnownItem(uint id)=>_knownItem?.Invoke(id)??(items.ContainsKey(id)||equipment!.ContainsKey(id));
            bool KnownMonster(uint id)=>_knownMonster?.Invoke(id)??monsters!.ContainsKey(id);
            var loaded=new Dictionary<string,Document>(StringComparer.OrdinalIgnoreCase);long characters=0;
            Document Read(string path)
            {
                path=PathKey(path);
                if(loaded.TryGetValue(path,out var previous))return previous;
                var doc=_read is {} read?read(path):new(path,_resources!.ReadText(path,Budget),_resources.Probe(path).Sha256);
                if(!PathKey(doc.Path).Equals(path,StringComparison.OrdinalIgnoreCase)||doc.Text.Length>Budget
                    ||doc.Sha256.Length!=64||!doc.Sha256.All(Uri.IsHexDigit)||loaded.Count>=4096||(characters+=doc.Text.Length)>64*1024*1024)
                    throw new InvalidDataException("Weiyang resource source or bounded preparation budget is invalid");
                loaded.Add(path,doc with {Path=path,Sha256=doc.Sha256.ToUpperInvariant()});return loaded[path];
            }
            Document Indexed(IReadOnlyDictionary<long,string> index,uint id,string kind)=>index.TryGetValue(id,out string? path)
                ?Read(path):throw new InvalidDataException($"Weiyang {kind} reference is absent: {id}");
            var buffDoc=Read(Prefix+"miangdevilpalaceinstancebuff.etc");var buffs=ParseBuffs(buffDoc);
            var buffIds=buffs.Select(row=>row.Id).ToHashSet();
            var dropPaths=ParseFloorList(Read(Prefix+"droptable/dropdata.lst"),Prefix+"droptable/");
            var optionPaths=ParseFloorList(Read(Prefix+"optiondata/optiondata.lst"),Prefix+"optiondata/");
            var compassDoc=Read(Prefix+"compassdata.etc");
            var floorBodies=Blocks(Block(compassDoc.Text,"compass data info"),"floor");
            if(floorBodies.Length!=18)throw new InvalidDataException("Weiyang requires all eighteen ordered floor resources");
            var floors=ImmutableArray.CreateBuilder<LocalWeiyangFloorResource>(18);
            var drops=ImmutableArray.CreateBuilder<LocalWeiyangDropResources>(18);
            bool boostJades=IsClient110;
            var allCompasses=new Dictionary<uint,LocalWeiyangCompassTemplate>();
            var allDungeons=new Dictionary<uint,LocalWeiyangDungeonResource>();
            var allMaps=new Dictionary<uint,LocalWeiyangMapResource>();
            foreach(string body in floorBodies)
            {
                byte floor=Byte(Integer(Head(body)),1,18);
                if(floor!=floors.Count+1)throw new InvalidDataException("Weiyang floor order is incomplete or repeated");
                int optionCount=Nonnegative(Scalar(body,"option count")),alterCount=Nonnegative(Scalar(body,"alter count")),power=Nonnegative(Scalar(body,"odd power require"));
                string[] values=Tokens(Field(body,"upgrade info"));
                if(values.Length<11||(values.Length-4)%7!=0||values.Length>4+128*7)throw new InvalidDataException("Weiyang compass upgrade columns are incomplete");
                var prefix=values.Take(4).Select(Decimal).ToImmutableArray();var compasses=ImmutableArray.CreateBuilder<LocalWeiyangCompassTemplate>();
                foreach(var row in values.Skip(4).Chunk(7))
                {
                    var raw=row.Select(Long).ToImmutableArray();uint item=Identity(raw[0]),dungeon=Identity(raw[1]),other=Identity(raw[4]);
                    if(!items.ContainsKey(other))throw new InvalidDataException("Weiyang related compass template is missing");
                    var source=Indexed(items,item,"compass");var type=Tokens(Field(source.Text,"stackable type"));
                    if(type.Length!=2||type[0]!="[compass]"||Scalar(source.Text,"miang devil palace floor")!=floor)
                        throw new InvalidDataException("Weiyang compass template type or floor differs from its table");
                    uint limit=Identity(Scalar(source.Text,"stack limit"));
                    var compass=new LocalWeiyangCompassTemplate(item,dungeon,floor,Integer(type[1]),limit,raw,source.Source);
                    if(!allCompasses.TryAdd(item,compass))throw new InvalidDataException("Repeated Weiyang compass template");
                    compasses.Add(compass);
                    if(!allDungeons.ContainsKey(dungeon))allDungeons.Add(dungeon,ParseDungeon(Indexed(dungeons,dungeon,"dungeon"),dungeon,
                        map=>{if(!allMaps.TryGetValue(map,out var known))allMaps.Add(map,known=ParseMap(Indexed(maps,map,"map"),map));return known;},KnownMonster));
                }
                var optionDoc=Read(optionPaths[floor]);var options=ParseCompassOptions(optionDoc,buffIds);
                floors.Add(new(floor,optionCount,alterCount,power,prefix,compasses.ToImmutable(),options,compassDoc.Source,optionDoc.Source));
                drops.Add(ParseDrops(Read(dropPaths[floor]),floor,KnownItem,boostJades));
            }
            string hash=Digest(string.Join('\n',loaded.Values.OrderBy(doc=>doc.Path,StringComparer.Ordinal)
                .Select(doc=>doc.Path+"\n"+doc.Sha256)));
            if(boostJades)hash=Digest("110-jade-quality-v1:"+hash);
            var snapshot=new Snapshot(hash,floors.MoveToImmutable(),allCompasses.Values.OrderBy(row=>row.ItemId).ToImmutableArray(),
                allDungeons.Values.OrderBy(row=>row.Id).ToImmutableArray(),drops.MoveToImmutable(),buffs);
            Volatile.Write(ref _snapshot,snapshot);return snapshot.Floors.Length;
        }
    }

    private static string PathKey(string path)
    {
        path=path.Replace('\\','/').ToLowerInvariant();
        if(path.Length>512||path.Contains(':')||path.Any(char.IsControl)||path.Split('/').Any(part=>part is "" or "." or ".."))
            throw new InvalidDataException("Weiyang resource path is invalid");return path;
    }
    private static string Digest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string[] Tokens(string text)
    {
        var matches=Regex.Matches(text,@"\G\s*(?:`([^`]*)`|([^\s`]+))");
        if(matches.Count>65536||!string.IsNullOrWhiteSpace(text[(matches.Count==0?0:matches[^1].Index+matches[^1].Length)..]))
            throw new InvalidDataException("Malformed Weiyang resource token stream");
        return matches.Select(m=>m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value).ToArray();
    }
    private static string[] Blocks(string text,string tag)=>Regex.Matches(text,@"(?ims)^\s*\["+Regex.Escape(tag)+@"\][ \t]*\r?\n?(.*?)^\s*\[/"+Regex.Escape(tag)+@"\][ \t]*")
        .Select(m=>m.Groups[1].Value.Trim()).ToArray();
    private static string Block(string text,string tag,bool optional=false)
    {var rows=Blocks(text,tag);return rows.Length==1?rows[0]:rows.Length==0&&optional?"":throw new InvalidDataException("Missing or repeated Weiyang block: "+tag);}
    private static string[] Fields(string text,string tag)=>Regex.Matches(text,@"(?ims)^\s*\["+Regex.Escape(tag)+@"\][ \t]*\r?\n?(.*?)(?=^\s*\[/?[^\]\r\n]+\]|\z)")
        .Select(m=>m.Groups[1].Value.Trim()).ToArray();
    private static string Field(string text,string tag,bool optional=false)
    {var rows=Fields(text,tag);return rows.Length==1?rows[0]:rows.Length==0&&optional?"":throw new InvalidDataException("Missing or repeated Weiyang field: "+tag);}
    private static string Head(string text)=>Regex.Split(text,@"(?m)^\s*\[")[0].Trim();
    private static long Long(string text)=>long.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)?value:throw new InvalidDataException("Invalid Weiyang integer");
    private static int Integer(string text)=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value)?value:throw new InvalidDataException("Invalid Weiyang integer");
    private static decimal Decimal(string text)=>decimal.TryParse(text,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value)?value:throw new InvalidDataException("Invalid Weiyang decimal");
    private static int Scalar(string text,string tag)=>Integer(Field(text,tag));
    private static int? OptionalScalar(string text,string tag)=>Field(text,tag,true) is {Length:>0} value?Integer(value):null;
    private static int Nonnegative(int value)=>value>=0?value:throw new InvalidDataException("Negative Weiyang resource value");
    private static ulong Weight(string text)=>ulong.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out ulong value)?value:throw new InvalidDataException("Invalid Weiyang raw weight");
    private static uint Identity(long value)=>value is >0 and <=uint.MaxValue?(uint)value:throw new InvalidDataException("Invalid Weiyang resource identity");
    private static byte Byte(int value,int minimum=0,int maximum=255)=>value>=minimum&&value<=maximum?(byte)value:throw new InvalidDataException("Weiyang byte field exceeds bounds");
    private static ushort UShort(int value)=>value is >=0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException("Weiyang short field exceeds bounds");
    private static ImmutableDictionary<byte,string> ParseFloorList(Document doc,string directory)
    {
        string[] tokens=Tokens(Block(doc.Text,"list"));if(tokens.Length!=36)throw new InvalidDataException("Weiyang floor list is incomplete");
        var result=ImmutableDictionary.CreateBuilder<byte,string>();
        foreach(var row in tokens.Chunk(2))
        {byte floor=Byte(Integer(row[0]),1,18);if(!result.TryAdd(floor,PathKey(directory+row[1])))throw new InvalidDataException("Repeated Weiyang floor list key");}
        return result.ToImmutable();
    }
}

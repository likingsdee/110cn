using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Read-only raid declarations. Preparation grants no admission, stage or reward entitlement.</summary>
public sealed class LocalRaidResourceCatalog(PvfResourceProvider resources)
{
    public const string IndexPath="etc/raid/raid.lst";
    private const int Budget=1024*1024;
    private static readonly (ushort Type,string Name)[] Required=[(3,"普雷"),(6,"希洛克"),(7,"奥兹玛")];
    private static readonly (ushort Type,string Name)[] Supported=[(0,"安徒恩"),(1,"卢克"),(2,"超时空漩涡"),(3,"普雷"),(6,"希洛克"),(7,"奥兹玛")];
    private ImmutableArray<Definition> _definitions;
    private readonly object _gate=new();

    public sealed record Cost(uint Item,uint Count);
    public sealed record Dungeon(uint Id,string Path,string Hash);
    public sealed record DungeonReference(uint Id,string NativeBody);
    public sealed record Definition(ushort Type,string Name,string Path,string Hash,string NativeRules,
        byte PhaseCount,byte MaximumMembers,byte MinimumMembers,uint WaitingTown,uint WaitingArea,
        ImmutableArray<uint> WaitingNpcs,ImmutableArray<Cost> EntryCost,ImmutableArray<Cost> SingleEntryCost,
        ImmutableArray<Cost> HardEntryCost,ImmutableArray<uint> PhaseSeconds,uint BreakSeconds,uint StartDelaySeconds,
        uint WeeklyClearCount,ImmutableArray<DungeonReference> DungeonReferences,ImmutableArray<Dungeon> Dungeons)
    {
        public int HardWeeklyClearCount {get;init;}
        public int HardMaximumParties {get;init;}
    }

    public ImmutableArray<Definition> Definitions
    {
        get{lock(_gate)return _definitions.IsDefault?throw new InvalidOperationException("Raid resources must be prepared before querying"): _definitions;}
    }
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_definitions.IsDefault)return _definitions.Length;
            var paths=ReadIndex(resources.ReadText(IndexPath,Budget));
            var dungeons=resources.ReadIndex("dungeon",Budget);
            var frozen=new Dictionary<uint,Dungeon>();
            Dungeon Resolve(uint id,ushort raidType)
            {
                if(frozen.TryGetValue(id,out var dungeon))return dungeon;
                if(!dungeons.Entries.TryGetValue(id,out string? path))
                {
                    if(raidType!=0||!AntonResourceFallbacks.Dungeons.TryGetValue(id,out path))
                        throw new InvalidDataException("Raid dungeon is missing from its native index: "+id);
                }
                // Reading the complete declaration validates the source and byte budget; no maps or monsters are synthesized.
                _=resources.ReadText(path,Budget);
                dungeon=new(id,path,resources.Probe(path).Sha256);frozen.Add(id,dungeon);return dungeon;
            }
            var next=ImmutableArray.CreateBuilder<Definition>(Supported.Length);
            foreach(var (type,name) in Supported)
            {
                if(!paths.TryGetValue(type,out string? path))continue;
                next.Add(Parse(type,name,path,resources.ReadText(path,Budget),resources.Probe(path).Sha256,id=>Resolve(id,type)));
            }
            _definitions=next.ToImmutable();return _definitions.Length;
        }
    }
    internal static ImmutableDictionary<ushort,string> ReadIndex(string text)
    {
        Bounded(text);
        var result=ImmutableDictionary.CreateBuilder<ushort,string>();
        var matches=Regex.Matches(text,@"(\d+)\s+`([^`]+)`");
        string remainder=Regex.Replace(text,@"(\d+)\s+`([^`]+)`","");
        if(!string.IsNullOrWhiteSpace(remainder))throw new InvalidDataException("Raid index has unsupported trailing data");
        foreach(Match row in matches)
        {
            if(!ushort.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort type))
                throw new InvalidDataException("Raid index type exceeds its bound");
            string path=row.Groups[2].Value.Replace('\\','/');
            if(path.StartsWith('/')||path.Contains(':')||path.Split('/').Any(part=>part.Length==0||part is "." or "..")
                ||!path.EndsWith(".etc",StringComparison.OrdinalIgnoreCase)||!result.TryAdd(type,path))
                throw new InvalidDataException("Raid index has a duplicate type or invalid resource path");
        }
        if(result.Count>32||Required.Any(row=>!result.ContainsKey(row.Type)))throw new InvalidDataException("Raid index lacks a requested raid");
        return result.ToImmutable();
    }
    internal static Definition Parse(ushort type,string name,string path,string text,string hash,Func<uint,Dungeon> resolve)
    {
        Bounded(text);
        if(!Supported.Any(row=>row.Type==type)||hash.Length!=64||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Raid declaration has an unsupported type or missing source identity");
        uint phases=One(text,"PHASE MAX");
        uint maximum=type==2&&Values(text,"FIENDWAR MEMBER MAX",false) is [var fwMax]?fwMax:One(text,"RAID MEMBER MAX");
        uint minimum=type==0?1U:type==2&&Values(text,"FIENDWAR START MINIMUM MEMBER",false) is [var fwMin]?fwMin:One(text,"RAID START MINIMUM MEMBER");
        var seconds=Values(text,"PHASE TIME OVER");var waiting=Values(text,"WAITING ROOM");var npcs=Values(text,"WAITING ROOM NPC");
        if(phases is 0 or >16||maximum is 0 or >64||minimum==0||minimum>maximum||seconds.Length!=phases||seconds.Any(value=>value==0)
            ||waiting.Length!=2||waiting[0]==0||waiting[0]>ushort.MaxValue||waiting[1]>byte.MaxValue||npcs.Length!=2||npcs.Any(value=>value==0))
            throw new InvalidDataException("Raid phases, members or waiting room declaration is inconsistent");
        var blocks=Regex.Matches(text,@"(?ims)^\s*\[DUNGEON INFO\]\s*(.*?)^\s*\[/DUNGEON INFO\]");
        int opened=Regex.Matches(text,@"(?im)^\s*\[DUNGEON INFO\]\s*$").Count;
        int closed=Regex.Matches(text,@"(?im)^\s*\[/DUNGEON INFO\]\s*$").Count;
        if(blocks.Count is 0 or >512||opened!=blocks.Count||closed!=blocks.Count)
            throw new InvalidDataException("Raid dungeon declarations are missing, truncated or exceed their bound");
        var references=blocks.Select(block=>new DungeonReference(One(block.Groups[1].Value,"INDEX"),block.Groups[1].Value)).ToImmutableArray();
        if(references.Any(row=>row.Id==0))throw new InvalidDataException("Raid dungeon index must be positive");
        var areaDungeonIds=type==2
            ?Regex.Matches(text,@"(?im)^\s*\[DUNGEON INDEX\]\s*(\d+)")
                .Select(m=>uint.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)?id:0U)
                .Where(id=>id>0)
            :[];
        var dungeons=references.Select(row=>row.Id).Concat(areaDungeonIds).Distinct().Order().Select(id=>
        {
            var dungeon=resolve(id);
            if(dungeon.Id!=id||dungeon.Hash.Length!=64||!dungeon.Hash.All(Uri.IsHexDigit)||string.IsNullOrWhiteSpace(dungeon.Path))
                throw new InvalidDataException("Raid dungeon source differs from its reference");
            return dungeon;
        }).ToImmutableArray();
        var breakSeconds=Values(text,"PHASE BREAK TIME",phases>1);
        if(phases==1&&breakSeconds.IsEmpty)breakSeconds=[0U];
        if(breakSeconds.Length!=1)throw new InvalidDataException("Raid phase break time is ambiguous");
        return new(type,name,path,hash,text,checked((byte)phases),checked((byte)maximum),checked((byte)minimum),waiting[0],waiting[1],npcs,
            Costs(text,"ENTRY COST",true),Costs(text,"SINGLE ENTRY COST",false),Costs(text,"HARD ENTRY COST",false),seconds,
            breakSeconds[0],One(text,"START DELAY TIME"),One(text,"WEEKLY CLEAR COUNT"),references,dungeons)
            {HardWeeklyClearCount=OptionalScalar(text,"HARD WEEKLY CLEAR COUNT"),HardMaximumParties=OptionalScalar(text,"HARD RAID PARTY MAX")};
    }
    private static int OptionalScalar(string text,string tag)
    {
        var values=Values(text,tag,false);
        if(values.IsEmpty)return 0;
        if(values.Length!=1||values[0]==0)throw new InvalidDataException("Raid optional scalar is incomplete or zero: "+tag);
        return checked((int)values[0]);
    }
    private static void Bounded(string text)
    {
        if(text.Length is 0 or >Budget)throw new InvalidDataException("Raid resource exceeds its preparation bound");
    }
    private static ImmutableArray<Cost> Costs(string text,string tag,bool required)
    {
        var values=Values(text,tag,required);
        if(values.Length%2!=0||values.Any(value=>value==0))throw new InvalidDataException("Raid entry cost is incomplete or zero");
        var rows=ImmutableArray.CreateBuilder<Cost>(values.Length/2);
        for(int i=0;i<values.Length;i+=2)rows.Add(new(values[i],values[i+1]));
        return rows.ToImmutable();
    }
    private static uint One(string text,string tag)
    {
        var values=Values(text,tag);
        return values.Length==1?values[0]:throw new InvalidDataException("Raid scalar is incomplete: "+tag);
    }
    private static ImmutableArray<uint> Values(string text,string tag,bool required=true)
    {
        var fields=Regex.Matches(text,@"(?im)^\s*\["+Regex.Escape(tag)+@"\]\s*([^\[]*)");
        if(fields.Count==0&&!required)return [];
        if(fields.Count!=1)throw new InvalidDataException("Raid resource has a missing or duplicate field: "+tag);
        string body=fields[0].Groups[1].Value.Trim();
        var tokens=body.Length==0?[]:body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is 0 or >64)throw new InvalidDataException("Raid field is empty or exceeds its bound: "+tag);
        return tokens.Select(token=>uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
            ?value:throw new InvalidDataException("Raid field has an invalid integer: "+tag)).ToImmutableArray();
    }
}

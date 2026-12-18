using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepares actual source-declared ego victims; never performs resource IO on the shared game owner.</summary>
public static class LocalRaidSharedOzmaPersonalSourceAdapter
{
    public const string SpawnPolicy="SourceDynamicVictimSpawnV1/FixedSourceMobLevel/OrdinaryRank0/NativeEvent10000";
    private const int Budget=1024*1024;
    public static LocalRaidSharedOzmaPersonalBindings Prepare(PvfResourceProvider resources,StageProgram program,
        LocalRaidDungeonCatalog catalog,CancellationToken token=default)
    {
        if(program.RaidType!=7)throw new InvalidDataException("Personal scene adapter requires ordinary Ozma source");
        var index=resources.ReadIndex("monster",Budget);var maps=resources.ReadIndex("map",Budget);
        var objectTypes=new LocalMonsterObjectTypes(resources,index.Entries);var fields=OzmaSanityDefinition.Freeze(program).Fields;
        var victims=ImmutableArray.CreateBuilder<LocalRaidSharedOzmaVictimInput>();
        foreach(string tag in new[]{"EGO IN VICTIM MONSTER INDEX","SPECIAL EGO IN VICTIM MONSTER INDEX"})
        {
            token.ThrowIfCancellationRequested();uint code=checked((uint)fields[tag][0]);
            if(!index.Entries.TryGetValue(code,out string? path))throw new InvalidDataException("Source ego victim is absent from the actual monster index");
            string text=resources.ReadText(path,Budget);var probe=resources.Probe(path);
            if(objectTypes.Lookup(code) is not null)throw new InvalidDataException("Source ego victim is a nonkillable monster-object template");
            var actor=ParseDynamicVictim(code,text,probe.Sha256);
            var dependencies=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase){[path]=probe.Sha256};
            var scripts=Regex.Matches(text,@"`([^`]+\.(?:ai|act))`",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
                .Select(match=>Resolve(path,match.Groups[1].Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(scripts.Length is <2 or >128||!scripts.Any(script=>script.EndsWith(".ai",StringComparison.OrdinalIgnoreCase))
                ||!scripts.Any(script=>script.EndsWith(".act",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Actual victim native AI and action references required");
            foreach(string script in scripts){token.ThrowIfCancellationRequested();dependencies[script]=resources.Probe(script).Sha256;}
            string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SpawnPolicy+"\n"+string.Join('\n',dependencies.Select(pair=>pair.Key.ToLowerInvariant()+":"+pair.Value)))));
            victims.Add(actor with {DefinitionIdentity=identity});
        }
        var prepared=ImmutableArray.CreateBuilder<LocalRaidDungeonDefinition>();var seenMaps=new HashSet<uint>();
        var personal=OzmaDomainDefinition.Freeze(program).Move.Where(row=>program.Mode==LocalRaidMode.Guide?row.RawGate is 2 or 3:row.RawGate is 0 or 1).Select(row=>(uint)row.Map.Value).ToHashSet();
        foreach(var stage in program.Stages)
            foreach(var dungeon in stage.Dungeons)
            {
                token.ThrowIfCancellationRequested();if(!catalog.TryGet(7,program.Mode,stage.WireIndex,checked((uint)dungeon.Id.Value),out var definition))
                    throw new InvalidDataException("Actual Ozma dungeon is not prepared for personal scene binding");
                prepared.Add(definition);
                foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(definition.Layout)).Where(room=>personal.Contains(room.MapId)))
                    if(seenMaps.Add(room.MapId))
                    {
                        if(!maps.Entries.TryGetValue(room.MapId,out string? path))throw new InvalidDataException("Actual ego map is absent from map index");
                        RequireEventPositions(resources.ReadDungeonMapText(path,Budget));
                    }
            }
        return LocalRaidSharedOzmaPersonalBindings.Freeze(program,prepared.ToImmutable(),victims.ToImmutable());
    }
    public static LocalRaidSharedOzmaVictimInput ParseDynamicVictim(uint code,string text,string sourceHash)
    {
        if(text.Length>Budget||sourceHash is not {Length:64}||!sourceHash.All(Uri.IsHexDigit))throw new InvalidDataException("Bounded actual victim text/hash required");
        var levels=Regex.Matches(text,@"(?im)^\s*\[level\]\s*\r?\n([^\r\n]*)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(levels.Count!=1)throw new InvalidDataException("Victim must declare exactly one source level range");
        var values=levels[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(values.Length!=2||!byte.TryParse(values[0],NumberStyles.None,CultureInfo.InvariantCulture,out byte first)||first==0
            ||!byte.TryParse(values[1],NumberStyles.None,CultureInfo.InvariantCulture,out byte last)||last!=first)
            throw new InvalidDataException("SourceDynamicVictimSpawnV1 requires its actual fixed mob level; ranged/missing levels need a separate explicit policy");
        if(Regex.IsMatch(text,@"(?im)^\s*\[monster object type\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))throw new InvalidDataException("Noncreature victim cannot block personal clear");
        // Rank is a documented local dynamic-spawn policy. The source declares code/level/native AI, not a static map rank or APC row.
        return new(new(code,first,0,true){NativeSpawnIndex=10000},sourceHash);
    }
    public static void RequireEventPositions(string text)
    {
        if(text.Length>Budget)throw new InvalidDataException("Personal map text budget exceeded");
        var blocks=Regex.Matches(text,@"^\s*\[event monster position\]\s*\r?\n(.*?)^\s*\[/event monster position\]\s*$",
            RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(blocks.Count!=1)throw new InvalidDataException("Native event-spawn requires exactly one actual map event-position table");
        var values=blocks[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(values.Length is <3 or >768||values.Length%3!=0||values.Any(value=>!short.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Native dynamic victim needs a nonempty bounded actual XYZ event-position table");
    }
    private static string Resolve(string source,string relative)
    {
        var stack=source.Replace('\\','/').Split('/').SkipLast(1).ToList();
        foreach(string part in relative.Replace('\\','/').Split('/'))
        {
            if(part is "" or ".")continue;if(part==".."){if(stack.Count==0)throw new InvalidDataException("Victim source reference escapes archive root");stack.RemoveAt(stack.Count-1);}
            else{if(part.Contains(':'))throw new InvalidDataException("Victim source reference is not an archive path");stack.Add(part);}
        }
        return string.Join('/',stack);
    }
}

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Borrowed read-only resource preparation. The caller owns the
/// verified archive and already prepared layouts. No actor, gameplay, store or
/// provider owner is created or retained.</summary>
public static class SirocoGateSourceAdapter
{
    private const int Budget=1024*1024;
    public static SirocoGateSourceBindings Prepare(PvfResourceProvider shared,StageProgram ordinary,
        StageArchiveIdentity verifiedProviderArchive,LocalRaidDungeonCatalog layouts,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(ordinary?.Source?.Archive is not {} archive||ordinary.RaidType!=6||ordinary.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard)
            ||verifiedProviderArchive is null||archive.Bytes<=0||archive.Bytes!=verifiedProviderArchive.Bytes
            ||archive.Sha256!=verifiedProviderArchive.Sha256)
            throw new InvalidDataException("Gate source requires the same verified Normal/Hard provider archive");
        foreach(var (path,hash) in new[]{(ordinary.Source.RulePath,ordinary.Source.RuleEntrySha256),(ordinary.Source.SymbolPath,ordinary.Source.SymbolEntrySha256)})
        {
            token.ThrowIfCancellationRequested();
            if(shared.Probe(path).Sha256!=hash)throw new InvalidDataException("Gate source rule/symbol differs from the borrowed provider");
        }
        var maps=shared.ReadIndex("map",Budget).Entries;var monsters=shared.ReadIndex("monster",Budget).Entries;
        var actions=new Dictionary<string,SirocoBossResourceEvidence>(StringComparer.Ordinal);
        var inputs=ImmutableArray.CreateBuilder<SirocoGateResourceInput>(4);
        SirocoBossResourceEvidence Evidence(string path)
        {token.ThrowIfCancellationRequested();return new(archive,path,shared.Probe(path).Sha256);}
        uint first=ordinary.Mode==LocalRaidMode.Hard?100000343U:100000231U;
        for(uint dungeon=first;dungeon<first+4;dungeon++)
        {
            token.ThrowIfCancellationRequested();
            if(!layouts.TryGet(6,ordinary.Mode,0,dungeon,out var prepared))throw new InvalidDataException("Gate mode static layout is not already prepared");
            var resource=layouts.AllLayouts.Single(row=>row.RaidType==6&&row.Mode==ordinary.Mode&&row.Stage==0&&row.Dungeon==dungeon);
            var bosses=LocalDungeonNavigation.OrderedRooms(prepared.Layout).SelectMany(room=>room.Monsters.Select((monster,ordinal)=>new{room,monster,ordinal}))
                .Where(row=>row.monster.Type==3).ToArray();
            if(bosses.Length!=1||!maps.TryGetValue(bosses[0].room.MapId,out string? mapPath)
                ||!monsters.TryGetValue(bosses[0].monster.Code,out string? mobPath))
                throw new InvalidDataException("Gate needs one exact indexed static Boss row");
            string mob=shared.ReadText(mobPath,Budget);
            string[] literals=[..References(mob,"proc action",1),..References(mob,"last action",1),..References(mob,"etc action",4)];
            var declared=ImmutableArray.CreateBuilder<SirocoGateActionEvidence>(6);
            foreach(string literal in literals)
            {
                string resolved=SirocoBossFormSourceAdapter.ResolveProcPath(mobPath,literal);
                if(!actions.TryGetValue(resolved,out var evidence))
                {
                    evidence=Evidence(resolved);actions.Add(resolved,evidence);
                }
                declared.Add(new(literal,evidence));
            }
            inputs.Add(new(prepared,Evidence(resource.Path),Evidence(mapPath),Evidence(mobPath),declared.ToImmutable()));
        }
        return SirocoGateSourceBindings.Freeze(ordinary,inputs.ToImmutable(),token,allowDynamicSourceHashes:shared.BudgetPolicy.IsClient110);
    }
    internal static string[] References(string text,string tag,int count)
    {
        string pattern=@"^[\t ]*\["+Regex.Escape(tag)+@"\][\t ]*\r?\n(?<refs>.*?)(?=^[\t ]*\[|\z)";
        var blocks=Regex.Matches(text,pattern,RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        const string quoted=@"`([^`\r\n]+)`";
        var declarations=new List<string[]>();
        foreach(Match block in blocks)
        {
            string body=block.Groups["refs"].Value;
            // Recovery conditions reuse [etc action] for numeric selectors.
            // They are distinct from the quoted resource declaration. Freeze
            // still requires the exact known mob raw hash and six relations.
            if(!body.Contains('`')&&tag.Equals("etc action",StringComparison.OrdinalIgnoreCase))
            {
                string[] selectors=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(selectors.Length is >=1 and <=32&&selectors.All(value=>value.All(char.IsAsciiDigit)))continue;
            }
            var refs=Regex.Matches(body,quoted,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(refs.Count!=count||!string.IsNullOrWhiteSpace(Regex.Replace(body,quoted,"",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))))
                throw new InvalidDataException("Gate mob action declaration has unknown or incomplete data");
            declarations.Add(refs.Select(reference=>reference.Groups[1].Value).ToArray());
        }
        if(declarations.Count!=1)throw new InvalidDataException("Gate mob needs one complete quoted "+tag+" declaration");
        return declarations[0];
    }
}

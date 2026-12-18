using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Reads the PVF world/dungeon monster-card grouping table.  This resource is
/// scoped by world or dungeon, so equal card lists under different scopes are
/// retained as separate declarations.  It is intentionally kept separate from
/// the per-monster independent-drop tables.
/// </summary>
public sealed class LocalAreaMonsterCardGroupingCatalog
{
    public const string ResourcePath="etc/areamonstercardgrouping.etc";
    public const string Policy="AreaMonsterCardGrouping/scoped-world-dungeon-lists;preserve-scope-duplicates;million-trigger/area-weighted-card/v2";
    public const uint ProbabilityScale=1_000_000;
    private const int Budget=1024*1024,MaximumGroups=4096,MaximumItemsPerGroup=4096;

    public sealed record Group(string Scope,uint Index,int BaseDropRatio,
        ImmutableArray<(uint Item,uint Weight)> Items,ImmutableArray<uint> ExcludedDungeonIndexes);
    private readonly ImmutableArray<Group> _groups;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;

    private LocalAreaMonsterCardGroupingCatalog(string source,ImmutableArray<Group> groups,
        ImmutableDictionary<uint,LocalItemTemplate> templates)
    {
        _groups=groups;_templates=templates;
        Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Policy+"\n"+source+"\n"+
            System.Text.Json.JsonSerializer.Serialize(groups)+"\n"+
            System.Text.Json.JsonSerializer.Serialize(templates.OrderBy(pair=>pair.Key)))));
    }

    public string Hash {get;}
    public ImmutableArray<Group> Groups=>_groups;
    public int GroupCount=>_groups.Length;
    public int ItemCount=>_groups.SelectMany(group=>group.Items).Select(pair=>pair.Item).Distinct().Count();
    public ImmutableHashSet<uint> ItemIds=>_groups.SelectMany(group=>group.Items).Select(pair=>pair.Item).ToImmutableHashSet();

    public static LocalAreaMonsterCardGroupingCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        string source=resources.ReadText(ResourcePath,Budget);
        var parsed=Parse(source);
        uint[] ids=parsed.ItemIds.Order().ToArray();
        items.Prepare(ids);
        var templates=ids.ToImmutableDictionary(id=>id,id=>items.Get(id)
            ??throw new InvalidDataException("Area monster-card template is unavailable: "+id));
        if(templates.Any(pair=>pair.Value.Kind!=LocalItemKind.Stackable||!pair.Value.MonsterCard
            ||!LocalItemRules.ValidTemplate(pair.Value)))
            throw new InvalidDataException("Area monster-card grouping contains a non-native monster-card template");
        return new(source,parsed.Groups,templates);
    }

    public static LocalAreaMonsterCardGroupingCatalog Parse(string source)
    {
        if(source.Length>Budget)throw new InvalidDataException("Area monster-card grouping exceeds its bounded parser");
        string[] tokens=Regex.Matches(source, @"\G\s*(\[[^\]\r\n]+\]|-?\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            .Select(match=>match.Groups[1].Value).ToArray();
        int consumed=0;
        var matches=Regex.Matches(source, @"\G\s*(\[[^\]\r\n]+\]|-?\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if(matches.Count!=0)consumed=matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(source[consumed..]))throw new InvalidDataException("Area monster-card grouping contains an invalid token");
        int cursor=0;
        string Peek()=>cursor<tokens.Length?tokens[cursor]:throw new InvalidDataException("Area monster-card grouping is truncated");
        void Tag(string expected){if(Peek()!=expected)throw new InvalidDataException("Area monster-card grouping tag mismatch: "+expected);cursor++;}
        int Number()
        {
            if(!int.TryParse(Peek(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Area monster-card grouping integer is malformed");
            cursor++;return value;
        }
        ImmutableArray<(uint Item,uint Weight)> Items()
        {
            var result=ImmutableArray.CreateBuilder<(uint,uint)>();
            while(Peek()!="[/card item list]")
            {
                int item=Number(),weight=Number();
                if(item<=0||weight<=0||result.Count>=MaximumItemsPerGroup)
                    throw new InvalidDataException("Area monster-card list is invalid");
                result.Add(((uint)item,(uint)weight));
            }
            Tag("[/card item list]");
            if(result.Count==0)throw new InvalidDataException("Area monster-card list is empty");
            return result.ToImmutable();
        }
        ImmutableArray<uint> Excluded()
        {
            var result=ImmutableArray.CreateBuilder<uint>();
            while(Peek()!="[/exclude dungeon index]")
            {
                int value=Number();
                if(value<=0||result.Count>=MaximumItemsPerGroup)throw new InvalidDataException("Area exclusion list is invalid");
                result.Add((uint)value);
            }
            Tag("[/exclude dungeon index]");return result.ToImmutable();
        }
        var groups=ImmutableArray.CreateBuilder<Group>();var seen=new HashSet<(string,uint)>();
        Tag("[monster card group]");
        foreach((string Section,string Entry,string Close) in new[]{("[worlds]","[world]","[/worlds]"),("[dungeons]","[dungeon]","[/dungeons]")})
        {
            Tag(Section);
            while(Peek()!=Close)
            {
                Tag(Entry);uint index=0;int baseRatio=0;var items=ImmutableArray<(uint,uint)>.Empty;var excluded=ImmutableArray<uint>.Empty;
                bool hasIndex=false,hasBase=false,hasItems=false;
                while(Peek()!=((Entry=="[world]")?"[/world]":"[/dungeon]"))
                {
                    string tag=Peek();cursor++;
                    switch(tag)
                    {
                        case "[index]":index=checked((uint)Number());hasIndex=true;break;
                        case "[base drop ratio]":baseRatio=Number();if(baseRatio<0||baseRatio>ProbabilityScale)throw new InvalidDataException("Area base drop ratio is outside the million-scale range");hasBase=true;break;
                        case "[card item list]":items=Items();hasItems=true;break;
                        case "[exclude dungeon index]":excluded=Excluded();break;
                        default:throw new InvalidDataException("Unknown area monster-card grouping tag: "+tag);
                    }
                }
                Tag(Entry=="[world]"?"[/world]":"[/dungeon]");
                if(!hasIndex||!hasBase||!hasItems||index==0||!seen.Add((Entry,index)))
                    throw new InvalidDataException("Area monster-card grouping scope is incomplete or repeated");
                groups.Add(new(Entry[1..^1],index,baseRatio,items,excluded));
                if(groups.Count>MaximumGroups)throw new InvalidDataException("Area monster-card grouping exceeds its group capacity");
            }
            Tag(Close);
        }
        Tag("[/monster card group]");
        if(cursor!=tokens.Length)throw new InvalidDataException("Area monster-card grouping has trailing data");
        return new(source,groups.ToImmutable(),ImmutableDictionary<uint,LocalItemTemplate>.Empty);
    }

    public ImmutableHashSet<uint> ItemIdsForScope(string scope,uint index)
        =>_groups.Where(group=>group.Scope==scope&&group.Index==index)
            .SelectMany(group=>group.Items).Select(pair=>pair.Item).ToImmutableHashSet();

    /// <summary>
    /// Binds the parsed area groups to the already prepared PVF card templates.
    /// The normal provider path uses Prepare; this overload keeps the parser and
    /// the actual weighted roll independently testable without a second PVF scan.
    /// </summary>
    public static LocalAreaMonsterCardGroupingCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates)
    {
        var parsed=Parse(source);
        var bound=templates.ToImmutableDictionary(template=>template.TemplateId);
        foreach(uint id in parsed.ItemIds)
            if(!bound.TryGetValue(id,out var template)||template.Kind!=LocalItemKind.Stackable
                ||!template.MonsterCard||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Area monster-card template is unavailable or invalid: "+id);
        return new(source,parsed.Groups,bound);
    }

    /// <summary>Rolls one area-card trigger for the current monster death.</summary>
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {} definition)
            throw new InvalidDataException("Area monster-card roll requires a prepared run definition");
        Group? group=FindGroup(definition);
        if(group is null||Excluded(group,definition))return [];
        var random=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        if(random.Next(ProbabilityScale)>=(ulong)group.BaseDropRatio)return [];
        ulong total=0;
        foreach(var item in group.Items)total=checked(total+item.Weight);
        ulong weighted=random.Next(total);
        foreach(var item in group.Items)
        {
            if(weighted<item.Weight)
            {
                if(!_templates.TryGetValue(item.Item,out var template))
                    throw new InvalidDataException("Area monster-card template is not prepared: "+item.Item);
                return [new LocalDungeonDropReward(0,template){StackCount=1}];
            }
            weighted-=item.Weight;
        }
        throw new InvalidDataException("Area monster-card weights are inconsistent");
    }

    private Group? FindGroup(LocalDungeonDefinition definition)
    {
        var direct=_groups.FirstOrDefault(group=>group.Scope=="dungeon"&&group.Index==definition.Id);
        if(direct is not null)return direct;
        uint? world=definition.Id switch
        {
            // The ordinary Ghent entry is backed by the native world49 card
            // pool; selector gate183 is a world-map navigation gate, not the
            // area-card scope stored in areamonstercardgrouping.etc.
            100000002=>49,
            _ when LocalFarmingDungeonRules.Supported(definition.Id)=>(uint)LocalFarmingDungeonRules.Gate(definition.Id),
            _=>null
        };
        return world is {} index?_groups.FirstOrDefault(group=>group.Scope=="world"&&group.Index==index):null;
    }

    private static bool Excluded(Group group,LocalDungeonDefinition definition)
    {
        if(group.ExcludedDungeonIndexes.IsEmpty)return false;
        // The native list stores a dungeon id followed by maze indexes. A
        // lone id is also treated as an exclusion for every maze variant.
        for(int at=0;at<group.ExcludedDungeonIndexes.Length;)
        {
            uint dungeon=group.ExcludedDungeonIndexes[at++];
            if(dungeon!=definition.Id)
            {
                while(at<group.ExcludedDungeonIndexes.Length
                    &&group.ExcludedDungeonIndexes[at] is not (>=1 and <=255))at++;
                while(at<group.ExcludedDungeonIndexes.Length
                    &&group.ExcludedDungeonIndexes[at] is >=1 and <=255)at++;
                continue;
            }
            if(at==group.ExcludedDungeonIndexes.Length)return true;
            bool hasMaze=false;
            while(at<group.ExcludedDungeonIndexes.Length
                &&group.ExcludedDungeonIndexes[at] is >=1 and <=255)
            {
                hasMaze=true;
                if(group.ExcludedDungeonIndexes[at++]==definition.MazeIndex)return true;
            }
            if(!hasMaze)return true;
        }
        return false;
    }
}

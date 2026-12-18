using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Global monster-card declarations. This is deliberately separate from
// independent_drop.etc, ordinary equipment drops, and area card grouping.
// The 100-version compatibility policy uses a million-point roll for every
// direct/list entry; PVF supplies five difficulty probabilities, four party
// attempt counts, a result cap and weighted list contents. The N9 loader
// confirms the 4+1 field shape; solo sampling follows older-server evidence.
public sealed class LocalIndependentCardDropCatalog
{
    public const int ProbabilityDenominator=1_000_000;
    public const string Policy="IndependentDropCard/all-records;monster-owner-only;flag3-direct;flag4-weighted-list;million-denominator;independent-level-bounds;solo-attempts-then-cap-reference;per-hit-list-selection;per-record-stack-coalescing;over-denominator-threshold-retained;complete-template-acquisition;retained-zero-list-weights/v5";
    private sealed record Entry(byte OwnerKind,uint Monster,uint Item,ImmutableArray<int> Probabilities,ImmutableArray<int> AttemptsByPartySize,int ResultLimit,
        int LevelMin,int LevelMax,int Difficulty,byte Flag,ImmutableArray<(uint Item,uint Weight)> List);
    private sealed record Snapshot(string Hash,ImmutableDictionary<uint,ImmutableArray<Entry>> Entries,
        ImmutableDictionary<uint,LocalItemTemplate> Templates,ImmutableHashSet<uint> AreaReferencedItems);
    private readonly Snapshot _snapshot;
    public string Hash=>_snapshot.Hash;
    public int EntryCount=>_snapshot.Entries.Values.Sum(value=>value.Length);
    public int TemplateCount=>_snapshot.Templates.Count;
    public int AreaReferenceCount=>_snapshot.Entries.Values.SelectMany(value=>value)
        .Count(entry=>entry.Item>0&&_snapshot.AreaReferencedItems.Contains(entry.Item)&&entry.Probabilities.All(value=>value==0));
    private LocalIndependentCardDropCatalog(Snapshot snapshot)=>_snapshot=snapshot;

    public static LocalIndependentCardDropCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items,
        IReadOnlySet<uint>? areaReferencedItems=null)
    {
        string source=resources.ReadText("etc/independent_drop_card.etc",1024*1024);
        var parsed=Parse(source);
        var ids=parsed.SelectMany(pair=>pair.Value)
            .SelectMany(entry=>entry.Flag==4?entry.List.Where(value=>value.Weight>0).Select(value=>value.Item):[entry.Item])
            .Where(id=>id>0).Distinct().Order().ToArray();
        items.Prepare(ids);
        var templates=ids.ToImmutableDictionary(id=>id,id=>items.Get(id)
            ??throw new InvalidDataException("Monster-card independent drop template is unavailable: "+id));
        if(templates.Any(pair=>pair.Value.Kind!=LocalItemKind.Stackable||!pair.Value.MonsterCard
            ||!LocalItemRules.ValidTemplate(pair.Value)))
            throw new InvalidDataException("Independent card table contains a non-native monster-card template");
        string identity=Policy+"\n"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))+"\n"
            +System.Text.Json.JsonSerializer.Serialize(parsed.OrderBy(pair=>pair.Key))+"\ntemplates:"
            +System.Text.Json.JsonSerializer.Serialize(templates.OrderBy(pair=>pair.Key));
        var area=areaReferencedItems?.ToImmutableHashSet()??ImmutableHashSet<uint>.Empty;
        identity+="\narea:"+string.Join(',',area.Order());
        return new(new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),parsed,templates,area));
    }

    public static LocalIndependentCardDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates,
        IReadOnlySet<uint>? areaReferencedItems=null)
    {
        var parsed=Parse(source);var catalog=templates.ToImmutableDictionary(value=>value.TemplateId);
        var ids=parsed.SelectMany(pair=>pair.Value).SelectMany(entry=>entry.Flag==4?entry.List.Select(value=>value.Item):[entry.Item])
            .Where(id=>id>0).Distinct().ToHashSet();
        var required=parsed.SelectMany(pair=>pair.Value)
            .SelectMany(entry=>entry.Flag==4?entry.List.Where(value=>value.Weight>0).Select(value=>value.Item):[entry.Item])
            .Where(id=>id>0).Distinct();
        if(catalog.Keys.Any(id=>!ids.Contains(id))||required.Any(id=>!catalog.ContainsKey(id))
            ||catalog.Values.Any(template=>template.Kind!=LocalItemKind.Stackable||!template.MonsterCard||!LocalItemRules.ValidTemplate(template)))
            throw new InvalidDataException("Synthetic independent card templates do not match the complete table");
        string identity=Policy+"\n"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))+"\n"
            +System.Text.Json.JsonSerializer.Serialize(parsed.OrderBy(pair=>pair.Key))+"\ntemplates:"
            +System.Text.Json.JsonSerializer.Serialize(catalog.OrderBy(pair=>pair.Key));
        var area=areaReferencedItems?.ToImmutableHashSet()??ImmutableHashSet<uint>.Empty;
        identity+="\narea:"+string.Join(',',area.Order());
        return new(new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),parsed,catalog,area));
    }

    private static ImmutableDictionary<uint,ImmutableArray<Entry>> Parse(string source)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("Independent card resource exceeds its bounded parser");
        var matches=Regex.Matches(source,@"\G\s*(\[[^\]\r\n]+\]|-?\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(source[consumed..]))throw new InvalidDataException("Independent card token is malformed");
        string[] tokens=matches.Select(match=>match.Groups[1].Value).ToArray();int cursor=0;
        string Peek()=>cursor<tokens.Length?tokens[cursor]:throw new InvalidDataException("Independent card resource is truncated");
        void Tag(string expected){if(Peek()!=expected)throw new InvalidDataException("Independent card tag mismatch: "+expected);cursor++;}
        int Number()
        {
            if(!int.TryParse(Peek(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Independent card integer is malformed");
            cursor++;return value;
        }
        ImmutableArray<(uint Item,uint Weight)> WeightedList()
        {
            var result=ImmutableArray.CreateBuilder<(uint,uint)>();
            while(Peek()!="[/list]")
            {
                int item=Number(),weight=Number();
                if(item<=0||weight<0||result.Count>=4096)throw new InvalidDataException("Independent card list is invalid");
                result.Add(((uint)item,(uint)weight));
            }
            Tag("[/list]");if(result.Count==0)throw new InvalidDataException("Independent card list is empty");
            return result.ToImmutable();
        }
        var rows=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<Entry>>();
        Tag("[independent drop]");int count=0;
        while(Peek()!="[/independent drop]")
        {
            if(++count>4096)throw new InvalidDataException("Independent card entry capacity exceeded");
            int[] row=new int[17];for(int i=0;i<row.Length;i++)row[i]=Number();
            if(row[0] is not (0 or 1)||row[1]<=0||row[2]<0||row.Skip(3).Take(12).Any(value=>value<0)
                ||row[15] is <-1 or >4||row[16] is not (3 or 4))
                throw new InvalidDataException("Independent card entry header is unsupported");
            var list=ImmutableArray<(uint,uint)>.Empty;
            if(row[16]==4){Tag("[list]");list=WeightedList();if(row[2]!=0)throw new InvalidDataException("Independent card list entry must have item zero");}
            if(row[16]==3&&(row[2]==0||list.Length!=0))throw new InvalidDataException("Independent card direct entry is malformed");
            var entry=new Entry((byte)row[0],(uint)row[1],(uint)row[2],row.Skip(3).Take(5).ToImmutableArray(),row.Skip(8).Take(4).ToImmutableArray(),row[12],row[13],row[14],row[15],checked((byte)row[16]),list);
            rows[entry.Monster]=rows.TryGetValue(entry.Monster,out var prior)?prior.Add(entry):[entry];
        }
        Tag("[/independent drop]");
        if(cursor!=tokens.Length)throw new InvalidDataException("Independent card resource has trailing data");
        return rows.ToImmutable();
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(!_snapshot.Entries.TryGetValue(monster.Code,out var entries))return [];
        var definition=run.Definition??throw new InvalidDataException("Independent card roll requires a dungeon definition");
        if(monster.AiScriptIndex is not null||run.PartyMemberCount!=1)return [];
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(run.RunId==Guid.Empty||index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Independent card actor does not match the current room");
        var random=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,_snapshot.Hash);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var entry in entries)
        {
            if(entry.OwnerKind!=0)continue;
            if(entry.Item>0&&_snapshot.AreaReferencedItems.Contains(entry.Item)
                &&entry.Probabilities.All(value=>value==0))continue;
            if(entry.LevelMin>0&&monster.Level<entry.LevelMin||entry.LevelMax>0&&monster.Level>entry.LevelMax)continue;
            if(entry.Difficulty>=0&&entry.Difficulty!=definition.Difficulty)continue;
            int probability=entry.Probabilities[difficulty];
            int attempts=entry.AttemptsByPartySize[0],cap=entry.ResultLimit;
            if(probability<=0||attempts<=0||cap<=0||attempts>ushort.MaxValue||cap>ushort.MaxValue)continue;
            int hits=0;
            for(int attempt=0;attempt<attempts;attempt++)
                if(random.Next(ProbabilityDenominator)<LocalStormLaneRules.ItemChance(run,(ulong)probability,ProbabilityDenominator))hits++;
            int quantity=Math.Min(hits,cap);
            if(quantity==0)continue;
            if(entry.Flag==3)
            {
                var direct=_snapshot.Templates[entry.Item];
                result.Add(new(0,direct){StackCount=checked((uint)quantity),PvfDungeonReward=direct.PvfGiftItem});
                continue;
            }
            ulong total=0;foreach(var pair in entry.List)total=checked(total+pair.Weight);
            if(total==0)continue; // A disabled weighted pool cannot draw or grant a direct fallback.
            var stackIndices=new Dictionary<uint,int>();
            for(int hit=0;hit<quantity;hit++)
            {
                ulong draw=random.Next(total);uint item=0;
                foreach(var pair in entry.List)
                {if(draw<pair.Weight){item=pair.Item;break;}draw-=pair.Weight;}
                if(item==0)throw new InvalidDataException("Independent card list selection produced no item");
                var template=_snapshot.Templates[item];
                // Draw separately, then merge equal stacks within this row.
                // Prepared acquisition metadata and duplicate rows stay intact.
                if(stackIndices.TryGetValue(item,out int slot))
                    result[slot]=result[slot] with {StackCount=result[slot].StackCount+1};
                else
                {stackIndices.Add(item,result.Count);result.Add(new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem});}
            }
        }
        return result.ToImmutable();
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Server-side snapshot of <c>etc/independent_drop.etc</c>.
///
/// The million-point denominator for direct/inline records (flag 0, 1 and 5)
/// is a confirmed rule. External/direct records (flag 2) retain the previously
/// specified 100,000,000-point roll; the paired PVF has no flag 2 records.
/// A matching flag 5 replaces only its own base list
/// for its challenge dungeon under the authorized recovery policy;
/// that replacement interpretation is separate from the confirmed denominator.
/// The PVF remains the source of rows, quantities, conditions and list weights.
/// </summary>
public sealed partial class LocalIndependentDropCatalog
{
    public const uint InlineProbabilityDenominator=1_000_000;
    public const uint ExternalProbabilityDenominator=100_000_000;
    public const string Policy="PVFIndependentDrops/complete-direct-creation-copy-reference;solo-attempts-then-cap-reference;per-hit-list-selection;per-record-stack-coalescing;typed-mon-and-aic-owners;direct-event-items-deferred;flag1-million;flag2-hundred-million;flag5-record-local-base-and-challenge-replacement;flag1-independent;complete-candidate-weights;ordinary-intact-acquisition;death-frozen-lifetime;resource-action-sources;over-denominator-threshold-retained;independent-level-bounds;eligible-replacement;qualified-aic-owner;event-aic-outcomes-deferred;retained-zero-list-weights/v13";

    private sealed record Candidate(uint Item,uint Weight);
    private sealed record Entry(byte OwnerKind,uint Monster,uint DirectItem,
        ImmutableArray<uint> Probabilities,ImmutableArray<uint> AttemptsByPartySize,uint ResultLimit,
        byte LevelMin,byte LevelMax,sbyte Difficulty,byte Flag,
        ImmutableArray<Candidate> Main,ImmutableHashSet<uint> DungeonConditions,
        ImmutableArray<Candidate> Replacement);
    private sealed record Resource(string Hash,int RecordCount,ImmutableArray<Entry> Entries);

    private readonly ImmutableDictionary<(byte Owner,uint Code),ImmutableArray<Entry>> _entries;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    private readonly ImmutableHashSet<uint> _allowedDirectItems;
    private readonly ImmutableHashSet<uint> _allowedApcItems;
    private readonly ImmutableHashSet<uint> _allowedApcSources;
    private readonly bool _isClient110;
    public string Hash {get;}
    public int RecordCount {get;}
    public int TemplateCount=>_templates.Count;
    public int SupportedRecordCount=>_entries.Values.Sum(rows=>rows.Length);
    public int MonsterRecordCount=>_entries.Where(pair=>pair.Key.Owner==0).Sum(pair=>pair.Value.Length);
    public int ApcRecordCount=>_entries.Where(pair=>pair.Key.Owner==1).Sum(pair=>pair.Value.Length);
    /// <summary>
    /// Returns whether the frozen PVF snapshot contains at least one row with
    /// supported grammar and scale, even if its item templates are unavailable.
    /// Boss-specific equipment rows use the
    /// same source table; the caller uses this bit to avoid running a second
    /// compatibility pool for a row that is already represented here.
    /// </summary>
    public bool HasSupportedEntries(uint monster)=>_entries.ContainsKey((0,monster));
    public bool HasSupportedEntries(uint code,bool apc)=>apc
        ?_allowedApcSources.Contains(code)&&_entries.ContainsKey((1,code)):HasSupportedEntries(code);

    private LocalIndependentDropCatalog(string hash,Resource resource,
        ImmutableDictionary<(byte Owner,uint Code),ImmutableArray<Entry>> entries,
        ImmutableDictionary<uint,LocalItemTemplate> templates,ImmutableHashSet<uint> allowedDirectItems,
        ImmutableHashSet<uint> allowedApcItems,ImmutableHashSet<uint> allowedApcSources,bool isClient110=false)
    {
        Hash=hash;RecordCount=resource.RecordCount;_entries=entries;_templates=templates;_allowedDirectItems=allowedDirectItems;
        _allowedApcItems=allowedApcItems;_allowedApcSources=allowedApcSources;_isClient110=isClient110;
    }

    public static LocalIndependentDropCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        string source=resources.ReadText("etc/independent_drop.etc",isClient110?resources.BudgetPolicy.MaxScriptBytes:1024*1024);
        var external=new ExternalListReader(resources);
        var resource=Read(source,external.Resolve);
        var ids=resource.Entries.SelectMany(entry=>entry.Main.Concat(entry.Replacement).Where(row=>row.Weight>0).Select(row=>row.Item))
            .Concat(resource.Entries.Where(entry=>entry.Flag is 0 or 2&&entry.Main.IsEmpty).Select(entry=>entry.DirectItem))
            .Where(id=>id>0).Distinct().Order().ToArray();
        // Event-owned direct materials need their own event qualification.
        // Reading a shared monster row must not silently activate an event.
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var allowedDirect=resource.Entries.Where(entry=>entry.Flag==0)
            .Select(entry=>entry.DirectItem).Where(id=>UnclaimedDirectItem(id)
                &&(stackable.TryGetValue(id,out var path)||equipment.TryGetValue(id,out path))
                &&!path.Replace('\\','/').Split('/').Contains("event",StringComparer.OrdinalIgnoreCase))
            .ToImmutableHashSet();
        var existingIds=resource.Entries.Where(entry=>entry.Flag!=0)
            .SelectMany(entry=>entry.Main.Concat(entry.Replacement).Select(row=>row.Item)
                .Concat(entry.Flag==2&&entry.Main.IsEmpty?[entry.DirectItem]:[])).ToHashSet();
        var templates=LocalMonsterDropItemTemplates.Prepare(resources,items,ids.Where(id=>allowedDirect.Contains(id)||existingIds.Contains(id)));
        var apcCodes=resource.Entries.Where(entry=>entry.OwnerKind==1).Select(entry=>entry.Monster).Distinct().ToArray();
        var aics=apcCodes.Length==0?ImmutableDictionary<long,string>.Empty:resources.ReadIndex("aicharacter",1024*1024).Entries;
        var allowedApcSources=apcCodes.Where(id=>aics.TryGetValue(id,out var path)
            &&!path.Replace('\\','/').Split('/').Contains("event",StringComparer.OrdinalIgnoreCase)).ToImmutableHashSet();
        var allowedApcItems=resource.Entries.Where(entry=>entry.OwnerKind==1)
            .SelectMany(entry=>entry.Main.Concat(entry.Replacement).Select(row=>row.Item).Append(entry.DirectItem)).Where(id=>id>0)
            .Where(id=>(stackable.TryGetValue(id,out var path)||equipment.TryGetValue(id,out path))
                &&!path.Replace('\\','/').Split('/').Contains("event",StringComparer.OrdinalIgnoreCase)).ToImmutableHashSet();
        return Create(resource,templates,allowedDirect,allowedApcItems,allowedApcSources,isClient110);
    }

    public static LocalIndependentDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates,
        IReadOnlyDictionary<uint,(string Text,string Hash)>? externalLists=null,bool isClient110=false)
    {
        var resource=Read(source,id=>externalLists is not null&&externalLists.TryGetValue(id,out var list)?list
            :throw new InvalidDataException("Independent-drop external list is absent: "+id));
        var catalog=templates.ToImmutableDictionary(template=>template.TemplateId);
        var ids=resource.Entries.SelectMany(entry=>entry.Main.Concat(entry.Replacement).Select(row=>row.Item))
            .Concat(resource.Entries.Where(entry=>entry.Flag is 0 or 2&&entry.Main.IsEmpty).Select(entry=>entry.DirectItem))
            .Where(id=>id>0).Distinct().ToHashSet();
        if(catalog.Keys.Any(id=>!ids.Contains(id)))
            throw new InvalidDataException("Independent-drop template is outside the selected source");
        return Create(resource,catalog,resource.Entries.Where(entry=>entry.Flag==0)
            .Select(entry=>entry.DirectItem).Where(UnclaimedDirectItem).ToImmutableHashSet(),catalog.Keys.ToImmutableHashSet(),
            resource.Entries.Where(entry=>entry.OwnerKind==1).Select(entry=>entry.Monster).ToImmutableHashSet(),isClient110);
    }

    // These exact independent rows already belong to the awakening-material
    // owner and its proof. Do not sample the same PVF declaration a second time.
    private static bool UnclaimedDirectItem(uint id)=>id>0&&!LocalAwakeningMaterialDropCatalog.PrepareIds.Contains(id);

    private static LocalIndependentDropCatalog Create(Resource resource,
        ImmutableDictionary<uint,LocalItemTemplate> templates,ImmutableHashSet<uint> allowedDirectItems,
        ImmutableHashSet<uint> allowedApcItems,ImmutableHashSet<uint> allowedApcSources,bool isClient110=false)
    {
        if(templates.Any(pair=>!LocalMonsterDropItemTemplates.Supported(pair.Value,allowCommonInventory:isClient110)))
            throw new InvalidDataException("Independent-drop template is invalid");
        // Template availability must not change the PVF lottery. Keep every
        // weight and row, including an entirely unavailable replacement pool:
        // Roll returns no item for such a selection instead of renormalizing,
        // falling through to DirectItem, or re-enabling another Boss pool.
        // The leading field distinguishes MON(0) from AIC(1), not enabled vs
        // disabled. A coincident numeric APC id must not reward a normal mob.
        var byMonster=resource.Entries.GroupBy(entry=>(Owner:entry.OwnerKind,Code:entry.Monster))
            .ToImmutableDictionary(group=>group.Key,group=>group.ToImmutableArray());
        string identity=Policy+"\n"+resource.Hash+"\n"
            +JsonSerializer.Serialize(resource.Entries.OrderBy(entry=>entry.Monster).ThenBy(entry=>entry.Flag))+"\n"
            +JsonSerializer.Serialize(templates.OrderBy(pair=>pair.Key))+"\n"
             +JsonSerializer.Serialize(allowedDirectItems.Order())+"\nAIC-items:"+JsonSerializer.Serialize(allowedApcItems.Order())
            +"\nAIC-sources:"+JsonSerializer.Serialize(allowedApcSources.Order())
            +(isClient110?"\nClient110Rate:x3":"");
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),resource,
            byMonster,templates,allowedDirectItems,allowedApcItems,allowedApcSources,isClient110);
    }

    private static Resource Read(string source,Func<uint,(string Text,string Hash)> resolveExternal)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("Independent-drop resource exceeds its bounded parser");
        var matches=Regex.Matches(source,@"\G\s*(\[[^\]\r\n]+\]|-?\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(source[consumed..]))throw new InvalidDataException("Independent-drop token is malformed");
        string[] tokens=matches.Select(match=>match.Groups[1].Value).ToArray();int cursor=0,records=0;
        var externalIdentity=new StringBuilder();
        var externalLists=new Dictionary<uint,(ImmutableArray<Candidate> Entries,string Identity)>();
        string Peek()=>cursor<tokens.Length?tokens[cursor]:throw new InvalidDataException("Independent-drop resource is truncated");
        void Tag(string expected){if(Peek()!=expected)throw new InvalidDataException("Independent-drop tag mismatch: "+expected);cursor++;}
        int Number()
        {
            if(!int.TryParse(Peek(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Independent-drop integer is malformed");
            cursor++;return value;
        }
        int rowMonster=0,rowItem=0,rowFlag=0;
        ImmutableArray<Candidate> Pool(string close)
        {
            var rows=ImmutableArray.CreateBuilder<Candidate>();
            while(Peek()!=close)
            {
                int id=Number(),weight=Number();
                // The matched N9 loader stores zero weights in its list.
                // Retain those declarations without preparing their items;
                // an all-zero pool is a frozen empty outcome, not no list.
                if(id<=0||weight<0)continue;
                if(rows.Count>=4096)
                    throw new InvalidDataException($"Independent-drop list is invalid (monster={rowMonster}, item={rowItem}, flag={rowFlag}, id={id}, weight={weight})");
                rows.Add(new((uint)id,(uint)weight));
            }
            Tag(close);if(rows.Count==0)throw new InvalidDataException("Independent-drop list is empty");
            return rows.ToImmutable();
        }
        Tag("[independent drop]");var rows=new List<Entry>();
        while(Peek()!="[/independent drop]")
        {
            if(++records>4096)throw new InvalidDataException("Independent-drop record capacity exceeded");
            int[] header=new int[17];for(int index=0;index<header.Length;index++)header[index]=Number();
            rowMonster=header[1];rowItem=header[2];rowFlag=header[16];
            byte flag=header[16] is 1 or 2 or 5?(byte)header[16]:(byte)0;
            if(header[0] is not (0 or 1)||header[1]<=0||header.Skip(3).Take(10).Any(value=>value<0)
                ||header[2]<0||header[13] is <0 or >255||header[14] is <0 or >255
                ||header[15] is <-1 or >4||header[16] is not (0 or 1 or 2 or 5))
                throw new InvalidDataException("Independent-drop header is unsupported");
            // Flag0 is a direct item record, not a disabled row. Zero chance
            // or zero attempts/cap disables that result, independently of flag.
            // Preserve each nonnegative PVF threshold. Under the explicitly
            // selected denominator policy, a threshold at/above the denominator
            // always passes the single draw; it is not an absent record or extra
            // draw count. Other difficulty columns and quantities remain intact.
            var main=ImmutableArray<Candidate>.Empty;var replacement=ImmutableArray<Candidate>.Empty;
            if(header[16] is 1 or 5)
            {Tag("[list]");main=Pool("[/list]");}
            else if(header[16]==2 && Peek()=="[list]")
            {
                // Native05B08CC5 reads reference IDs, then scans external
                // records. It does not consume item/weight pairs here.
                Tag("[list]");var expanded=ImmutableArray.CreateBuilder<Candidate>();int references=0;
                while(Peek()!="[/list]")
                {
                    int id=Number();if(id<0||++references>256)throw new InvalidDataException("Independent-drop external references exceed bounds");
                    if(!externalLists.TryGetValue((uint)id,out var list))
                    {
                        var file=resolveExternal((uint)id);
                        list=(ReadExternalList(file.Text,file.Hash),file.Hash+"|"
                            +Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.Text))));
                        externalLists.Add((uint)id,list);
                    }
                    var entries=list.Entries;
                    if(expanded.Count+entries.Length>4096)throw new InvalidDataException("Independent-drop expanded list exceeds capacity");
                    expanded.AddRange(entries);
                    externalIdentity.Append(id).Append('|').Append(list.Identity).Append('\n');
                }
                Tag("[/list]");if(references==0)throw new InvalidDataException("Independent-drop external reference list is empty");
                main=expanded.ToImmutable();
            }
            var conditions=ImmutableHashSet<uint>.Empty;
            if(header[16]==5)
            {
                Tag("[replace list]");Tag("[dungeon condition]");
                int count=Number();if(count is <1 or >256)throw new InvalidDataException("Independent-drop replacement condition count is invalid");
                var ids=ImmutableHashSet.CreateBuilder<uint>();
                for(int index=0;index<count;index++){int id=Number();if(id<=0)throw new InvalidDataException("Independent-drop replacement dungeon is invalid");ids.Add((uint)id);}
                if(Number()!=1||Number()!=2)throw new InvalidDataException("Independent-drop replacement condition mode changed");
                replacement=Pool("[/replace list]");conditions=ids.ToImmutable();
            }
            if(header[16] is 0 or 1 or 2 or 5)
            {
                if(header[16]==2&&main.IsEmpty&&header[2]==0)throw new InvalidDataException("Independent-drop external entry has no item or list");
                rows.Add(new((byte)header[0],(uint)header[1],(uint)header[2],header.Skip(3).Take(5).Select(value=>(uint)value).ToImmutableArray(),
                    header.Skip(8).Take(4).Select(value=>(uint)value).ToImmutableArray(),(uint)header[12],(byte)header[13],(byte)header[14],(sbyte)header[15],flag,
                    main,conditions,replacement));
            }
        }
        Tag("[/independent drop]");if(cursor!=tokens.Length)throw new InvalidDataException("Independent-drop trailing data");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        if(externalIdentity.Length!=0)hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "IndependentExternalLists/v1;native-reference-id-expansion;ordered-repeated-references;retained-weights\n"+hash+"\n"+externalIdentity)));
        return new(hash,records,rows.ToImmutableArray());
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>Roll(run,actor,monster,null);

    // The enclosing ground owner freezes generation parameters in its rule
    // identity. Keep independent chance/list draws separate from creation.
    internal ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,
        LocalDungeonEquipmentGenerationParameters? generation)
    {
        bool apc=monster.AiScriptIndex is not null;
        if(apc&&(!LocalDungeonApcDropRules.Eligible(run,monster)||!_allowedApcSources.Contains(monster.Code)))return [];
        if(!_entries.TryGetValue((apc?(byte)1:(byte)0,monster.Code),out var entries))return [];
        var definition=run.Definition??throw new InvalidDataException("Independent-drop roll requires a dungeon definition");
        if(run.PartyMemberCount==0||(!_isClient110&&run.PartyMemberCount!=1))return [];
        var room=run.Room??definition.Start;int offset=actor-LocalDungeonNavigation.ActorBase(run);
        if(run.RunId==Guid.Empty||offset<0||offset>=room.Monsters.Length||room.Monsters[offset]!=monster)
            throw new InvalidDataException("Independent-drop actor does not match the current generated room");
        bool Eligible(Entry entry)=>(entry.LevelMin==0||monster.Level>=entry.LevelMin)
            &&(entry.LevelMax==0||monster.Level<=entry.LevelMax)
            &&(entry.Difficulty<0||entry.Difficulty==definition.Difficulty);
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
        int partySlot=_isClient110?Math.Clamp((int)run.PartyMemberCount,1,4)-1:0;
        var random=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        var initial=generation is {DamagedEquipmentRatio:<100}
            ?new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,generation.BindInitialDurability(Hash)):null;
        ushort Durability(LocalItemTemplate template)=>initial is null?template.MaximumDurability
            :generation!.RollInitialDurability(template.MaximumDurability,initial.Next);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var entry in entries)
        {
            if(!Eligible(entry))continue;
            // Replacement belongs to this record. A flag5 base row is an
            // independent source outside its matched challenge condition;
            // it never disables another flag1 or flag5 record.
            bool replacement=entry.Flag==5&&definition.Difficulty==4&&entry.DungeonConditions.Contains(definition.Id);
            if(entry.Flag==0&&(!definition.AllowsOrdinaryMonsterDrops||definition.TowerOfGrief
                ||!monster.BlocksRoom||monster.Dummy||monster.HellPhase!=0
                ||!_allowedDirectItems.Contains(entry.DirectItem)))continue;
            // The older-server caller passes party size separately from the
            // probability difficulty. Roll all attempts before capping
            // successes and selecting one weighted outcome for each success.
            // A zero/unavailable replacement stays empty for this record;
            // it never falls back to the base or suppresses other records.
            uint attempts=entry.AttemptsByPartySize[partySlot],cap=entry.ResultLimit,probability=entry.Probabilities[difficulty];
            if(attempts==0||cap==0||attempts>ushort.MaxValue||cap>ushort.MaxValue||probability==0)continue;
            uint denominator=entry.Flag==2?ExternalProbabilityDenominator:InlineProbabilityDenominator;
            uint scaledProbability=_isClient110?(uint)Math.Min((ulong)denominator,(ulong)probability*3UL):probability;
            uint hits=0;
            for(uint attempt=0;attempt<attempts;attempt++)
                if(random.Next(denominator)<LocalStormLaneRules.ItemChance(run,scaledProbability,denominator))hits++;
            uint count=Math.Min(hits,cap);
            if(count==0)continue;
            var pool=replacement?entry.Replacement:entry.Main;
            bool directRecord=entry.Flag==0||pool.IsEmpty&&entry.DirectItem!=0;
            if(directRecord)
            {
                if(apc&&!_allowedApcItems.Contains(entry.DirectItem)||!_templates.TryGetValue(entry.DirectItem,out var direct))continue;
                if(direct.Kind==LocalItemKind.Stackable)
                    result.Add(new(0,direct){StackCount=count,PvfDungeonReward=direct.PvfGiftItem});
                else
                {
                    // The reference creates a complete instance once before
                    // copying count results, including its quality and durability.
                    // Keep the current local quality domain; it is not a proven
                    // N9 server seed distribution. Do not reroll each copy.
                    uint quality=checked((uint)random.Next(999999998)+1);
                    ushort durability=Durability(direct);
                    for(uint item=0;item<count;item++)result.Add(new(0,direct,quality,durability));
                }
                continue;
            }
            if(pool.IsEmpty)continue;
            ulong total=0;foreach(var candidate in pool)total=checked(total+candidate.Weight);
            if(total==0)continue; // A resolved external pool disabled by zero weights stays empty.
            var stackIndices=new Dictionary<uint,int>();
            for(uint item=0;item<count;item++)
            {
                ulong draw=random.Next(total);uint selected=0;
                foreach(var candidate in pool)
                {if(draw<candidate.Weight){selected=candidate.Item;break;}draw-=candidate.Weight;}
                // Missing templates consume their selected outcome. Never
                // reroll or remove their weight from subsequent selections.
                if(selected==0||apc&&!_allowedApcItems.Contains(selected)||!_templates.TryGetValue(selected,out var template))continue;
                if(template.Kind==LocalItemKind.Stackable)
                {
                    // Preserve individual draws, then coalesce identical
                    // stacks within this record only for the ground transport.
                    if(stackIndices.TryGetValue(selected,out int index))
                        result[index]=result[index] with {StackCount=result[index].StackCount+1};
                    else
                    {stackIndices.Add(selected,result.Count);result.Add(new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem});}
                }
                else
                {
                    // Lists create each selected success independently.
                    uint quality=checked((uint)random.Next(999999998)+1);
                    result.Add(new(0,template,quality,Durability(template)));
                }
            }
        }
        return result.ToImmutable();
    }
}

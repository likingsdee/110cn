using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Read-only PVF Wisdom pools and mythology variants. The trigger
/// rates are the explicitly adopted replica reference, not claimed PVF rates.</summary>
public sealed partial class LocalOculusBossEquipmentCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,
    uint epic=LocalOculusBossEquipmentRules.ReferenceEpic,uint mythic=LocalOculusBossEquipmentRules.ReferenceMythic)
    :ILocalOculusBossEquipmentCatalog
{
    internal LocalPvfItemTemplates Items=>items;
    private sealed record Candidate(uint Id,LocalItemTemplate? Template,uint Weight,ImmutableArray<byte[]> Options);
    private sealed record MythologyProfile(string Hash,byte Count,ImmutableArray<byte[]> Options,string OptionsHash);
    private ImmutableDictionary<byte,ImmutableArray<Candidate>>? _pools;
    private ImmutableDictionary<uint,MythologyProfile> _mythology=ImmutableDictionary<uint,MythologyProfile>.Empty;
    // 智慧池只含35件神话装备，GM发放允许任意神话装备；按需解析其PVF词条档案，结果缓存复用。
    private readonly object _mythologyGate=new();
    private readonly Dictionary<int,(byte[] Variants,string Hash)> _mythologyOptions=new();
    private CommerceResourceTexts? _mythologyText;
    private IReadOnlyDictionary<int,string>? _mythologyIndex;
    private string? _hash;
    public string Hash=>_hash??throw new InvalidOperationException("Oculus equipment catalog is not prepared");
    public int Prepare()
    {
        if(_pools is not null)return _pools.Values.Sum(pool=>pool.Length);
        if((ulong)epic+mythic>LocalOculusBossEquipmentRules.Denominator)throw new InvalidDataException("Oculus reference rates exceed one");
        var text=new CommerceResourceTexts(resources);
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int maxLevel=resources.BudgetPolicy.MaxLevel;
        string Read(string path)=>text.Text(path);
        string support=Read("etc/supportdropsystem.etc"),table=Read("etc/helldropepicitemtable.etc");
        var areas=LocalGameplayResourceText.Blocks(support,"info").Where(block=>Numbers(block,"dungeon index").SequenceEqual(new[]{100000151}))
            .Select(block=>Numbers(block,"area")).ToArray();
        if(areas.Length!=1||areas[0].Length!=2||areas[0][0]<=0)throw new InvalidDataException("Wisdom has no unique PVF drop-area mapping");
        var raw=ReadPools(table,areas[0][0]);
        var equipmentIndex=resources.ReadCommerceIndex("equipment").Entries;
        items.Prepare(raw.Values.SelectMany(pool=>pool.Where(row=>row.Weight>0&&equipmentIndex.ContainsKey(row.Id)).Select(row=>row.Id)));
        string type=Read("etc/customability/mythoptions.etc"),index=Read("etc/customability/mythoptions.lst");
        if(CommerceResourceTexts.Section(type,"custom ability type").Trim()!="`mythology enchant`")
            throw new InvalidDataException("Mythology type differs from its PVF catalog");
        _mythologyText=text;_mythologyIndex=Index(index);
        var pools=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<Candidate>>();
        var mythology=ImmutableDictionary.CreateBuilder<uint,MythologyProfile>();
        var source=new StringBuilder(LocalOculusBossEquipmentRules.Policy).Append('\n').Append(epic).Append('\n').Append(mythic)
            .Append('\n').Append(text.Hash("etc/supportdropsystem.etc")).Append('\n').Append(text.Hash("etc/helldropepicitemtable.etc"));
        foreach(var pool in raw.OrderBy(row=>row.Key))
        {
            var candidates=ImmutableArray.CreateBuilder<Candidate>();ulong sum=0;
            foreach(var row in pool.Value)
            {
                sum+=row.Weight;
                if(row.Weight==0||!equipmentIndex.TryGetValue(row.Id,out var path))
                {
                    candidates.Add(new(row.Id,null,row.Weight,[]));
                    source.Append('\n').Append(row.Id).Append(':').Append(row.Weight).Append(":unavailable");
                    continue;
                }
                string definition=Read(path);
                int minLevel=Numbers(definition,"minimum level").Single();
                int rarity=Numbers(definition,"rarity").Single();
                int expectedRarity=pool.Key==3?7:4;
                if(isClient110)
                {
                    if(minLevel<100||minLevel>maxLevel||rarity!=expectedRarity)
                    {
                        candidates.Add(new(row.Id,null,row.Weight,[]));
                        source.Append('\n').Append(row.Id).Append(':').Append(row.Weight).Append(":unavailable:").Append(text.Hash(path));
                        continue;
                    }
                }
                else if(minLevel!=100||rarity!=expectedRarity)
                    throw new InvalidDataException("Wisdom pool contains an item outside its level100 rarity");
                var template=items.Get(row.Id);
                if(template is null)
                {
                    // Reuse the existing pinned level100 legacy-skill parser.
                    // A boxglove/staff/chakra weapon keeps its real per-job
                    // skill permission; acquisition does not grant that skill.
                    try{template=LocalGhentSpecialRewardCatalog.ParseTemplate(row.Id,true,definition,text.Hash(path),text.WeaponRequirementTokens(path));}
                    catch(InvalidDataException){/* Keep the unavailable interval; never choose another row. */}
                    if(template is not null)items.RegisterGiftTemplates([template]);
                }
                if(template is null)
                {
                    candidates.Add(new(row.Id,null,row.Weight,[]));
                    source.Append('\n').Append(row.Id).Append(':').Append(row.Weight).Append(":unavailable:").Append(text.Hash(path));
                    continue;
                }
                ImmutableArray<byte[]> options=[];
                if(pool.Key==3)
                {
                    var profile=MythologyProfileOf(definition,path,text,true)!;options=profile.Options;
                    template=template with {MythologyHash=profile.Hash,MythologyOptions=profile.Count};
                    mythology[row.Id]=profile;
                }
                if(template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException("Oculus equipment is not a complete ordinary instance");
                candidates.Add(new(row.Id,template,row.Weight,options));
                source.Append('\n').Append(row.Id).Append(':').Append(row.Weight).Append(':').Append(template.ResourceHash).Append(':').Append(template.MythologyHash);
            }
            if(sum>uint.MaxValue)throw new InvalidDataException("Oculus equipment pool weight exceeds its bounded draw");
            pools.Add(pool.Key,candidates.ToImmutable());
        }
        _pools=pools.ToImmutable();_mythology=mythology.ToImmutable();_hash=Sha(source.ToString());
        return _pools.Values.Sum(pool=>pool.Length);
    }
    /// <summary>Attaches the frozen mythology profile to a storage-only template. Operator mail
    /// rebuilds the GM acquisition template but must reuse this exact declared EQU profile.
    /// Items outside the Wisdom pool are resolved from their own PVF definition on first use.</summary>
    public LocalItemTemplate WithMythology(LocalItemTemplate template)
    {
        int maxMythLevel=resources.BudgetPolicy.IsClient110?resources.BudgetPolicy.MaxLevel:100;
        if(template.MythologyHash is not null||template.Kind!=LocalItemKind.Equipment
            ||template.MinimumLevel<100||template.MinimumLevel>maxMythLevel)return template;
        var profile=MythologyProfileFor(template.TemplateId);
        return profile is null?template:template with {MythologyHash=profile.Hash,MythologyOptions=profile.Count};
    }
    public LocalEquipmentTextureMythologyDefinition? TextureMythology(LocalItemTemplate template)
    {
        var prepared=WithMythology(template);
        var profile=prepared.MythologyHash is null?null:MythologyProfileFor(prepared.TemplateId);
        return profile is null?null:new(prepared,profile.OptionsHash);
    }
    public LocalMythologyTransformProduct? MythologyTransformProduct(LocalItemTemplate template)
    {
        var prepared=WithMythology(template);
        var profile=prepared.MythologyHash is null?null:MythologyProfileFor(prepared.TemplateId);
        return profile is null?null:new(prepared,profile.Options.Select(values=>values.ToImmutableArray()).ToImmutableArray());
    }
    /// <summary>Rolls one declared variant per mythology slot for the requested frozen EQU template.
    /// Used by operator mail so granted mythology equipment carries its exclusive entries.</summary>
    public LocalMythologyState? CreateMythology(LocalItemTemplate template,Func<uint,uint>? random=null)
    {
        if(_pools is null)throw new InvalidDataException("神话装备词条目录尚未准备");
        if(template.MythologyHash is null)return null;
        var profile=MythologyProfileFor(template.TemplateId);
        if(profile is null
            ||profile.Hash!=template.MythologyHash||profile.Count!=template.MythologyOptions||profile.Options.Length!=profile.Count)
            throw new InvalidDataException("神话装备词条目录未包含该物品");
        uint Next(uint bound)
        {
            uint selected=random is null?(uint)Random.Shared.Next(checked((int)bound)):random(bound);
            return selected<bound?selected:throw new InvalidDataException("神话装备词条选择超出可选范围");
        }
        var values=new byte[5];
        for(int slot=0;slot<profile.Options.Length;slot++)
            values[slot]=profile.Options[slot][Next((uint)profile.Options[slot].Length)];
        var state=new LocalMythologyState(template.MythologyHash,template.MythologyOptions,values[0],values[1],values[2],values[3],values[4]);
        if(!LocalMythologyRules.Valid(template,state))throw new InvalidDataException("神话装备词条生成结果无效");
        return state;
    }
    /// <summary>Rerolls exactly one declared mythology attribute. Deterministic in the frozen
    /// request seed so persistence validation reproduces the committed variants.</summary>
    public LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState current,ushort slot,uint seed)
    {
        var profile=Profile(template,current);
        if(slot>=profile.Options.Length)throw new InvalidDataException("神话专属属性选择超出可选范围");
        var values=current.Bytes();
        values[slot]=Pick(profile.Options[slot],template.TemplateId,slot,seed);
        return Build(template,profile,values);
    }
    /// <summary>Rerolls every declared mythology attribute; the native 1733 reset family.</summary>
    public LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState current,uint seed)
    {
        var profile=Profile(template,current);
        var values=new byte[5];
        for(int slot=0;slot<profile.Options.Length;slot++)
            values[slot]=Pick(profile.Options[slot],template.TemplateId,(uint)slot,seed);
        return Build(template,profile,values);
    }
    private MythologyProfile Profile(LocalItemTemplate template,LocalMythologyState current)
    {
        if(_pools is null)throw new InvalidDataException("神话装备词条目录尚未准备");
        var profile=template.MythologyHash is null?null:MythologyProfileFor(template.TemplateId);
        if(profile is null||!current.Valid||current.SourceHash!=template.MythologyHash
            ||profile.Hash!=template.MythologyHash||profile.Count!=template.MythologyOptions||profile.Options.Length!=profile.Count)
            throw new InvalidDataException("神话装备词条目录未包含该物品");
        return profile;
    }
    // 神话档案先查智慧池冻结结果；池外装备按需读取自身PVF装备定义并复用同一哈希算法。
    private MythologyProfile? MythologyProfileFor(uint id)
    {
        if(_mythology.TryGetValue(id,out var profile))return profile;
        lock(_mythologyGate)
        {
            if(_mythology.TryGetValue(id,out profile))return profile;
            var text=_mythologyText??throw new InvalidDataException("神话装备词条目录尚未准备");
            if(text.TryResolve("equipment",id) is not {} path)return null;
            string definition=text.Text(path);
            int maxMythLevel=resources.BudgetPolicy.IsClient110?resources.BudgetPolicy.MaxLevel:100;
            var levels=Numbers(definition,"minimum level");var rarities=Numbers(definition,"rarity");
            if(levels.Length!=1||levels[0]<100||levels[0]>maxMythLevel||rarities.Length!=1||rarities[0]!=7)return null;
            profile=MythologyProfileOf(definition,path,text,false);
            if(profile is not null)_mythology=_mythology.Add(id,profile);
            return profile;
        }
    }
    private MythologyProfile? MythologyProfileOf(string definition,string path,CommerceResourceTexts text,bool strict)
    {
        var counts=Numbers(definition,"custom ability count");var ids=Numbers(definition,"custom ability info list");
        int count=counts.Length==1?counts[0]:0;
        if(count is not (3 or 4)||ids.Length!=count||ids.Distinct().Count()!=count
            ||CommerceResourceTexts.Section(definition,"custom ability type").Trim()!="`mythology enchant`")
        {
            if(strict)throw new InvalidDataException("Mythology equipment has an unsupported ordered option profile");
            return null;
        }
        var slots=ids.Select(Option).ToArray();var options=slots.Select(slot=>slot.Variants).ToImmutableArray();
        string hash=Sha(text.Hash(path)+"\n"+text.Hash("etc/customability/mythoptions.etc")+"\n"+text.Hash("etc/customability/mythoptions.lst")
            +"\n"+string.Join('\n',ids.Zip(slots,(option,slot)=>option.ToString(CultureInfo.InvariantCulture)+":"+slot.Hash)));
        string optionsHash=Sha(string.Join('\n',ids.Zip(slots,(option,slot)=>option.ToString(CultureInfo.InvariantCulture)+":"+slot.Hash)));
        return new(hash,checked((byte)count),options,optionsHash);
    }
    private (byte[] Variants,string Hash) Option(int id)
    {
        if(_mythologyOptions.TryGetValue(id,out var cached))return cached;
        var text=_mythologyText??throw new InvalidDataException("神话装备词条目录尚未准备");
        var root=_mythologyIndex??throw new InvalidDataException("神话装备词条目录尚未准备");
        if(!root.TryGetValue(id,out var relative))throw new InvalidDataException("Mythology EQU option is missing from its index");
        string path=Path("etc/customability/",relative),sub=text.Text(path);var variants=Index(sub);
        if(variants.Count is <1 or >256||variants.Keys.Any(key=>key is <0 or >255))throw new InvalidDataException("Mythology variant IDs exceed one byte");
        var identity=new StringBuilder(text.Hash(path));
        foreach(var row in variants)
        {
            string leaf=Path("etc/customability/mythoptions/",row.Value);
            if(string.IsNullOrWhiteSpace(text.Text(leaf)))throw new InvalidDataException("Mythology variant is empty");
            identity.Append('\n').Append(row.Key.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text.Hash(leaf));
        }
        cached=(variants.Keys.Select(key=>checked((byte)key)).ToArray(),Sha(identity.ToString()));_mythologyOptions.Add(id,cached);return cached;
    }
    private static LocalMythologyState Build(LocalItemTemplate template,MythologyProfile profile,byte[] values)
    {
        var state=new LocalMythologyState(template.MythologyHash!,template.MythologyOptions,
            values[0],values[1],values[2],values[3],values[4]);
        if(!LocalMythologyRules.Valid(template,state))throw new InvalidDataException("神话装备词条生成结果无效");
        return state;
    }
    private static byte Pick(byte[] options,uint templateId,uint slot,uint seed)
    {
        ulong limit=(1UL<<32)/(uint)options.Length*(uint)options.Length;
        string prefix=templateId.ToString(CultureInfo.InvariantCulture)+":"+slot.ToString(CultureInfo.InvariantCulture)+":"+seed.ToString(CultureInfo.InvariantCulture);
        for(int attempt=0;attempt<64;attempt++)
        {
            uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(
                "quality:"+prefix+":"+attempt.ToString(CultureInfo.InvariantCulture))));
            if(value<limit)return options[value%(uint)options.Length];
        }
        throw new InvalidDataException("神话装备词条绘制超出有界预算");
    }
    public LocalOculusBossEquipmentPlan Plan(Guid run,ushort actor,Func<uint,uint>? random=null)
    {
        if(_pools is null)throw new InvalidOperationException("Oculus equipment catalog is not prepared");
        uint sequence=0;
        uint Next(uint bound)
        {
            if(bound==0)throw new InvalidDataException("Equipment draw has an empty bound");
            if(random is not null){uint selected=random(bound);return selected<bound?selected:throw new InvalidDataException("Equipment selector exceeds its bound");}
            string seed=Hash+"\n"+run.ToString("N")+"\n"+actor.ToString(CultureInfo.InvariantCulture)+"\n"+(sequence++).ToString(CultureInfo.InvariantCulture);
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(seed+"\n"+attempt.ToString(CultureInfo.InvariantCulture)))) ;
                if(value<limit)return value%bound;
            }
            throw new InvalidDataException("Equipment rejection draw exceeded its bounded budget");
        }
        uint outcome=Next(LocalOculusBossEquipmentRules.Denominator);
        byte pool=outcome<mythic?(byte)3:outcome<(ulong)mythic+epic?(byte)2:(byte)0;
        if(pool==0)return new(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,0,0,0,0,0,null);
        var choices=_pools[pool];uint total=checked((uint)choices.Sum(row=>(long)row.Weight));
        if(total==0)return new(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,pool,0,0,0,0,null){EmptyPool=true};
        uint draw=Next(total),start=0;
        foreach(var choice in choices)
        {
            if(draw>=start+choice.Weight){start+=choice.Weight;continue;}
            var template=choice.Template;
            if(template is null)return new(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,pool,total,draw,start,choice.Weight,null)
                {UnavailableItem=choice.Id};
            LocalMythologyState? state=null;
            if(pool==3)
            {
                var values=new byte[5];for(int i=0;i<choice.Options.Length;i++)values[i]=choice.Options[i][Next((uint)choice.Options[i].Length)];
                state=new(template.MythologyHash!,template.MythologyOptions,values[0],values[1],values[2],values[3],values[4]);
            }
            var reward=new LocalDungeonDropReward(0,template,Next(999999998)+1,template.MaximumDurability){Mythology=state};
            var result=new LocalOculusBossEquipmentPlan(LocalOculusBossEquipmentRules.Policy,Hash,epic,mythic,outcome,pool,total,draw,start,choice.Weight,reward);
            LocalOculusBossEquipmentRules.Validate(result);return result;
        }
        throw new InvalidDataException("Equipment weighted selection has no source row");
    }
    private static string Sha(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static int[] Ints(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(value=>int.Parse(value,CultureInfo.InvariantCulture)).ToArray();
    private static int[] Numbers(string text,string tag)=>Ints(CommerceResourceTexts.Section(text,tag));
    private static Dictionary<int,string> Index(string text)
    {
        var result=new Dictionary<int,string>();var matches=Regex.Matches(text,@"(\d+)\s+`([^`]+)`");
        if(!string.IsNullOrWhiteSpace(Regex.Replace(text,@"\d+\s+`[^`]+`","")))throw new InvalidDataException("Mythology index has unsupported tokens");
        foreach(Match match in matches)if(!result.TryAdd(int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture),match.Groups[2].Value))
            throw new InvalidDataException("Mythology index repeats an ID");
        return result;
    }
    private static string Path(string root,string relative)
    {
        string result=(root+relative).ToLowerInvariant();
        if(relative.StartsWith('/')||relative.Contains('\\')||relative.Contains("..",StringComparison.Ordinal))throw new InvalidDataException("Mythology path leaves its resource root");
        return result;
    }
}

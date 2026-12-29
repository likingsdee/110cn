using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed class LocalQualityBoxCatalog:ILocalQualityBoxCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _dynamicGate=new();
    private ImmutableDictionary<uint,LocalItemTemplate> _sources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _targets=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalQualityBoxTargetFacts> _facts=ImmutableDictionary<uint,LocalQualityBoxTargetFacts>.Empty;
    private ImmutableHashSet<uint> _highestSources=ImmutableHashSet<uint>.Empty;
    private readonly HashSet<uint> _attemptedSources=[];
    private readonly HashSet<uint> _attemptedTargets=[];
    private LocalItemTemplate? _mythologySource;
    private LocalOculusBossEquipmentCatalog? _mythology;
    private LocalPvfItemTemplates? _items;
    public LocalQualityBoxCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalQualityBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalItemTemplate? Source(uint id)=>_sources.GetValueOrDefault(id)??EnsureClient110Source(id);
    public LocalItemTemplate? Target(uint id)=>_targets.GetValueOrDefault(id)??EnsureClient110Target(id);
    public LocalQualityBoxTargetFacts? TargetFacts(uint id)
    {
        if(_facts.TryGetValue(id,out var existing))return existing;
        EnsureClient110Target(id);
        return _facts.GetValueOrDefault(id);
    }
    public bool IsHighestQualitySource(uint id)=>LocalQualityBoxRules.Highest(id)||_highestSources.Contains(id);
    private LocalItemTemplate? EnsureClient110Source(uint id)
    {
        if(!_resources.BudgetPolicy.IsClient110)return null;
        lock(_dynamicGate)
        {
            if(_sources.TryGetValue(id,out var cached))return cached;
            if(!_attemptedSources.Add(id))return null;
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            try
            {
                string text=_resources.Text(path),hash=_resources.Hash(path);
                var script=new GiftResourceScript(text);
                string stackType=script.Section("stackable type");
                string action=script.Section("action type");
                bool gold=stackType=="`[gold kaleido]` 0";
                var fixedMatch=Regex.Match(action,@"^`\[fixed probability kaleido\]`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
                bool plainKaleido=id is 15 or 897 || action.StartsWith("`[kaleido]`",StringComparison.OrdinalIgnoreCase);
                if(!gold && !fixedMatch.Success && !plainKaleido)return null;
                string normalized=gold?text.Replace("`[gold kaleido]` 0","`[etc]` 0",StringComparison.Ordinal):text;
                var template=LocalPvfItemTemplates.ParseGm(id,false,normalized,hash);
                if(template is null || !LocalItemRules.ValidTemplate(template))return null;
                _sources=_sources.SetItem(id,template);
                bool highest=gold || (fixedMatch.Success && int.TryParse(fixedMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int minPct) && minPct>=80);
                if(highest)_highestSources=_highestSources.Add(id);
                return template;
            }
            catch(InvalidDataException){return null;}
        }
    }
    private LocalItemTemplate? EnsureClient110Target(uint id)
    {
        if(!_resources.BudgetPolicy.IsClient110 || _items is null)return null;
        lock(_dynamicGate)
        {
            if(_targets.TryGetValue(id,out var cached))return cached;
            if(!_attemptedTargets.Add(id))return null;
            if(_resources.TryResolve("equipment",id) is not {} path)return null;
            try
            {
                _items.Prepare([id]);
                var template=_items.Get(id);
                if(template is null || template.Kind==LocalItemKind.Stackable || template.WornSlot is <12 or >25
                    || (template.Kind!=LocalItemKind.Weapon && !template.WornSlotIsNative))
                    return null;
                template=_mythology?.WithMythology(template)??template;
                string text=_resources.Text(path),hash=_resources.Hash(path);
                var targetFacts=WithWeaponHistory(ParseTargetFacts(text,hash),template,path);
                if(targetFacts.ResourceHash!=template.ResourceHash)return null;
                _facts=_facts.SetItem(id,targetFacts);
                _targets=_targets.SetItem(id,template);
                return template;
            }
            catch(InvalidDataException){return null;}
        }
    }
    public LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)
        =>_mythology?.RerollMythology(template,state,slot,seed);
    public LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)
        =>_mythology?.RerollAllMythology(template,state,seed);
    public static readonly ImmutableArray<uint> SourceIds=[15,897,10150860,10150861,10150862,10150863,10150903,10302434,490000155,2683895,490013009,490013699,490709514];
    // 490017880 is the only PVF stackable declaring `[action type] [mythology kaleido]`.
    public const uint MythologySourceId=490017880;
    private ImmutableDictionary<uint,LocalItemTemplate> _mythologySources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private readonly HashSet<uint> _attemptedMythologySources=[];
    public LocalItemTemplate? MythologySource(uint id)
    {
        if(id==MythologySourceId)return _mythologySource;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        if(_mythologySources.TryGetValue(id,out var cached))return cached;
        lock(_dynamicGate)
        {
            if(_mythologySources.TryGetValue(id,out cached))return cached;
            if(!_attemptedMythologySources.Add(id))return null;
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            try
            {
                string text=_resources.Text(path),hash=_resources.Hash(path);
                var script=new GiftResourceScript(text);
                if(!script.Section("action type").StartsWith("`[mythology kaleido]`",StringComparison.OrdinalIgnoreCase))return null;
                var template=LocalPvfItemTemplates.ParseGm(id,false,text,hash);
                if(template is null || !LocalItemRules.ValidTemplate(template))return null;
                _mythologySources=_mythologySources.SetItem(id,template);
                return template;
            }
            catch(InvalidDataException){return null;}
        }
    }
    public IEnumerable<LocalItemTemplate> Templates=>_mythologySource is null?_sources.Values:_sources.Values.Append(_mythologySource);
    public int Prepare(IEnumerable<uint> roots,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology=null)
    {
        var preparation=BeginPreparation(items,mythology);
        ResourcePreparationBatch.Run(roots,id=>preparation.Read(new(_resources,id)),preparation.Merge);
        return preparation.Publish();
    }
    internal Preparation BeginPreparation(LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology)
    {
        _items=items;
        _mythology=mythology??_mythology;
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        var sources=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in SourceIds)
        {
            if(!isClient110)
            {
                string path=_resources.Resolve("stackable",id);
                sources[id]=ParseSource(id,_resources.Text(path),_resources.Hash(path));
                continue;
            }
            try
            {
                string path=_resources.Resolve("stackable",id);
                string text=_resources.Text(path),hash=_resources.Hash(path);
                bool gold=id==490000155;
                var normalized=gold?text.Replace("`[gold kaleido]` 0","`[etc]` 0",StringComparison.Ordinal):text;
                var template=LocalPvfItemTemplates.ParseGm(id,false,normalized,hash)
                    ??LocalPvfGiftItemTemplates.Parse(id,false,normalized,hash);
                if(LocalItemRules.ValidTemplate(template))sources[id]=template;
            }
            catch(InvalidDataException){}
            catch(FileNotFoundException){}
        }
        _sources=sources.ToImmutable();
        if(!isClient110)
        {
            string mythologyPath=_resources.Resolve("stackable",MythologySourceId);
            _mythologySource=ParseMythologySource(_resources.Text(mythologyPath),_resources.Hash(mythologyPath));
        }
        else
        {
            try
            {
                string mythologyPath=_resources.Resolve("stackable",MythologySourceId);
                string text=_resources.Text(mythologyPath),hash=_resources.Hash(mythologyPath);
                var template=LocalPvfItemTemplates.ParseGm(MythologySourceId,false,text,hash);
                if(template is not null&&LocalItemRules.ValidTemplate(template))_mythologySource=template;
            }
            catch(InvalidDataException){}
            catch(FileNotFoundException){}
        }
        return new(this,items);
    }
    internal sealed record PreparedTarget(uint Id,LocalItemTemplate Template,LocalQualityBoxTargetFacts Facts);
    internal sealed class Preparation(LocalQualityBoxCatalog owner,LocalPvfItemTemplates items)
    {
        private readonly ImmutableDictionary<uint,LocalItemTemplate>.Builder _targets=owner._targets.ToBuilder();
        private readonly ImmutableDictionary<uint,LocalQualityBoxTargetFacts>.Builder _facts=owner._facts.ToBuilder();
        internal PreparedTarget? Read(ResourceItemFacts resource)
        {
            resource.RequireSource(owner._resources);
            uint id=resource.Id;var template=items.Get(id);
            if(template is not null&&template.Kind!=LocalItemKind.Stackable&&template.WornSlot is >=12 and <=25
                &&(template.Kind==LocalItemKind.Weapon||template.WornSlotIsNative))
            {
                // Stored mythology equipment carries the frozen EQU profile on its instance
                // template; the shared item store does not, so mirror it before equality checks.
                template=owner._mythology?.WithMythology(template)??template;
                if(!resource.Equipment)throw new InvalidDataException("Quality target is not equipment");
                var targetFacts=owner._resources.Cached("quality-box-target",resource.Path,()=>ParseTargetFacts(resource.Script,resource.Hash));
                if(targetFacts.ResourceHash!=template.ResourceHash)throw new InvalidDataException("Quality target resource identity changed");
                return new(id,template,owner.WithWeaponHistory(targetFacts,template,resource.Path));
            }
            return null;
        }
        internal void Merge(PreparedTarget? row)
        {if(row is not null){_targets[row.Id]=row.Template;_facts[row.Id]=row.Facts;}}
        internal int Publish()
        {owner._targets=_targets.ToImmutable();owner._facts=_facts.ToImmutable();return owner._targets.Count;}
    }
    private LocalQualityBoxTargetFacts WithWeaponHistory(LocalQualityBoxTargetFacts facts,LocalItemTemplate template,string path)
        =>template.Kind==LocalItemKind.Weapon && _resources.PreviousSoloWeaponHashes(path) is {Original:not null} history
            ? facts with {PreviousWeaponResourceHash=history.Original,FirstSoloWeaponResourceHash=history.FirstSolo} : facts;
    public static LocalQualityBoxTargetFacts ParseTargetFacts(string text,string hash)
        =>ParseTargetFacts(new GiftResourceScript(text),hash);
    private static LocalQualityBoxTargetFacts ParseTargetFacts(GiftResourceScript script,string hash)
    {
        if(hash.Length!=64||hash.Any(c=>!Uri.IsHexDigit(c))||!byte.TryParse(script.Section("rarity"),out byte rarity)||rarity>8)
            throw new InvalidDataException("Quality target rarity or resource identity is incomplete");
        string count=script.Section("custom ability count"),type=script.Section("custom ability type");
        // Native +18B2 is the byte count; +18B4 is the enum, not a creation/drop rate.
        byte customCount=0;
        if(count.Length!=0&&!byte.TryParse(count,out customCount))throw new InvalidDataException("Quality target custom ability count is invalid");
        byte customType=type switch {""=>0,"`warriors dungeon`"=>1,"`epic production`"=>2,"`new warriors dungeon`"=>3,_=>byte.MaxValue};
        return new(hash,rarity,customCount,customType);
    }
    public static LocalItemTemplate ParseMythologySource(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] known=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","cool time","icon",
            "icon mark","stackable type","move wav","action type","/action type","check usable itemlevel","impossible contents","/impossible contents",
            "item category","/item category","need material","/need material"];
        foreach(var field in script.Fields)if(!known.Contains(field.Name))throw new InvalidDataException("Unknown mythology box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        // Only one stackable in this exact PVF snapshot declares `[mythology kaleido]`.
        const string expectedHash="2E4B893E5C8CDB85E82894858B6B6A6CA5CA2745BF0212B99608790A00D03BC1";
        if(hash!=expectedHash||script.Section("stackable type")!="`[etc]` 0"||script.Section("action type")!="`[mythology kaleido]`"
            ||script.Section("check usable itemlevel")!="100 100"||script.Section("usable job")!="`[all]`"
            ||script.Section("attach type")!="`[account]`"||script.Section("minimum level")!="1"||script.Section("grade")!="1"
            ||script.Section("rarity")!="3"||script.Section("impossible contents")!="`gift`"
            ||script.Section("item category")!="`event`"||script.Section("need material")!="490018223 100")
            throw new InvalidDataException("Mythology box source differs from its verified native declaration");
        // need material is NPC exchange metadata, not an extra debit.
        return LocalPvfGiftItemTemplates.Parse(MythologySourceId,false,text,hash);
    }
    public static LocalItemTemplate ParseSource(uint id,string text,string hash)
    {
        if(id==490709514)return ParseLevel100EventSource(text,hash);
        if(id is 2683895 or 490013009 or 490013699)return ParseEventSource(id,text,hash);
        var script=new GiftResourceScript(text);
        bool gold=id==490000155;
        string[] known=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","icon",
            "field image","stackable type","move wav","need material","/need material","item category","/item category","impossible contents","/impossible contents",
            "variable need material","/variable need material","material count","materials","/materials"];
        string[] goldOnly=["icon mark","usable equip type","/usable equip type","stack limit","usable period"];
        // The native except-item vector is empty in this exact snapshot. Reject added denylist or level fields.
        foreach(var field in script.Fields)if(!known.Contains(field.Name)&&!(gold&&goldOnly.Contains(field.Name)))throw new InvalidDataException("Unknown quality box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        string expectedHash=id switch {15=>"66041BFEB6CF328C0DDA532CC1BCB37F20BD0424FF932592D9E4C1BD42F507C2",
            897=>"7C083AB545A220D1249C3B915C07B83128A7AE18B42DFCD92292EC9B9A0D57BF",
            10150860=>"CD2FB99FA3F3DC0BC150BCE509FE5CA3E577B2B966237612A80A86F26EBA5127",
            10150861=>"783D0DA28EC148F1402C5BCEE4258BA23C7B9CE989D8405B7C234C7D6EF78D7B",
            10150862=>"5B0B41C3F5FB95AF066E3FFBEE8EE719E300982CCA03344F483C75DCFFEB293C",
            10150863=>"6B302B8B11DE063263CB0ECA76DE767FEB228D7A5E0634FCC5163C2214AC5270",
            10150903=>"BDEF08AEC42A39948F8A9D7C702EC19465E8A1043075F49E511C15E0C54FA501",
            10302434=>"79EF00EFFBBAFA878FF2A2254595B744F94A332EC8E351EF6CE4AC87E752DABF",
            490000155=>"C596EBAD08B4A69D39B805997BE12145223F2E463E4FA0CED7E49844F54968A8",_=>""};
        int materialCount=id switch {10150860=>5,10150861 or 10150903=>10,10150862=>15,10150863=>20,_=>0};
        string expectedMaterials=materialCount==0?"":$"15 {materialCount} 897 {materialCount}";
        if(expectedHash.Length==0||hash!=expectedHash
            ||script.Section("stackable type")!=(gold?"`[gold kaleido]` 0":"`[etc]` 0")||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"
            ||script.Section("attach type")!=(id==15||gold?"`[account]`":"`[trade]`")||script.Section("grade")!="1"
            ||script.Section("rarity")!=(LocalQualityBoxRules.RequiredRarity(id)??3).ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||script.Section("impossible contents")!=(id is 15 or 897||gold?"`gift`":"")||script.Section("need material")!=(id==15?"10015553 4":"")
            ||script.Section("material count")!=(materialCount==0?"":"1")||script.Section("materials")!=expectedMaterials
            ||script.Section("variable need material")!=""||script.Section("/variable need material")!=""
            ||gold&&(script.Section("usable equip type")!="`[support]` `[magic stone]`"||script.Section("stack limit")!="1"||script.Section("usable period")!="7"))
            throw new InvalidDataException("Quality box source differs from verified native source family");
        // need material is the already existing NPC exchange metadata, not an extra C81 debit.
        // Kind54 takes ordinary03B038E0; normalize only this verified source for storage, retaining its original hash/lifetime.
        var template=LocalPvfGiftItemTemplates.Parse(id,false,gold?text.Replace("`[gold kaleido]` 0","`[etc]` 0",StringComparison.Ordinal):text,hash);
        if(gold&&(template.StackLimit!=1||template.RelativeLifetimeSeconds!=7*86400||!template.PvfGiftItem))
            throw new InvalidDataException("Gold quality box acquisition lost lifetime or stack metadata");
        return template;
    }
    private static LocalItemTemplate ParseLevel100EventSource(string text,string hash)
    {
        const uint id=490709514;
        const string expectedHash="E7EE6E553E8371125AC9E40FDD6C575317DECCB56A1B250304EE1948F3CFABEA";
        const string patchedHash="20642BDD144C4DBD9BD3A3CC4785EE7629F0BD4C1E8B4CE5343EC60ACD77F5C7";
        var script=new GiftResourceScript(text);
        string[] known=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "icon","field image","stackable type","move wav","expiration date","action type","/action type","unused rarity","/unused rarity",
            "check usable itemlevel","action usable place","/action usable place","usable equip type","/usable equip type"];
        foreach(var field in script.Fields)if(!known.Contains(field.Name))throw new InvalidDataException("Unknown quality box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        string exp=script.Section("expiration date");
        bool removedExpiry=exp.Length==0&&!script.Fields.Any(x=>x.Name=="expiration date");
        string requiredHash=removedExpiry?patchedHash:expectedHash;
        if(hash!=requiredHash||script.Section("stackable type")!="`[etc]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("rarity")!="3"||script.Section("grade")!="1"||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"
            ||(!removedExpiry&&exp!="`2030-01-13 06:00:00`")||script.Section("action type")!="`[fixed probability kaleido]` 80 99"
            ||script.Section("unused rarity")!="7"||script.Section("check usable itemlevel")!="1 100"
            ||script.Section("action usable place")!="`[seria room]` `[village]` `[dont use assult]`"
            ||script.Section("usable equip type")!="`[weapon]` `[coat]` `[pants]` `[shoulder]` `[waist]` `[shoes]` `[amulet]` `[ring]` `[wrist]` `[support]` `[magic stone]` `[earring]`")
            throw new InvalidDataException("Event silver quality box differs from its verified native declaration");
        var template=LocalPvfItemTemplates.ParseGm(id,false,text,hash)
            ??throw new InvalidDataException("Quality box source template is unavailable");
        long? expectedExpiry=removedExpiry||LocalFixedExpirationPolicy.DisableFixedExpirations?null:1894485600;
        if(!template.PvfGiftItem||template.ResourceHash!=requiredHash||template.ResourceExpiration!=expectedExpiry)
            throw new InvalidDataException("Quality box acquisition lost its intact source identity or expiration");
        return template;
    }
    // 2683895/490013009/490013699 are the event kaleido family: they share the ten-byte C81
    // request but declare their own target vector and quality band. Each is verified against
    // its exact native declaration, then acquired through the same administrative template
    // the stored instance uses so the saved snapshot and the prepared source never drift.
    private static LocalItemTemplate ParseEventSource(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] known=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","cool time","icon","icon mark","stackable type","move wav","usable equip type","/usable equip type",
            "expiration date","action type","/action type","item category","/item category","impossible contents","/impossible contents",
            "need material","/need material","purchase limit","/purchase limit"];
        foreach(var field in script.Fields)if(!known.Contains(field.Name))throw new InvalidDataException("Unknown quality box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        (string Hash,string PatchedHash,string Stackable,string Attach,string Rarity,string Action,string Equipment,string Expiration,string Impossible) expected=id switch
        {
            2683895=>("3B79CF7F8EB288CBFAE383468DC581FAE1FAB013351B3BD8949BE21B61DFAAF8","","`[gold kaleido]` 0","`[trade]`","3","","`[weapon]`","","`gift`"),
            490013009=>("3B274B6ADFB81F20D9387986A5BC45E1048FADF389B2BDF808501B44BE033BC4","0677421B67D2FC279A0B595BD7A68DA01B3E5B10831F08FDBF3473282F0290E2","`[etc]` 0","`[account]`","3",
                "`[fixed probability kaleido]` 80 99","","`2030-09-22 06:00:00`",""),
            _=>("86395279AFB26BB84E1E34EF74DDD44D4ADDE9428ADF61AB3A6F4223E649EFE9","A5066D141FA329488033380079228DF94A60BCEBD207344BCB36FA12ED8B6FB7","`[etc]` 0","`[account]`","4",
                "`[fixed probability kaleido]` 100 100",
                "`[weapon]` `[coat]` `[pants]` `[shoulder]` `[waist]` `[shoes]` `[amulet]` `[ring]` `[wrist]` `[support]` `[magic stone]` `[earring]`",
                "`2030-01-14 06:00:00`","`gift`"),
        };
        string exp=script.Section("expiration date");
        bool removedExpiry=expected.PatchedHash.Length!=0&&exp.Length==0&&!script.Fields.Any(x=>x.Name=="expiration date");
        string requiredHash=removedExpiry?expected.PatchedHash:expected.Hash;
        if(hash!=requiredHash||script.Section("stackable type")!=expected.Stackable||script.Section("attach type")!=expected.Attach
            ||script.Section("rarity")!=expected.Rarity||script.Section("action type")!=expected.Action
            ||script.Section("usable equip type")!=expected.Equipment||(!removedExpiry&&exp!=expected.Expiration)
            ||script.Section("impossible contents")!=expected.Impossible||script.Section("grade")!="1"
            ||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1")
            throw new InvalidDataException("Quality box source differs from verified native source family");
        // Only the silver box carries a cooldown and exchange metadata; an added section must not
        // pass as native declaration.
        bool silver=id==490013009;
        if(silver?(script.Section("cool time")!="1000"||script.Section("need material").Length==0||script.Section("purchase limit").Length==0)
            :script.Section("cool time").Length!=0||script.Section("need material").Length!=0||script.Section("purchase limit").Length!=0)
            throw new InvalidDataException("Event quality box source metadata differs from its native declaration");
        // need material and purchase limit stay exchange metadata, not an extra C81 debit.
        var template=LocalPvfItemTemplates.ParseGm(id,false,text,hash)
            ??throw new InvalidDataException("Quality box source template is unavailable");
        if(!template.PvfGiftItem||template.ResourceHash!=requiredHash)
            throw new InvalidDataException("Quality box acquisition lost its intact source identity");
        return template;
    }
}
public sealed partial class LocalCommerceCatalog
{
    private LocalQualityBoxCatalog? _qualityBoxes;
    public LocalQualityBoxCatalog QualityBoxes=>_qualityBoxes??=new(_resources);
    public int PrepareQualityBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology=null)
    {int count=QualityBoxes.Prepare(roots,items,mythology);items.RegisterGiftTemplates(QualityBoxes.Templates);return count;}
}

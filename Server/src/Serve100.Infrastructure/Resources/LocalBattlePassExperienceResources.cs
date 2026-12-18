using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalBattlePassExperienceResources:ILocalBattlePassExperienceItemCatalog
{
    private readonly CommerceResourceTexts _resources;
    private ImmutableDictionary<uint,LocalBattlePassExperienceItemDefinition> _items=ImmutableDictionary<uint,LocalBattlePassExperienceItemDefinition>.Empty;
    public LocalBattlePassExperienceResources(PvfResourceProvider resources):this(new CommerceResourceTexts(resources)){}
    internal LocalBattlePassExperienceResources(CommerceResourceTexts resources)=>_resources=resources;
    public LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint id)=>_items.GetValueOrDefault(id);
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_items.Values.Select(item=>item.Template);
    public int Prepare(IEnumerable<uint> ids)=>Prepare(ids,_resources.BudgetPolicy.IsClient110);
    internal int Prepare(IEnumerable<uint> ids,bool isClient110)
    {
        var next=_items.ToBuilder();
        uint[] roots=ids.Distinct().ToArray();
        if(roots.Length>32768)throw new InvalidDataException("Battle Pass experience source root set exceeds its preparation budget");
        foreach(uint id in roots)
        {
            if(next.ContainsKey(id)||_resources.TryResolve("stackable",id) is not {} path)continue;
            string text=_resources.Text(path);
            if(!text.Contains("`[battle pass exp up]`",StringComparison.Ordinal))continue;
            if(next.Count>=32768)throw new InvalidDataException("Battle Pass experience catalog exceeds its lifetime source budget");
            try{next[id]=Parse(id,text,_resources.Hash(path),isClient110);}
            catch(InvalidDataException) when(isClient110){continue;}
            catch(InvalidDataException error){throw new InvalidDataException($"Battle Pass experience source {id} is incomplete: {error.Message}",error);}
        }
        _items=next.ToImmutable();return _items.Count;
    }
    public static LocalBattlePassExperienceItemDefinition Parse(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=isClient110
            ?["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
                "weight","icon","icon mark","icon marks","/icon marks","field image","stackable type","move wav","expiration date","stack limit",
                "action type","/action type","action usable place","/action usable place","use action packet",
                "impossible contents","/impossible contents","daily delete item",
                "purchase limit","/purchase limit","need material","/need material"]
            :["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
                "weight","icon","icon mark","field image","stackable type","move wav","expiration date","stack limit",
                "action type","/action type","action usable place","/action usable place","use action packet",
                "impossible contents","/impossible contents","daily delete item"];
        if(script.Fields.Any(field=>!allowed.Contains(field.Name,StringComparer.Ordinal))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Battle Pass experience item has unsupported or repeated action/source metadata");
        foreach(string optionalBlock in new[]{"icon marks","purchase limit","need material"})
            if(script.Fields.Any(field=>field.Name==optionalBlock)!=script.Fields.Any(end=>end.Name=="/"+optionalBlock&&end.Value.Length==0))
                throw new InvalidDataException("Battle Pass experience item block is incomplete: "+optionalBlock);
        foreach(string name in new[]{"usable job","action type","action usable place"})
        {
            var field=script.Fields.SingleOrDefault(field=>field.Name==name);
            if(field is null||!script.Fields.Any(end=>end.Name=="/"+name&&end.Start==field.End&&end.Value.Length==0))
                throw new InvalidDataException("Battle Pass experience item block is incomplete: "+name);
        }
        if(script.Fields.Any(field=>field.Name=="impossible contents")
            &&(script.Section("impossible contents")!="`ban redeemitem`"||!script.Fields.Any(field=>field.Name=="/impossible contents"&&field.Value.Length==0))
            ||script.Fields.Any(field=>field.Name=="daily delete item")&&script.Section("daily delete item")!="1")
            throw new InvalidDataException("Battle Pass experience item deletion or content restriction is unsupported");
        var action=Regex.Match(script.Section("action type"),@"^`\[battle pass exp up\]`\s+([1-9]\d*)$",RegexOptions.CultureInvariant);
        if(!action.Success||!int.TryParse(action.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int amount)
            ||script.Section("stackable type")!="`[waste]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"||script.Section("use action packet")!="1")
            throw new InvalidDataException("Battle Pass experience item needs its exact battle-pass-experience action packet and ordinary source");
        string places=script.Section("action usable place");
        if(!Regex.IsMatch(places,@"^`\[(?:village|seria room|dont use assult)\]`(?:\s+`\[(?:village|seria room|dont use assult)\]`)*$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Battle Pass experience item usable places are unsupported");
        var usable=Regex.Matches(places,@"`\[([^\]]+)\]`").Select(match=>match.Groups[1].Value).ToImmutableArray();
        if(usable.Distinct().Count()!=usable.Length||!usable.Any(place=>place is "village" or "seria room"))throw new InvalidDataException("Battle Pass experience item usable places are repeated or have no supported town");
        var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120)
            throw new InvalidDataException("Battle Pass experience item lacks a complete ordinary acquisition source");
        return new(template,amount,usable);
    }
}

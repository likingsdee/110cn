using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Native visual rows are eight fields and create an immediate character service.</summary>
public sealed class LocalCashNameTagCatalog : ILocalCashNameTagCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private ImmutableDictionary<uint,LocalCashNameTagOffer> _offers=ImmutableDictionary<uint,LocalCashNameTagOffer>.Empty;
    private ImmutableDictionary<uint,LocalNameTagTemplate> _templates=ImmutableDictionary<uint,LocalNameTagTemplate>.Empty;
    private bool _prepared;
    public ImmutableArray<LocalCashNameTagOffer> Offers=>_prepared?_offers.Values.OrderBy(x=>x.Commodity).ToImmutableArray()
        :throw new InvalidOperationException("Name tag catalog must be prepared before enumeration");
    public ImmutableArray<uint> TemplateIds=>_templates.Keys.Order().ToImmutableArray();
    public LocalCashNameTagCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalCashNameTagCatalog(CommerceResourceTexts resources)=>_resources=resources;
    private LocalCashNameTagCatalog(){ }

    public int Prepare()
    {
        if(_prepared)return _offers.Count;
        var resources=_resources!;
        PrepareCore(resources.Text("etc/(r)cerashop.etc"),id=>
        {
            string path=resources.Resolve("equipment",id);return(resources.Text(path),resources.Hash(path));
        },resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"),resources.BudgetPolicy.IsClient110);
        return _offers.Count;
    }
    public static LocalCashNameTagCatalog Parse(string cerashop,
        IReadOnlyDictionary<uint,(string Definition,string Hash)> equipment,string coupons="",string bonuses="",bool isClient110=false)
    {
        var result=new LocalCashNameTagCatalog();
        result.PrepareCore(cerashop,id=>equipment.TryGetValue(id,out var source)?source:
            throw new InvalidDataException("Name tag template is absent"),coupons,bonuses,isClient110);return result;
    }
    private void PrepareCore(string cerashop,Func<uint,(string Definition,string Hash)> read,string coupons,string bonuses,bool isClient110=false)
    {
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"discount list"));
        var couponRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(coupons,"coupon"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||couponRows.Length%3!=0)
            throw new InvalidDataException("Name tag supplemental purchase policy is malformed");
        var unsupported=Enumerable.Range(0,restrictions.Length/5).Select(i=>restrictions[i*5+1])
            .Concat(Enumerable.Range(0,discounts.Length/2).Select(i=>discounts[i*2]))
            .Concat(Enumerable.Range(0,couponRows.Length/3).Select(i=>couponRows[i*3+2]))
            .Concat(CommerceResourceTexts.Numbers(bonuses)).ToHashSet();
        var pointItems=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(cerashop,"buy only cera point")).ToHashSet();
        string text=CommerceResourceTexts.Block(cerashop,"visual");
        var rows=Regex.Matches(text,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(\d+)\s+(-?\d+)\s+(\d+)\s+`([^`]+)`\s+(-?\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Name tag visual catalog is not complete eight-field rows");
        var offers=ImmutableDictionary.CreateBuilder<uint,LocalCashNameTagOffer>();
        var templates=new Dictionary<uint,LocalNameTagTemplate?>();var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint commodity=Unsigned(row.Groups[1].Value),id=Unsigned(row.Groups[2].Value);
            if(commodity is 0 or uint.MaxValue||!seen.Add(commodity))throw new InvalidDataException("Name tag commodity is invalid or duplicated");
            uint days=Unsigned(row.Groups[4].Value),cera=Unsigned(row.Groups[6].Value);
            if(row.Groups[3].Value!="-1"||row.Groups[5].Value!="0"||row.Groups[8].Value!="0"
                ||days is not (7 or 30)||cera is 0 or >int.MaxValue||unsupported.Contains(commodity)||pointItems.Contains(id))continue;
            if(!templates.TryGetValue(id,out var template))
            {
                try{var source=read(id);template=ParseTemplate(id,source.Definition,source.Hash,isClient110);}
                catch(InvalidDataException){template=null;}
                templates.Add(id,template);
            }
            if(template is not null)offers.Add(commodity,new(commodity,template,days,cera));
        }
        _offers=offers.ToImmutable();_templates=_offers.Values.Select(x=>x.Template).DistinctBy(x=>x.TemplateId).ToImmutableDictionary(x=>x.TemplateId);
        _prepared=true;
    }
    private static uint Unsigned(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)?result:
        throw new InvalidDataException("Name tag unsigned value exceeds its native range");

    public static LocalNameTagTemplate ParseTemplate(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);var fields=script.Fields;
        if(fields.Count==0||!string.IsNullOrWhiteSpace(text.Replace("\r","")[..fields[0].Start]))
            throw new InvalidDataException("Name tag resource has unsupported leading content");
        string[] scalar=["name","name2","explain","flavor text","attach type","rarity","weight","minimum level","icon","equipment type",
            "sub type","move wav","physical attack","physical defense","magical attack","magical defense","attack speed","cast speed","move speed",
            "name tag bar height rate","name tag bar alpha"];
        string[] blocks=["usable job","name tag img","name tag offset","name tag bar offset","impossible equip module"];
        var allowed=scalar.Concat(blocks).Concat(blocks.Select(x=>"/"+x)).ToHashSet(StringComparer.Ordinal);
        if(!isClient110 && fields.Any(f=>!allowed.Contains(f.Name)))throw new InvalidDataException("Name tag contains an unsupported resource field");
        foreach(string name in scalar.Concat(blocks))
        {
            int count=fields.Count(f=>f.Name==name);
            bool optional=name is "name2" or "flavor text" || (isClient110 && name is "move wav" or "physical attack" or "physical defense" or "magical attack" or "magical defense" or "attack speed" or "cast speed" or "move speed" or "name tag bar height rate" or "name tag bar alpha" or "impossible equip module");
            if(count>1||count==0&&!optional)throw new InvalidDataException("Name tag resource field is absent or ambiguous: "+name);
        }
        foreach(string name in blocks)
        {
            if(isClient110 && name=="impossible equip module" && !fields.Any(f=>f.Name==name))continue;
            int index=fields.ToList().FindIndex(f=>f.Name==name);
            if(index<0||index+1>=fields.Count||fields[index+1].Name!="/"+name||fields[index+1].Value.Length!=0
                ||fields.Count(f=>f.Name=="/"+name)!=1)throw new InvalidDataException("Name tag block is incomplete: "+name);
        }
        string Field(string name)=>script.Section(name);
        foreach(string name in new[]{"name","name2","explain","flavor text"})
            if(fields.Any(f=>f.Name==name)&&!Regex.IsMatch(Field(name),@"^`[^`]*`$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
                throw new InvalidDataException("Name tag display string is malformed");
        void Exact(string name,string expected)
        {
            if(Regex.Replace(Field(name),@"\s+"," ")!=expected)throw new InvalidDataException("Name tag resource policy is unsupported: "+name);
        }
        Exact("equipment type","`[name tag]` 1");
        string attachType=Regex.Replace(Field("attach type"),@"\s+"," ");
        if(attachType is not ("`[sealing]`" or "`[trade]`"))
            throw new InvalidDataException("Name tag resource policy is unsupported: attach type");
        Exact("usable job","`[all]`");
        if(!isClient110)
        {
            Exact("minimum level","1");Exact("rarity","2");Exact("weight","0");Exact("sub type","0");Exact("move wav","`NAME_TOUCH`");
            foreach(string name in new[]{"physical attack","physical defense","magical attack","magical defense"})Exact(name,"3");
            foreach(string name in new[]{"attack speed","cast speed","move speed"})Exact(name,"10");
            Exact("impossible equip module","`[pvp type]` `[pvp]` `[fair pvp]`");Exact("name tag bar height rate","1");
        }
        var icon=Regex.Match(Field("icon"),@"^`([^`]+)`\s+(\d+)$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!icon.Success||Unsigned(icon.Groups[2].Value)>int.MaxValue)throw new InvalidDataException("Name tag icon is malformed");
        var image=Regex.Match(Field("name tag img"),@"^`([^`]+)`\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!image.Success)throw new InvalidDataException("Name tag image record is malformed");
        int Integer(string value)=>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int result)?result:
            throw new InvalidDataException("Name tag visual integer is outside the native range");
        ImmutableArray<int> Triple(string value)
        {
            if(!Regex.IsMatch(value,@"^-?\d+\s+-?\d+\s+-?\d+$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
                throw new InvalidDataException("Name tag offset vector is malformed");
            return value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(Integer).ToImmutableArray();
        }
        var visual=new LocalNameTagVisual(image.Groups[1].Value,Enumerable.Range(2,3).Select(i=>Integer(image.Groups[i].Value)).ToImmutableArray(),
            Triple(Field("name tag offset")),1,Integer(Field("name tag bar alpha")),Triple(Field("name tag bar offset")));
        var template=new LocalNameTagTemplate(id,hash,1,ushort.MaxValue,visual,LocalCashNameTagRules.VerifiedEffects,LocalCashNameTagRules.UnavailableModules);
        LocalCashNameTagRules.RequireTemplate(template);return template;
    }
    public LocalNameTagTemplate? FindTemplate(uint templateId)
    {
        if(!_prepared)throw new InvalidOperationException("Name tag catalog must be prepared before requests");
        return _templates.GetValueOrDefault(templateId);
    }
    public void RequireCurrent(LocalNameTagState? state)
    {
        LocalCashNameTagRules.RequireState(state);
        if(state is not null&&(FindTemplate(state.TemplateId) is not {} template
            ||!string.Equals(template.ResourceHash,state.ResourceHash,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Saved name tag has no matching complete resource version");
    }
    public LocalCashNameTagOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel)
    {
        if(!_prepared)throw new InvalidOperationException("Name tag catalog must be prepared before requests");
        if(avatarFlag!=0||abilityId!=byte.MaxValue||purchaseModel is not (0 or byte.MaxValue)||!_offers.TryGetValue(commodity,out var offer))
            throw new InvalidDataException("Name tag commodity or native purchase selection is unavailable");
        LocalCashNameTagRules.RequireBuyer(character,offer);return offer;
    }
}

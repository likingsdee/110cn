using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    public const uint InheritanceVoucherTemplateId=490709547;
    public ILocalEmblemCatalog? InheritanceEmblems {get;init;}
    private sealed record InheritanceRules(
        ImmutableArray<(uint MaterialId,uint Count)> CostOptions,
        ImmutableArray<(int SourceMin,int SourceMax,int TargetMin,int TargetMax)> LevelPairs,
        ImmutableArray<uint> SourceRarities,ImmutableArray<uint> TargetRarities,string Hash);
    private InheritanceRules? _inheritanceRules;
    private bool _inheritancePrepared;
    private IEnumerable<uint> InheritanceMaterialIds=>(_inheritanceRules is {} r
        ? r.CostOptions.Where(o=>o.MaterialId!=0).Select(o=>o.MaterialId)
        : Array.Empty<uint>())
        .Concat(_portableDevices.Values.Where(v=>v.Method==LocalEquipmentCraftMethod.Inheritance).Select(v=>v.TemplateId));
    private void PrepareInheritanceRules()
    {
        if(_inheritancePrepared)return;
        const string path="etc/equipmentupgradesystem.etc";
        if(_resources.OptionalText(path) is {} text)
        {
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            var blocks=Regex.Matches(text,@"(?ims)^\[equip inherit\]\s*(.*?)^\[/equip inherit\][ \t]*$");
            if(blocks.Count>1)throw new InvalidDataException("Duplicate inheritance rule block");
            if(blocks.Count==1)
            {
                var s=new GiftResourceScript(blocks[0].Groups[1].Value);
                uint[] Numbers(string name)=>GiftResourceScript.Integers(s.Section(name));
                if(isClient110 && s.Fields.Any(f=>f.Name=="material"))
                {
                    var mats=Numbers("material");
                    if(mats.Length<2 || mats.Length%2!=0)throw new InvalidDataException("Invalid 110CN inheritance materials");
                    var options=ImmutableArray.CreateBuilder<(uint MaterialId,uint Count)>();
                    for(int i=0;i<mats.Length;i+=2)
                    {
                        if(mats[i+1]==0)throw new InvalidDataException("Invalid 110CN inheritance material count");
                        options.Add((mats[i],mats[i+1]));
                    }
                    var levels=Numbers("level range");
                    var source=Numbers("material rarity list");var target=Numbers("result rarity list");
                    if(options.Count==0||levels.Length==0||levels.Length%4!=0||levels.Any(v=>v is <1 or >110)
                        ||source.Length==0||target.Length==0)
                        throw new InvalidDataException("Invalid 110CN inheritance costs or eligibility ranges");
                    var pairs=ImmutableArray.CreateBuilder<(int,int,int,int)>();
                    for(int i=0;i<levels.Length;i+=4)
                        pairs.Add(((int)levels[i],(int)levels[i+1],(int)levels[i+2],(int)levels[i+3]));
                    _inheritanceRules=new(options.ToImmutable(),pairs.ToImmutable(),source.ToImmutableArray(),target.ToImmutableArray(),_resources.Hash(path));
                }
                else
                {
                    string[] known=["inherit material index","inherit cost","check condition info","/check condition info",
                        "level range","/level range","material rarity list","/material rarity list","result rarity list","/result rarity list"];
                    if(s.Fields.Any(f=>!known.Contains(f.Name))||s.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
                        throw new InvalidDataException("Unsupported inheritance rule fields");
                    var material=Numbers("inherit material index");var cost=Numbers("inherit cost");var levels=Numbers("level range");
                    var source=Numbers("material rarity list");var target=Numbers("result rarity list");
                    if(material.Length!=1||material[0]==0||cost.Length!=1||cost[0]==0||levels.Length!=4
                        ||levels.Any(v=>v is <1 or >100)||levels[0]>levels[1]||levels[2]>levels[3]
                        ||source.Length==0||target.Length==0||source.Concat(target).Any(v=>v is not (3 or 4 or 6 or 7))
                        ||source.Distinct().Count()!=source.Length||target.Distinct().Count()!=target.Length)
                        throw new InvalidDataException("Invalid inheritance costs or eligibility ranges");
                    _inheritanceRules=new([(material[0],cost[0])],[((int)levels[0],(int)levels[1],(int)levels[2],(int)levels[3])],
                        source.ToImmutableArray(),target.ToImmutableArray(),_resources.Hash(path));
                }
            }
        }
        _inheritancePrepared=true;
    }
    public LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source,LocalEquipmentCraftEquipmentDefinition target)
        =>QuoteInheritance(source,target,-1);
    public LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source,LocalEquipmentCraftEquipmentDefinition target,int costOptionId)
    {
        var r=_inheritanceRules??throw new InvalidDataException("Equipment inheritance resource is unavailable");
        bool levelMatch=r.LevelPairs.Any(p=>source.MinimumLevel>=p.SourceMin&&source.MinimumLevel<=p.SourceMax
            &&target.MinimumLevel>=p.TargetMin&&target.MinimumLevel<=p.TargetMax);
        if(source.InheritanceCategory is null||source.InheritanceCategory!=target.InheritanceCategory
            ||!levelMatch
            ||!r.SourceRarities.Contains((uint)source.Rarity)||!r.TargetRarities.Contains((uint)target.Rarity))
            throw new InvalidDataException("Inheritance requires eligible same-kind nontradable equipment");
        (uint MaterialId,uint Count) selected;
        if(r.CostOptions.Length==1)
        {
            selected=r.CostOptions[0];
        }
        else if(costOptionId<0)
        {
            selected=r.CostOptions[0];
        }
        else
        {
            int byId=-1;
            for(int i=0;i<r.CostOptions.Length;i++)
            {
                if(r.CostOptions[i].MaterialId==(uint)costOptionId){byId=i;break;}
            }
            if(byId>=0)
                selected=r.CostOptions[byId];
            else if(costOptionId<r.CostOptions.Length)
                selected=r.CostOptions[costOptionId];
            else
                throw new InvalidDataException("Unsupported inheritance cost option");
        }
        return selected.MaterialId==0
            ? new(selected.Count,0,0,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=r.Hash}
            : new(0,selected.MaterialId,selected.Count,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=r.Hash};
    }
    private LocalEquipmentPortableDefinition ParseInheritanceVoucher(uint id,string path,string text)
    {
        if(_resources.BudgetPolicy.IsClient110)
        {
            var limits=CraftTokens(CommerceResourceTexts.Section(text,"check usable itemlevel").Trim());
            int minLv=1,maxLv=110;
            if(limits.Length==2){minLv=CraftInt(limits[0],200);maxLv=CraftInt(limits[1],200);}
            return new(id,LocalEquipmentCraftMethod.Inheritance,minLv,maxLv,_resources.Hash(path));
        }
        if(id!=InheritanceVoucherTemplateId)throw new InvalidDataException("Unconfirmed inheritance voucher");
        var s=new GiftResourceScript(text);
        string[] known=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "icon","stackable type","move wav","expiration date","action type","/action type","check usable itemlevel",
            "action usable place","/action usable place","item category","/item category"];
        if(s.Fields.Any(f=>!known.Contains(f.Name))||s.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||s.Section("action type")!="`[portable inherit]` 0 30"||s.Section("check usable itemlevel")!="100 100"
            ||s.Section("minimum level")!="1"||s.Section("usable job")!="`[all]`"||s.Section("attach type")!="`[account]`"
            ||s.Section("stackable type")!="`[town and dungeon]` 0"||s.Section("item category")!="`event`"
            ||s.Section("action usable place")!="`[village]` `[seria room]` `[dont use assult]`")
            throw new InvalidDataException("Inheritance voucher differs from its complete native resource contract");
        _=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
        return new(id,LocalEquipmentCraftMethod.Inheritance,100,100,_resources.Hash(path));
    }
}

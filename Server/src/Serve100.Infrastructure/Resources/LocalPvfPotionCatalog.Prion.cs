using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition PrionPotion(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        var allowed=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "cool time","icon","stackable type","move wav","expiration date","fatiguetime monthly delete",
            "cooltime maintenance","cooltime group","stack limit","action usable place","/action usable place",
            "impossible contents","/impossible contents","purchase limit","/purchase limit","need material","/need material"
        };
        if(script.Fields.Any(f=>!allowed.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Prion potion contains unknown or repeated effects");
        string Value(string name)=>Regex.Replace(script.Section(name),@"\s+"," ").Trim();
        foreach(string name in new[]{"usable job","action usable place","impossible contents"})
        {
            int at=script.Fields.ToList().FindIndex(f=>f.Name==name);
            if(at<0||at+1>=script.Fields.Count||script.Fields[at+1].Name!="/"+name||script.Fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Prion potion has an incomplete permission block");
        }
        string places=template.TemplateId==490709690?"`[village]` `[seria room]`":"`[village]` `[seria room]` `[dont use assult]`";
        bool market=template.TemplateId==490709559;
        if(Value("stackable type")!="`[expert town potion]` 0"||Value("grade")!="1"||Value("rarity")!="3"
            ||Value("usable job")!="`[all]`"||Value("attach type")!="`[account]`"||Value("minimum level")!="100"
            ||Value("cool time")!="60000"||Value("cooltime group")!="490709559"||Value("cooltime maintenance")!="1 1 1"
            ||Value("stack limit")!="1000"||Value("action usable place")!=places||Value("impossible contents")!="`ban redeemitem`"
            ||(!market&&script.Fields.Any(f=>f.Name=="fatiguetime monthly delete"))
            ||market&&(Value("fatiguetime monthly delete")!=""||Value("purchase limit")!="`account` `weekly` 2"||Value("need material")!="490709560 8"
                ||Value("expiration date")!="")
            ||!market&&((Value("expiration date") is not "" && Value("expiration date")!=(template.TemplateId==490709690?"`2030-01-13 06:00:00`":"`2030-10-28 06:00:00`"))
                ||script.Fields.Any(f=>f.Name is "purchase limit" or "need material")))
            throw new InvalidDataException("Prion potion differs from its matched town-only five-entry resource");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Prion potion acquisition metadata differs from its complete resource");
        return new(template.TemplateId,template.ResourceHash,100,255,ushort.MaxValue,null,null,60000,LocalPrionPotionRules.CooldownGroup)
            {AcquisitionTemplate=acquired,PrionEntries=LocalPrionPotionRules.Entries,KeepCooldownOnRevival=true,KeepCooldownOnDungeonReturn=true};
    }
}

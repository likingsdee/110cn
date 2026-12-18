using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition ArbitratorGaugePotion(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        var allowed=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","icon","stackable type","move wav","action type","/action type",
            "action usable place","/action usable place","fatiguetime monthly delete"
        };
        if(script.Fields.Any(field=>!allowed.Contains(field.Name))||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Arbitrator gauge potion has unknown or repeated resource fields");
        var fields=script.Fields.ToList();
        foreach(string name in new[]{"usable job","action type","action usable place"})
        {
            int at=fields.FindIndex(field=>field.Name==name);
            if(at<0||at+1>=fields.Count||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Arbitrator gauge potion requires a complete resource block: "+name);
        }
        string Value(string name)=>Regex.Replace(script.Section(name),@"\s+"," ").Trim();
        if(Value("stackable type")!="`[etc]` 0"||Value("action type")!="`[arbitrator gauge up]` 100"
            ||Value("action usable place")!="`[village]` `[seria room]` `[dont use assult]`"
            ||Value("attach type")!="`[account]`"||Value("usable job")!="`[all]`"||Value("minimum level")!="1"
            ||!fields.Any(field=>field.Name=="fatiguetime monthly delete"&&field.Value.Length==0))
            throw new InvalidDataException("Arbitrator gauge potion differs from its native town-only +100 resource");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Arbitrator gauge potion acquisition metadata differs from the PVF source");
        return new(template.TemplateId,template.ResourceHash,1,255,ushort.MaxValue,null,null,0,null)
            {AcquisitionTemplate=acquired,ArbitratorGaugeAward=LocalArbitratorGaugeRules.GuideLine};
    }
}

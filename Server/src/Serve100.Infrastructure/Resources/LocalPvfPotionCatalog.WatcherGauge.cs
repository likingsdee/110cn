using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition WatcherGaugeBox(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        var allowed=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","grade","rarity","usable job","/usable job","attach type","price","cool time",
            "icon","stackable type","move wav","action type","/action type","stack limit",
            "impossible contents","/impossible contents","action usable place","/action usable place"
        };
        if(script.Fields.Any(f=>!allowed.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Watcher gauge box contains unknown or repeated resource fields");
        string Value(string name)=>Regex.Replace(script.Section(name),@"\s+"," ").Trim();
        foreach(string name in new[]{"usable job","action type","impossible contents","action usable place"})
        {
            int at=script.Fields.ToList().FindIndex(f=>f.Name==name);
            if(at<0||at+1>=script.Fields.Count||script.Fields[at+1].Name!="/"+name||script.Fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Watcher gauge box requires a complete resource block: "+name);
        }
        if(Value("stackable type")!="`[waste]` 0"||Value("action type")!="`[add watcher gauge]` 30000"
            ||Value("action usable place")!="`[village]`"||Value("cool time")!="1000"||Value("stack limit")!="1000"
            ||Value("attach type")!="`[trade]`"||Value("usable job")!="`[all]`"||Value("grade")!="1"
            ||Value("rarity")!="2"||Value("price")!="0"||Value("impossible contents")!="`ban redeemitem`")
            throw new InvalidDataException("Watcher gauge box differs from its matched town-only30000 source");
        var acquired=LocalPvfItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Watcher gauge box acquisition metadata differs from its complete source");
        return new(template.TemplateId,template.ResourceHash,1,255,ushort.MaxValue,null,null,1000,null)
            {AcquisitionTemplate=acquired,WatcherGaugeAward=30000};
    }
}

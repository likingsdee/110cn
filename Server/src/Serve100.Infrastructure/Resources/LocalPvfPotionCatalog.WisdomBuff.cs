using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition WisdomBuffPotion(LocalItemTemplate template,string text)
    {
        if(template.TemplateId==LocalWisdomBuffPotionRules.TrackingItem)return WisdomTrackingPotion(template,text);
        var script=new GiftResourceScript(text);
        var allowed=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "cool time","icon","stackable type","move wav","expiration date","cooltime maintenance","stack limit",
            "usable event","action usable place","/action usable place","impossible contents","/impossible contents"
        };
        if(script.Fields.Any(f=>!allowed.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Wisdom buff contains unknown or repeated resource fields");
        string Value(string name)=>Regex.Replace(script.Section(name),@"\s+"," ").Trim();
        foreach(string name in new[]{"usable job","action usable place","impossible contents"})
        {
            int at=script.Fields.ToList().FindIndex(f=>f.Name==name);
            if(at<0||at+1>=script.Fields.Count||script.Fields[at+1].Name!="/"+name||script.Fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Wisdom buff has an incomplete permission block");
        }
        if(template.TemplateId!=LocalWisdomBuffPotionRules.Item||Value("stackable type")!="`[expert town potion]` 0"
            ||Value("grade")!="1"||Value("rarity")!="3"||Value("usable job")!="`[all]`"
            ||Value("attach type")!="`[account]`"||Value("minimum level")!="96"
            ||Value("cool time")!="60000"||Value("cooltime maintenance")!="1 1 1"
            ||(Value("expiration date") is not ("" or "`2030-06-17 06:00:00`"))||Value("stack limit")!="1000"
            ||Value("usable event")!="2284"||Value("action usable place")!="`[village]` `[seria room]`"
            ||Value("impossible contents")!="`ban redeemitem`"
            ||script.Fields.Any(f=>f.Name=="cooltime group"))
            throw new InvalidDataException("Wisdom buff differs from its matched town-only five-entry resource");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Wisdom buff acquisition differs from its resource");
        return new(template.TemplateId,template.ResourceHash,96,255,ushort.MaxValue,null,null,60000,null)
            {AcquisitionTemplate=acquired,WisdomEntries=LocalWisdomBuffPotionRules.Entries,KeepCooldownOnRevival=true,KeepCooldownOnDungeonReturn=true};
    }

    private static LocalPotionDefinition WisdomTrackingPotion(LocalItemTemplate template,string text)
    {
        var script=new GiftResourceScript(text);
        var expected=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["grade"]="1",["rarity"]="3",["usable job"]="`[all]`",["/usable job"]="",
            ["attach type"]="`[free]`",["minimum level"]="1",["cool time"]="10000",["stackable type"]="`[expert town potion]` 0",
            ["cooltime group"]="800",["expert type"]="`[alchemist]`",["cooltime maintenance"]="1 1 1",
            ["effect maintenance"]="1 1 1 0",["stat change duration"]="1800000 `myself`",
            ["action usable place"]="`[village]`",["/action usable place"]=""
        };
        string[] metadata=["name","explain","weight","icon","field image","item group name","move wav"];
        if(script.Fields.Any(field=>!expected.ContainsKey(field.Name)&&!metadata.Contains(field.Name,StringComparer.Ordinal))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1)
            ||expected.Any(pair=>!script.Fields.Any(field=>field.Name==pair.Key)
                ||Regex.Replace(script.Section(pair.Key),@"\s+"," ").Trim()!=pair.Value))
            throw new InvalidDataException("Wisdom tracking potion differs from its complete thirty-minute town resource");
        foreach(string name in new[]{"usable job","action usable place"})
        {
            int at=script.Fields.ToList().FindIndex(field=>field.Name==name);
            if(at+1>=script.Fields.Count||script.Fields[at+1].Name!="/"+name)
                throw new InvalidDataException("Wisdom tracking potion has an incomplete permission block");
        }

        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Wisdom tracking potion acquisition differs from its resource");
        var definition=new LocalPotionDefinition(template.TemplateId,template.ResourceHash,1,255,ushort.MaxValue,null,null,
            LocalWisdomBuffPotionRules.TrackingCooldownMilliseconds,LocalWisdomBuffPotionRules.TrackingCooldownGroup)
            {AcquisitionTemplate=acquired,WisdomEntries=LocalWisdomBuffPotionRules.Entries,KeepCooldownOnRevival=true,KeepCooldownOnDungeonReturn=true};
        LocalWisdomBuffPotionRules.ValidateDefinition(definition);
        return definition;
    }
}

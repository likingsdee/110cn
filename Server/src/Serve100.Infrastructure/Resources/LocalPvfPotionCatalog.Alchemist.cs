using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition AlchemistPotion(LocalItemTemplate template,string text)
    {
        if(!LocalItemRules.ValidTemplate(template)||LocalAlchemistPotionRules.Contract(template.TemplateId) is not {} contract)
            throw new InvalidDataException("Alchemist potion source template is unavailable");

        var script=new GiftResourceScript(text);
        var metadata=new HashSet<string>(StringComparer.Ordinal)
        {
            "name","explain","flavor text","grade","rarity","weight","price","value","icon","field image","move wav",
            "item group name","icon mark"
        };
        if(template.TemplateId==2600655)
        {
            // ptn_warrior.stk (勇士之吼秘药) carries shop/crafting [need material] 3037 20 metadata and omits default 0 0 0 0 [effect maintenance].
            metadata.Add("need material");
            metadata.Add("/need material");
        }
        var expected=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["usable job"]="`[all]`",["/usable job"]="",["attach type"]="`[free]`",["stackable type"]="`[waste]` 0",
            ["expert type"]="`[alchemist]`",
            ["minimum level"]=contract.MinimumLevel.ToString(CultureInfo.InvariantCulture),
            ["cool time"]=contract.CooldownMilliseconds.ToString(CultureInfo.InvariantCulture)
        };
        var effect=contract.Effect;
        if(contract.CooldownGroup is {} cooldown)expected.Add("cooltime group",cooldown.ToString(CultureInfo.InvariantCulture));
        if(effect.AppendageGroup!=0)
        {
            expected.Add("appendage group",effect.AppendageGroup.ToString(CultureInfo.InvariantCulture));
            if(template.TemplateId!=2600655||script.Fields.Any(field=>field.Name=="effect maintenance"))
                expected.Add("effect maintenance",effect.EffectMaintenance==0?"0 0 0 0":"1 1 1 0");
            expected.Add("stat change duration",FormattableString.Invariant($"{effect.DurationMilliseconds} `myself`"));
        }
        if(contract.HasFixedStatMetadata)
        {
            // These four resources also declare a raw attack label, while
            // the specialization's timed effect set contains strength/intelligence.
            string property=effect.Kind==LocalAlchemistPotionKind.Strength?"physical attack":"magical attack";
            expected.Add("stat change",FormattableString.Invariant($"`+` {effect.RawAmount} `{property}`"));
            expected.Add("/stat change","");
        }
        switch(effect.Kind)
        {
            case LocalAlchemistPotionKind.AttackBonusPercent:
                expected.Add("stat change",FormattableString.Invariant(
                    $"`%` {effect.RawAmount} `physical attack bonus` `%` {effect.RawAmount} `magical attack bonus`"));
                expected.Add("/stat change","");
                expected.Add("use effect explain","0");
                break;
            case LocalAlchemistPotionKind.FateCoin:
                expected.Add("int data","50 0 30 25 100");
                expected.Add("/int data","");
                break;
            case LocalAlchemistPotionKind.DivineProtection:
                expected.Add("item category","`disible limit dungeon`");
                expected.Add("/item category","");
                goto case LocalAlchemistPotionKind.SacredBlessing;
            case LocalAlchemistPotionKind.SacredBlessing:
                expected.Add("cooltime maintenance","1 1 1");
                break;
            case LocalAlchemistPotionKind.SuperArmor:
                expected.Add("buff",FormattableString.Invariant($"`superarmor` {effect.DurationMilliseconds} `myself` {effect.RawAmount}"));
                break;
        }
        if(script.Fields.Any(field=>!metadata.Contains(field.Name)&&!expected.ContainsKey(field.Name))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1)
            ||expected.Any(pair=>!script.Fields.Any(field=>field.Name==pair.Key)
                ||Regex.Replace(script.Section(pair.Key),@"\s+"," ").Trim()!=pair.Value))
            throw new InvalidDataException("Alchemist potion has missing or unexpected effect, cooldown or qualification fields");
        RequireClosed("usable job");
        foreach(string field in new[]{"stat change","int data","item category"})
            if(expected.ContainsKey(field))RequireClosed(field);

        var (keepOnRevival,keepOnDungeonReturn)=ParseCooltimeMaintenance(script);
        var definition=new LocalPotionDefinition(template.TemplateId,template.ResourceHash,contract.MinimumLevel,byte.MaxValue,ushort.MaxValue,
            null,null,contract.CooldownMilliseconds,contract.CooldownGroup)
            {AcquisitionTemplate=template,AlchemistEffect=effect,KeepCooldownOnRevival=keepOnRevival,KeepCooldownOnDungeonReturn=keepOnDungeonReturn};
        LocalAlchemistPotionRules.Validate(definition);
        return definition;

        void RequireClosed(string field)
        {
            int at=script.Fields.ToList().FindIndex(row=>row.Name==field);
            if(at<0||at+1>=script.Fields.Count||script.Fields[at+1].Name!="/"+field)
                throw new InvalidDataException("Alchemist potion has an incomplete block: "+field);
        }
    }
}

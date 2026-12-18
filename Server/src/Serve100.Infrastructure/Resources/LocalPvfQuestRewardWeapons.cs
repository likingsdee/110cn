using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfQuestRewardWeapons
{
    public static bool Validate(uint id,bool equipment,string text)
    {
        if(!LocalQuestRewardWeapons.IsKnown(id))return false;
        string Field(string tag)=>Regex.Replace(CommerceResourceTexts.Section(text,tag).Trim(),@"\s+"," ");
        (string Jobs,string Skill,string JobSkill,int Type,int Durability,int Level) expected=id switch
        {
            101040193=>("`[swordman]` `[demonic swordman]` `[at swordman]`","","`[swordman]` 33 `[demonic swordman]` 33 `[at swordman]` 95",23,48,25),
            102030225=>("`[fighter]` `[at fighter]`","34","",23,48,25),
            106040148=>("`[mage]` `[at mage]` `[creator mage]`","91","",23,45,25),
            109040035=>("`[thief]`","83","",17,45,25),
            // I-0028: 3258 的 35 级技能门槛武器（同一套 usable job / skill，耐久与类型
            // 与 25 级同族一致，最小等级 35）。
            102030227=>("`[fighter]` `[at fighter]`","34","",23,48,35),
            106040150=>("`[mage]` `[at mage]` `[creator mage]`","91","",23,45,35),
            109040037=>("`[thief]`","83","",17,45,35),
            402030091=>("`[fighter]` `[at fighter]`","34","",19,48,5),
            106040494=>("`[mage]` `[at mage]` `[creator mage]`","91","",19,45,5),
            409040106=>("`[thief]`","83","",17,45,5),
            _=>throw new InvalidDataException("Quest weapon has no verified acquisition rule")
        };
        if(!equipment||Field("usable job")!=expected.Jobs||Field("minimum level")!=expected.Level.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||Field("equipment type")!=$"`[weapon]` {expected.Type}"||Field("durability")!=expected.Durability.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||Field("attach type")!="`[free]`"||Field("required skill")!=expected.Skill||Field("required job skill")!=expected.JobSkill
            ||Regex.Matches(text,@"(?im)^\[required(?: job)? skill\][ \t]*$").Count!=1)
            throw new InvalidDataException("Quest weapon differs from its pinned skill permission and ordinary core");
        return true;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Resource-only qualifications of intact avatar service sources, before their later use.</summary>
internal static class LocalPvfAvatarSourceAcquisition
{
    // Client0522D1C0/0521AB90 and their0007A560/0007A6B0 initializers.
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","all"];
    private static readonly string[] Slots=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar",
        "breast avatar","waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar","weapon","title name",
        "coat","shoulder","pants","shoes","waist","amulet","wrist","ring","support","magic stone","support weapon","earring",
        "creature","artifact red","artifact blue","artifact green","name tag","charm","flag","creature skin","talisman",
        "talisman addition","talisman third","odd","all","skill coat"];

    internal static bool RequireMetadata(GiftResourceScript script)
    {
        string type=script.Section("stackable type");
        bool gift=type=="`[avatar gift]` 0";
        bool ability=script.Fields.Any(f=>f.Name=="avatar select ability change");
        bool giftType=script.Fields.Any(f=>f.Name=="avatar gift type");
        bool period=script.Fields.Any(f=>f.Name=="use only with period avatar");
        if(gift!=giftType || gift && ability || ability && type!="`[etc]` 0" || period && !ability)
            throw new InvalidDataException("Avatar source metadata does not match its complete stackable type");
        if(!gift && !ability)return false;
        if(gift)
        {
            // Token3F4E ->052E0137 ->052F227D stores one signed I32 in resource+A40.
            Signed(script.Section("avatar gift type"));
        }
        else
        {
            // Token4DEB ->052E3657 ->052E987E stores four resource bytes at11BC.
            // These values select the later use UI; acquisition has no selected avatar/detail.
            var match=Regex.Match(script.Section("avatar select ability change"),@"^`\[([^\]]+)\]`\s+`\[([^\]]+)\]`\s+(\d+)\s+([+-]?\d+)$",RegexOptions.CultureInvariant);
            if(!match.Success || !Jobs.Contains(match.Groups[1].Value,StringComparer.Ordinal)
                || !Slots.Contains(match.Groups[2].Value,StringComparer.Ordinal)
                || !uint.TryParse(match.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint grade) || grade>4)
                throw new InvalidDataException("Avatar source ability-change tuple is outside its native grammar");
            Signed(match.Groups[4].Value); // Native stores (I32 > 0), without server-side use execution.
            if(period && script.Section("use only with period avatar").Length!=0)
                throw new InvalidDataException("Avatar source period-only presence flag has arguments");
        }
        RequireMaterials(script);
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script,allowWeekly:true);
        return true;
    }

    internal static bool PlainUnlimited(GiftResourceScript script)=>script.Section("stackable type")=="`[unlimited waste]` 0"
        && !script.Fields.Any(f=>f.Name=="action type");

    private static int Signed(string value)=>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int result)
        ?result:throw new InvalidDataException("Avatar source integer exceeds the native signed I32 range");

    private static void RequireMaterials(GiftResourceScript script)
    {
        var fields=script.Fields.Where(f=>f.Name is "need material" or "/need material").ToArray();
        if(fields.Length==0)return;
        if(fields.Length!=2 || fields[0].Name!="need material" || fields[1].Name!="/need material"
            || fields[1].Value.Length!=0 || script.Fields.ToList().IndexOf(fields[1])!=script.Fields.ToList().IndexOf(fields[0])+1)
            throw new InvalidDataException("Avatar source NPC material block is incomplete");
        uint[] values=GiftResourceScript.Integers(fields[0].Value);
        if(values.Length%2!=0 || values.Any(v=>v is 0 or >int.MaxValue)
            || Enumerable.Range(0,values.Length/2).Select(i=>values[i*2]).Distinct().Count()!=values.Length/2)
            throw new InvalidDataException("Avatar source NPC material pairs are invalid");
    }
}

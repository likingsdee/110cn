using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Validates NPC exchange metadata without turning it into a C64 charge or purchase counter.</summary>
internal static class LocalPvfNpcSourcePurchaseMetadata
{
    internal static void RequireCashAcquisition(GiftResourceScript script,bool allowWeekly=false)
    {
        var purchaseFields=script.Fields.Where(field=>Regex.IsMatch(field.Name,@"(?i)purchase|buy|usable from")).ToArray();
        if(purchaseFields.Length==0)return;
        if(purchaseFields.Any(field=>field.Name is not ("daily purchase limit" or "purchase limit" or "/purchase limit")))
            throw new InvalidDataException("Ordinary cash source has unsupported purchase metadata");
        var limits=purchaseFields.Where(field=>field.Name!="/purchase limit").ToArray();
        if(limits.Length!=1)throw new InvalidDataException("NPC source purchase limit is absent, duplicated or conflicting");

        var limit=limits[0];
        string pattern=limit.Name=="daily purchase limit"?@"^`account`\s+(\d+)$":allowWeekly?@"^`account`\s+`(?:weekly|monthly|accumulate)`\s+(\d+)$":@"^`account`\s+`(?:monthly|accumulate)`\s+(\d+)$";
        var match=Regex.Match(limit.Value,pattern,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success||!int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<=0)
            throw new InvalidDataException("NPC source purchase limit requires a positive signed-I32 account daily, weekly, monthly or cumulative count");

        var fields=script.Fields.ToArray();
        var endings=purchaseFields.Where(field=>field.Name=="/purchase limit").ToArray();
        if(endings.Length>1||endings.Length==1&&(limit.Name!="purchase limit"||endings[0].Value.Length!=0
            ||Array.IndexOf(fields,endings[0])!=Array.IndexOf(fields,limit)+1))
            throw new InvalidDataException("NPC source purchase limit has an unmatched closing field");

        var materials=fields.Where(field=>field.Name=="need material").ToArray();
        var materialEndings=fields.Where(field=>field.Name=="/need material").ToArray();
        if(materials.Length!=1||materialEndings.Length!=1||materialEndings[0].Value.Length!=0
            ||Array.IndexOf(fields,materialEndings[0])!=Array.IndexOf(fields,materials[0])+1)
            throw new InvalidDataException("NPC source purchase metadata requires one complete material block");
        var values=GiftResourceScript.Integers(materials[0].Value);
        if(values.Length%2!=0||values.Any(value=>value is 0 or >int.MaxValue)
            ||Enumerable.Range(0,values.Length/2).Select(index=>values[index*2]).Distinct().Count()!=values.Length/2)
            throw new InvalidDataException("NPC source material requirements have invalid, repeated or unpaired values");
        // AF044 source+678 counters are consumed by C21/707; C64 has separate shop-level policy.
        // Complete acquisition retains this source, but does not charge its NPC materials or counts.
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Freezes the native account-cargo stage table together with its CERA-only immediate services.</summary>
public static class LocalCashAccountCargoCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        var definitions=new Dictionary<uint,string>();
        foreach(var stage in LocalCashAccountCargoRules.Stages)
            if(Regex.IsMatch(block,@"\b"+stage.Commodity.ToString(CultureInfo.InvariantCulture)+@"\b"))
                definitions.Add(stage.TemplateId,resources.Text(resources.Resolve("stackable",stage.TemplateId)));
        if(definitions.Count==0)return [];
        return Parse(script,definitions,resources.Text("etc/accountcargo.etc"),
            resources.Text("etc/chn_cerashop_multibonus.etc"),resources.Text("etc/chn_coupon.etc"));
    }

    public static ImmutableArray<LocalCashOffer> Parse(string script,IReadOnlyDictionary<uint,string> definitions,string accountCargo,
        string bonuses="",string coupons="")
    {
        RequireStages(accountCargo);
        string block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[end..]))throw new InvalidDataException("Cash account cargo row grammar is unsupported");
        double[] restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item")),
            discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list")),
            points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")),
            couponRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(coupons,"coupon")),
            bonusNumbers=CommerceResourceTexts.Numbers(bonuses);
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || couponRows.Length%3!=0)
            throw new InvalidDataException("Cash account cargo supplemental policy grammar is unsupported");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint commodity=Number(row,1);if(!seen.Add(commodity))throw new InvalidDataException("Cash account cargo commodity is duplicated");
            var stage=LocalCashAccountCargoRules.Stages.FirstOrDefault(stage=>stage.Commodity==commodity);if(stage is null)continue;
            uint template=Number(row,2),count=Number(row,3),price=Number(row,6);
            if(template!=stage.TemplateId || count!=1 || Number(row,4)!=0 || Number(row,5)!=0 || price is 0 or >int.MaxValue
                || Number(row,7)!=0 || Number(row,8)!=0 || points.Contains(template) || bonusNumbers.Contains(commodity)
                || Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || Enumerable.Range(0,couponRows.Length/3).Any(i=>couponRows[i*3+2]==commodity))
                throw new InvalidDataException("Cash account cargo service has unsupported identity price currency quantity flags or supplemental policy");
            if(!definitions.TryGetValue(template,out string? definition))throw new InvalidDataException("Cash account cargo display template is absent");
            RequireTemplate(definition);
            result.Add(new(commodity,template,1,price){TargetAccountCargoCapacity=stage.Capacity});
        }
        return result.ToImmutable();
    }

    private static void RequireStages(string text)
    {
        var script=new GiftResourceScript(text);
        if(script.Fields.Any(field=>field.Name is not ("required level" or "upgrade info" or "/upgrade info" or "account cargo end"))
            || !uint.TryParse(script.Section("required level"),NumberStyles.None,CultureInfo.InvariantCulture,out uint openingLevel)
            || openingLevel is 0 or >100 || script.Section("account cargo end").Length!=0)
            throw new InvalidDataException("Native account cargo opening metadata is unsupported");
        string values=script.Section("upgrade info");
        if(!Regex.IsMatch(values,@"^-?\d+(?:\s+-?\d+)*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            throw new InvalidDataException("Native account cargo upgrade table grammar is unsupported");
        int[] numbers=values.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(value=>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:
                throw new InvalidDataException("Native account cargo table exceeds signed32")).ToArray();
        if(numbers.Length%6!=0 || numbers.Length is 0 or >1536)throw new InvalidDataException("Native account cargo table requires complete six-field rows");
        var seen=new HashSet<uint>();int previous=0,previousGold=0;
        for(int at=0;at<numbers.Length;at+=6)
        {
            int capacity=numbers[at],goldLimit=numbers[at+1],material=numbers[at+2],materialCount=numbers[at+3],goldCost=numbers[at+4],commodity=numbers[at+5];
            if(capacity<=previous || capacity>256 || goldLimit<previousGold || material< -1 || materialCount<0 || goldCost<0 || commodity< -1
                || material==-1 && materialCount!=0)
                throw new InvalidDataException("Native account cargo upgrade row is invalid");
            if(commodity!=-1)
            {
                var stage=LocalCashAccountCargoRules.Stages.FirstOrDefault(stage=>stage.Commodity==(uint)commodity);
                if(stage is null || stage.PreviousCapacity!=previous || stage.Capacity!=capacity || material!=-1 || materialCount!=0 || goldCost!=0
                    || !seen.Add((uint)commodity))throw new InvalidDataException("Native account cargo cash stage differs from its supported adjacent service");
            }
            previous=capacity;previousGold=goldLimit;
        }
        if(seen.Count!=LocalCashAccountCargoRules.Stages.Length)throw new InvalidDataException("Native account cargo table is missing a supported cash stage");
    }

    private static void RequireTemplate(string definition)
    {
        var script=new GiftResourceScript(definition);
        if(script.Section("stackable type")!="`[etc]` 0" || script.Section("attach type")!="`[trade]`"
            || script.Section("usable job")!="`[all]`" || script.Section("minimum level")!="1"
            || script.Section("impossible contents")!="`gift`" || script.Section("grade")!="1" || script.Section("rarity")!="2")
            throw new InvalidDataException("Cash account cargo display template eligibility is unsupported");
        string[] allowed=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level","icon","stackable type","move wav","impossible contents"];
        if(script.Fields.Any(field=>!field.Name.StartsWith('/') && !allowed.Contains(field.Name,StringComparer.Ordinal)))
            throw new InvalidDataException("Cash account cargo display template has unsupported additional metadata");
    }

    private static uint Number(Match row,int group)=>uint.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Cash account cargo integer exceeds its native range");
}

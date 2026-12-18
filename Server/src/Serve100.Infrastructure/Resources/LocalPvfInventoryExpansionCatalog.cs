using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepared matched item-etc services; their templates are display facts rather than bag grants.</summary>
public static class LocalPvfInventoryExpansionCatalog
{
    private static readonly uint[] Commodities=[101098,102046,102531];
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc");
        if(string.IsNullOrWhiteSpace(CommerceResourceTexts.Block(script,"item etc")))return [];
        var definitions=new Dictionary<uint,string>();
        foreach(uint template in new uint[]{2660296,2660297,2683675})
            if(resources.TryResolve("stackable",template) is {} path)definitions.Add(template,resources.Text(path));
        return Parse(script,definitions,resources.Text("etc/chn_cerashop_multibonus.etc"));
    }

    public static ImmutableArray<LocalCashOffer> Parse(string script,IReadOnlyDictionary<uint,string> definitions,string bonuses="")
    {
        string block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[end..]))throw new InvalidDataException("Inventory expansion catalog row grammar is unsupported");
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint commodity=Number(row,1);if(!seen.Add(commodity))throw new InvalidDataException("Inventory expansion commodity is duplicated");
            if(!Commodities.Contains(commodity))continue;
            uint template=Number(row,2),count=Number(row,3),cera=Number(row,6);ushort target=LocalInventoryExpansionRules.Target(commodity,template);
            if(target==0 || count!=1 || Number(row,4)!=0 || Number(row,5)!=0 || cera==0 || cera>int.MaxValue
                || Number(row,7)!=0 || Number(row,8)!=0)
                throw new InvalidDataException("Inventory expansion has unsupported price currency quantity or flags");
            if(!definitions.TryGetValue(template,out string? definition))throw new InvalidDataException("Inventory expansion display template is absent");
            RequireTemplate(definition);
            double[] restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
            double[] discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
            if(restrictions.Length%5!=0 || discounts.Length%2!=0
                || Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")).Contains(template)
                || CommerceResourceTexts.Numbers(bonuses).Contains(commodity))
                throw new InvalidDataException("Inventory expansion requires unsupported discount limit point or bonus rules");
            offers.Add(new(commodity,template,1,cera){TargetBagExpansion=target});
        }
        return offers.ToImmutable();
    }

    private static void RequireTemplate(string text)
    {
        if(CommerceResourceTexts.Section(text,"stackable type").Trim()!="`[etc]` 0"
            || CommerceResourceTexts.Section(text,"attach type").Trim()!="`[trade]`"
            || CommerceResourceTexts.Section(text,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Number(text,"minimum level",1)!=1
            || CommerceResourceTexts.Block(text,"impossible contents").Trim()!="`gift`")
            throw new InvalidDataException("Inventory expansion display template has unsupported eligibility or gift rules");
        foreach(Match tag in Regex.Matches(text,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            if(Regex.IsMatch(tag.Groups[1].Value,@"(?i)expiration|expiry|usable period|avatar|creature|artifact|package|contract|action|required|cash|purchase|buy|limit count"))
                throw new InvalidDataException("Inventory expansion display template has unsupported service permissions");
    }
    private static uint Number(Match row,int group)=>uint.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Inventory expansion integer exceeds its supported range");
}

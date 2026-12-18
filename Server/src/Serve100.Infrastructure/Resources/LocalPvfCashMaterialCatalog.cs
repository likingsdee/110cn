using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Purchase/storage of the matched Linus mould; weapon appearance conversion is a separate action.</summary>
public static class LocalPvfCashMaterialCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc");
        if(!Regex.IsMatch(CommerceResourceTexts.Block(script,"item"),@"\b105499\b"))return [];
        return Parse(script,resources.Text(resources.Resolve("stackable",490704427)),resources.Text("etc/chn_cerashop_multibonus.etc"));
    }

    public static ImmutableArray<LocalCashOffer> Parse(string script,string definition,string bonuses="")
    {
        string block=CommerceResourceTexts.Block(script,"item");
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[end..]))throw new InvalidDataException("Cash material row grammar is unsupported");
        bool found=false;
        foreach(Match row in rows)
        {
            if(Number(row,1)!=105499)continue;
            if(found || Number(row,2)!=490704427 || Number(row,3)!=1 || Number(row,4)!=0 || Number(row,5)!=0
                || Number(row,6)!=2590 || Number(row,7)!=0 || Number(row,8)!=0)
                throw new InvalidDataException("Cash material price currency quantity flags or identity are unsupported");
            found=true;
        }
        if(!found)return [];
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 0"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[account]`"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Block(definition,"impossible contents").Trim()!="`gift`")
            throw new InvalidDataException("Cash material requires the matched account-bound material permissions");
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            if(Regex.IsMatch(tag.Groups[1].Value,@"(?i)action|cash|contract|package|purchase|buy|limit count|one a day|usable period|expiration|expiry"))
                throw new InvalidDataException("Cash material requires unsupported acquisition rules");
        // Use the same parser as the actual bag grant, including its expiry/detail rejection.
        LocalPvfItemTemplates.Parse(490704427,false,definition,new string('0',64));
        double[] restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        double[] discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0
            || Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==105499)
            || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==105499)
            || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")).Contains(490704427)
            || CommerceResourceTexts.Numbers(bonuses).Contains(105499))
            throw new InvalidDataException("Cash material requires unsupported limits discount point payment or bonus grants");
        return [new(105499,490704427,1,2590)];
    }

    private static uint Number(Match row,int group)=>uint.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Cash material integer exceeds its supported range");
}

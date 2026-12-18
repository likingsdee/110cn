using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The four matched disguise purchases include both published bonus items in the same grant.</summary>
public static class LocalPvfCashDisguiseCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc");
        string block=CommerceResourceTexts.Block(script,"item etc");
        if(!Regex.IsMatch(block,@"\b10587[2-5]\b"))return [];
        var definitions=new Dictionary<uint,string>();
        foreach(uint id in new uint[]{490708126,490708133,490708134})
            definitions.Add(id,resources.Text(resources.Resolve("stackable",id)));
        return Parse(script,definitions,resources.Text("etc/chn_cerashop_multibonus.etc"));
    }

    public static ImmutableArray<LocalCashOffer> Parse(string script,IReadOnlyDictionary<uint,string> definitions,string bonuses)
    {
        string block=CommerceResourceTexts.Block(script,"item etc");
        if(string.IsNullOrWhiteSpace(block))return [];
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[end..]))throw new InvalidDataException("Disguise catalog row grammar is unsupported");
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint commodity=Number(row,1);if(!seen.Add(commodity))throw new InvalidDataException("Disguise commodity identity is duplicated");
            uint count=commodity switch {105872=>1,105873=>10,105874=>50,105875=>100,_=>0};
            if(count==0)continue; // The separate gold-priced unsealing scroll is not this purchase contract.
            // Preserve the exact matched auxiliary value104 without assigning it an unproven meaning.
            if(Number(row,2)!=490708126 || Number(row,3)!=count || Number(row,4)!=0 || Number(row,5)!=0
                || Number(row,6)!=checked(500*count) || Number(row,7)!=104 || Number(row,8)!=0)
                throw new InvalidDataException("Disguise product has unsupported currency quantity price or auxiliary fields");
            foreach(uint id in new uint[]{490708126,490708133,490708134})
            {
                if(!definitions.TryGetValue(id,out string? definition))throw new InvalidDataException("Disguise product or bonus template is absent");
                LocalPvfCashDisguiseTemplates.RequireDefinition(id,definition);
            }
            var restricted=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
            var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
            if(restricted.Length%5!=0 || discounts.Length%2!=0
                || Enumerable.Range(0,restricted.Length/5).Any(i=>restricted[i*5+1]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")).Contains(490708126))
                throw new InvalidDataException("Disguise product needs unsupported limits discount or point payment");
            var bonus=ReadBonuses(bonuses,commodity,count);
            offers.Add(new(commodity,490708126,count,500*count){BonusItems=bonus});
        }
        return offers.ToImmutable();
    }

    internal static ImmutableArray<LocalCashBonus> ReadBonuses(string script,uint commodity,uint count)
    {
        string block=CommerceResourceTexts.Block(script,"one plus one bonus item info ipg");
        var matches=Regex.Matches(block,@"(?ims)^\[bonus item\][ \t]*\n(.*?)^\[/bonus item\][ \t]*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        ImmutableArray<LocalCashBonus> result=[];bool found=false;
        foreach(Match match in matches)
        {
            string text=match.Groups[1].Value;
            if(!Regex.IsMatch(text,@"^\s*"+commodity.ToString(CultureInfo.InvariantCulture)+@"(?:\s|$)"))continue;
            if(found || !Regex.IsMatch(text,@"^\s*\d+(?:\s+\d+)*\s*$"))throw new InvalidDataException("Disguise bonus row is duplicated or malformed");
            var values=CommerceResourceTexts.Numbers(text);
            if(values.Length!=5 || values[1]!=490708133 || values[2]!=count || values[3]!=490708134 || values[4]!=count)
                throw new InvalidDataException("Disguise purchase must preserve both complete bonus grants");
            result=[new(490708133,count),new(490708134,count)];found=true;
        }
        if(!found)throw new InvalidDataException("Disguise purchase bonus row is absent");
        return result;
    }
    private static uint Number(Match row,int group)=>uint.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Disguise catalog integer exceeds its supported range");
}

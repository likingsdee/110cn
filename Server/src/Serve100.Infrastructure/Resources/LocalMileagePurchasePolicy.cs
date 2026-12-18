using Serve100.Game;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalMileagePurchasePolicy
{
    private readonly IReadOnlyDictionary<uint,uint> _rates,_fixed;
    private LocalMileagePurchasePolicy(IReadOnlyDictionary<uint,uint> rates,IReadOnlyDictionary<uint,uint> fixedAwards){_rates=rates;_fixed=fixedAwards;}
    public static LocalMileagePurchasePolicy Parse(string shop)
    {
        var categories=new Dictionary<string,uint>(StringComparer.Ordinal);string block=CommerceResourceTexts.Block(shop,"mileage rate by category");
        var rows=Regex.Matches(block,@"\G\s*`([^`]+)`\s+(\d+)",RegexOptions.CultureInvariant);
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Purchase mileage category grammar is invalid");
        uint UInt(string text)=>uint.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value:throw new InvalidDataException("Purchase mileage integer exceeds range");
        foreach(Match row in rows)
        {
            uint rate=UInt(row.Groups[2].Value);string category=row.Groups[1].Value;
            if(rate>100||!categories.TryAdd(category,rate))throw new InvalidDataException("Purchase mileage category rate is invalid");
        }
        var rates=new Dictionary<uint,uint>();
        foreach(var category in categories)
        {
            int width=category.Key switch{"avatar"=>6,"package"=>11,
                "item event third category" or "avatar cube" or "item event second category" or "item event" or "item etc" or "avatar dye" or "item" or "premium" or "creature" or "material" or "recoveryitem" or "nametag" or "coin" or "communitypackage" or "communityitem" or "regularpackage" or "privilegeservice"=>9,_=>throw new InvalidDataException("Purchase mileage category is unsupported")};
            string section=CommerceResourceTexts.Block(shop,category.Key);
            var tokens=Regex.Matches(section,@"\G\s*(`[^`]*`|-?\d+)",RegexOptions.CultureInvariant);
            consumed=tokens.Count==0?0:tokens[^1].Index+tokens[^1].Length;
            if(tokens.Count%width!=0||!string.IsNullOrWhiteSpace(section[consumed..]))throw new InvalidDataException("Purchase mileage product grammar is invalid: "+category.Key);
            for(int at=0;at<tokens.Count;at+=width)
            {
                uint sku=UInt(tokens[at].Groups[1].Value);
                if(sku is 0 or >int.MaxValue||!rates.TryAdd(sku,category.Value))throw new InvalidDataException("Purchase mileage SKU is invalid or duplicated");
            }
        }
        var fixedAwards=new Dictionary<uint,uint>();block=CommerceResourceTexts.Block(shop,"specific product mileage");
        var entries=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)",RegexOptions.CultureInvariant);
        consumed=entries.Count==0?0:entries[^1].Index+entries[^1].Length;
        if(!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Fixed purchase mileage grammar is invalid");
        foreach(Match entry in entries)
        {
            uint sku=UInt(entry.Groups[1].Value),amount=UInt(entry.Groups[2].Value);
            if(sku is 0 or >int.MaxValue||amount>int.MaxValue||!fixedAwards.TryAdd(sku,amount))throw new InvalidDataException("Fixed purchase mileage is invalid or duplicated");
        }
        return new(rates,fixedAwards);
    }
    public uint Award(uint commodity,uint price)=>_fixed.TryGetValue(commodity,out uint amount)?amount:LocalMileageRules.PurchaseAward(price,_rates.GetValueOrDefault(commodity));
}

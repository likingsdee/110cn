using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native02BF4F30 maps "mileage" to page4; C64's first byte is page==4,
// not a Gold selector. Native04CED39C separately totals the row+34 Gold fee.
internal static class LocalPvfCashGoldCatalog
{
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {
        "name","name2","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
        "icon","stackable type","move wav","stack limit","price","value","weight","item group name",
        "need material","/need material","impossible contents","/impossible contents","expiration date","usable period"
    };
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"item etc");
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Gold cash row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var ceraOnly=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonstackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0)
            throw new InvalidDataException("Gold cash supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                ?value:throw new InvalidDataException("Gold cash integer is outside its unsigned range");
            uint sku=Number(1),id=Number(2),count=Number(3),gold=Number(4);
            if(sku is 0 or >int.MaxValue||!seen.Add(sku))throw new InvalidDataException("Gold cash SKU is invalid or duplicated");
            if(existing.Contains(sku))continue;
            // 104 exceeds the draw switch's 1..103 range and has no dedicated
            // purchase gate. This is the verified ordinary-material shape only.
            // Positive event groups remain unavailable without their N68 history owner.
            if(id is 0 or >int.MaxValue||count is 0 or >ushort.MaxValue||gold is 0 or >int.MaxValue
                ||Number(5)!=0||Number(6)!=0||Number(7)!=104||Number(8)!=0
                ||points.Contains(id)||ceraOnly.Contains(id)||bonuses.Contains(sku)||nonstackable.Contains(sku)||nonstackable.Contains(id)
                ||mileage.Contains(sku)||returning.Contains(sku)
                ||Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==sku)
                ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku)
                ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+1]==sku||coupons[i*3+2]==sku))continue;
            LocalItemTemplate template;
            try
            {
                string path=resources.Resolve("stackable",id),text=resources.Text(path);var script=new GiftResourceScript(text);
                if(script.Fields.Any(field=>!SourceFields.Contains(field.Name))
                    ||script.Section("stackable type") is not ("`[material]` 0" or "`[material]` 1"))continue;
                LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
                template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                if(template.Kind!=LocalItemKind.Stackable||template.CashPackage||!LocalItemRules.ValidTemplate(template))continue;
            }
            catch(InvalidDataException){continue;}
            gifts.Prepare([id]);
            if(!gifts.Templates.TryGetValue(id,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                throw new InvalidDataException("Gold cash source differs from its complete frozen acquisition template");
            result.Add(new(sku,id,count,0){Gold=gold});
        }
        return result.ToImmutable();
    }
}

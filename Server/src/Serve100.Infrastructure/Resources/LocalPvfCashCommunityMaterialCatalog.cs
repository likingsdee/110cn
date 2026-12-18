using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Native community category22 also contains ordinary materials, independently of immediate avatar packages.</summary>
internal static class LocalPvfCashCommunityMaterialCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"community package");
        if(string.IsNullOrWhiteSpace(block))return [];
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Community material cash row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonstackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || coupons.Length%3!=0)
            throw new InvalidDataException("Community material cash supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                ?value:throw new InvalidDataException("Community material cash integer exceeds its range");
            uint sku=Number(1),id=Number(2),price=Number(5);
            if(sku is 0 or >int.MaxValue || !seen.Add(sku))throw new InvalidDataException("Community material cash SKU is invalid or duplicated");
            if(existing.Contains(sku))continue;
            // AF044 native05ABD8F0 category22 reads these eleven columns and sets count=1 at05ABD98B.
            // Extra modes, event groups, level/job predicates and limit owners need their own consumer proof.
            if(id is 0 or >int.MaxValue || price is 0 or >int.MaxValue || Number(3)!=0 || Number(4)!=0 || Number(6)!=0 || Number(7)!=0
                || row.Groups[8].Value!="-1" || row.Groups[9].Value!="-1" || Number(10)!=255
                || points.Contains(id) || bonuses.Contains(sku) || nonstackable.Contains(sku)
                || Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==sku)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku)
                || Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==sku))continue;
            string? path=resources.TryResolve("stackable",id);if(path is null)continue;
            LocalItemTemplate source;
            try
            {
                string definition=resources.Text(path);var script=new GiftResourceScript(definition);
                if(script.Section("stackable type") is not ("`[material]` 0" or "`[material]` 1")
                    || script.Fields.Any(field=>Regex.IsMatch(field.Name,@"(?i)purchase|buy|usable from")))continue;
                source=LocalPvfGiftItemTemplates.Parse(id,false,definition,resources.Hash(path));
                if(source.Kind!=LocalItemKind.Stackable || source.CashPackage || !LocalItemRules.ValidTemplate(source))continue;
            }
            catch(InvalidDataException){continue;}
            gifts.Prepare([id]);
            if(!gifts.Templates.TryGetValue(id,out var prepared) || !LocalItemRules.SameBoxSourceTemplate(source,prepared))
                throw new InvalidDataException("Community material prepared source differs from its complete acquisition template");
            result.Add(new(sku,id,1,price));
        }
        return result.ToImmutable();
    }
}

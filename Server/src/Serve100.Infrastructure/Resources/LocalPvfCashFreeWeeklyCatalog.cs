using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native04CED533 adds the zero quote to the point total, and04CED767
// rejects only a negative remaining balance. This is not mileage payment1.
internal static class LocalPvfCashFreeWeeklyCatalog
{
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {
        "name","name2","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
        "icon","icon mark","stackable type","move wav","stack limit","price","value","weight","item group name",
        "expiration date","usable period","booster info","etc","/etc","/booster info","hide booster info"
    };
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"item event second category");
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Free weekly cash row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var ceraOnly=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonstackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0
            ||points.Any(value=>value is <=0 or >int.MaxValue||value!=Math.Truncate(value)))
            throw new InvalidDataException("Free weekly cash supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                ?value:throw new InvalidDataException("Free weekly cash integer is outside its unsigned range");
            uint sku=Number(1),id=Number(2),count=Number(3);
            if(sku is 0 or >int.MaxValue||!seen.Add(sku))throw new InvalidDataException("Free weekly cash SKU is invalid or duplicated");
            if(existing.Contains(sku))continue;
            if(id is 0 or >int.MaxValue||count is 0 or >ushort.MaxValue||Number(4)!=0||Number(5)!=0||Number(6)!=0
                ||Number(7)>1||Number(8)!=0||points.Count(value=>value==id)!=1||ceraOnly.Contains(id)
                ||bonuses.Contains(sku)||nonstackable.Contains(sku)||nonstackable.Contains(id)||mileage.Contains(sku)||returning.Contains(sku)
                ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku)
                ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+1]==sku||coupons[i*3+2]==sku))continue;
            var policies=Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==sku).ToArray();
            if(policies.Length!=1)continue;
            int at=policies[0]*5;double restriction=restrictions[at],limit=restrictions[at+3];
            if(restriction is <=0 or >int.MaxValue||restriction!=Math.Truncate(restriction)||restrictions[at+2]!=101||restrictions[at+4]!=1
                ||limit is <=0 or >byte.MaxValue||limit!=Math.Truncate(limit)
                ||Enumerable.Range(0,restrictions.Length/5).Count(i=>restrictions[i*5]==restriction)!=1)continue;
            LocalItemTemplate template;
            try
            {
                string path=resources.Resolve("stackable",id),text=resources.Text(path);var script=new GiftResourceScript(text);
                if(script.Section("stackable type")!="`[booster]` 0"||script.Fields.Any(field=>!SourceFields.Contains(field.Name)))continue;
                template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                if(template is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true,CashPackage:false}||!LocalItemRules.ValidTemplate(template))continue;
            }
            catch(InvalidDataException){continue;}
            // Grant the intact box, preserving its TTL. Future opening has its own complete qualification.
            gifts.Prepare([id]);
            if(!gifts.Templates.TryGetValue(id,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                throw new InvalidDataException("Free weekly cash source differs from its complete frozen acquisition template");
            result.Add(new(sku,id,count,0){NativeFreePointOnly=true,AccountRestriction=(uint)restriction,AccountLimit=(uint)limit,
                AccountPeriod=LocalCashPurchasePeriod.Weekly});
        }
        return result.ToImmutable();
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native02BF7D6A hard-codes the51/2660234 exclusion family. Only the matched
//101307/34/period0 purchase is closed; ordinary unlimited sources alone do not qualify.
internal static class LocalPvfCashOwlCatalog
{
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {
        "name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","icon","field image",
        "stackable type","cool time","cooltime group","move wav","item category","/item category","impossible contents","/impossible contents"
    };

    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"item etc");
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Cash owl row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonStackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0)
            throw new InvalidDataException("Cash owl supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();LocalCashOffer? offer=null;
        foreach(Match row in rows)
        {
            uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                ?value:throw new InvalidDataException("Cash owl row value exceeds its range");
            uint sku=Number(1),id=Number(2);
            if(sku is 0 or >int.MaxValue||!seen.Add(sku))throw new InvalidDataException("Cash owl SKU is invalid or duplicated");
            if(sku!=101307||existing.Contains(sku))continue;
            if(id!=51||Number(3)!=1||Number(4)!=0||Number(5)!=0||Number(6)!=3800||Number(7)!=0||Number(8)!=0
                ||points.Contains(id)||bonuses.Contains(sku)||nonStackable.Contains(sku)||nonStackable.Contains(id)
                ||mileage.Contains(sku)||returning.Contains(sku)
                ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku)
                ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==sku))continue;
            var policies=Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==sku).ToArray();
            if(policies.Length!=1)continue;
            int at=policies[0]*5;
            if(restrictions[at]!=34||restrictions[at+2]!=0||restrictions[at+3]!=1||restrictions[at+4]!=0
                ||Enumerable.Range(0,restrictions.Length/5).Count(i=>restrictions[i*5]==34)!=1)continue;
            string? path=resources.TryResolve("stackable",id);if(path is null)continue;
            LocalItemTemplate template;
            try
            {
                string text=resources.Text(path);var source=new GiftResourceScript(text);
                string[] names=source.Fields.Select(f=>f.Name).ToArray();
                if(source.Fields.Count!=SourceFields.Count||source.Fields.Any(f=>!SourceFields.Contains(f.Name))
                    ||source.Fields.GroupBy(f=>f.Name,StringComparer.Ordinal).Any(g=>g.Count()!=1)
                    ||new[]{"usable job","item category","impossible contents"}.Any(name=>Array.IndexOf(names,"/"+name)!=Array.IndexOf(names,name)+1)
                    ||source.Section("/usable job").Length!=0
                    ||source.Section("stackable type")!="`[unlimited waste]` 0"||source.Section("attach type")!="`[trade]`"
                    ||source.Section("minimum level")!="1"||source.Section("usable job")!="`[all]`"
                    ||source.Section("grade")!="1"||source.Section("rarity")!="2"
                    ||source.Section("cool time")!="3000"||source.Section("cooltime group")!="70"
                    ||source.Section("item category").Length!=0||source.Section("/item category").Length!=0
                    ||source.Section("impossible contents")!="`gift`"||source.Section("/impossible contents").Length!=0)continue;
                template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                if(template.Kind!=LocalItemKind.Stackable||!template.PvfGiftItem||template.CashPackage||!LocalItemRules.ValidTemplate(template)
                    ||template.FirstBagSlot!=65||template.LastBagSlot!=120||template.StackLimit!=uint.MaxValue
                    ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null)continue;
            }
            catch(InvalidDataException){continue;}
            gifts.Prepare([id]);
            if(!gifts.Templates.TryGetValue(id,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                throw new InvalidDataException("Cash owl source differs from its frozen complete acquisition template");
            offer=new(sku,id,1,3800){CharacterRestriction=34,CharacterDailyLimit=1,
                CharacterPeriod=LocalCashPurchasePeriod.Lifetime,OwnedItemExclusions=[51,2660234]};
        }
        return offer is null?[]:[offer];
    }
}

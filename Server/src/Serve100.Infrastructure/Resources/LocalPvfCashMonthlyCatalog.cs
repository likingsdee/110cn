using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native2BF23A9 reads the actual restriction period; 102 selects dstr300000150,
// "每月1日06:00以后可以再次购买". This is independent of NPC purchase metadata.
internal static class LocalPvfCashMonthlyCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"item event");
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))
            throw new InvalidDataException("Monthly cash row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonStackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var specificMileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0)
            throw new InvalidDataException("Monthly cash supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(Match row in rows)
        {
            uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                ?value:throw new InvalidDataException("Monthly cash value exceeds its range");
            uint sku=Number(1),id=Number(2),count=Number(3),price=Number(6);
            bool disguise=sku==105947&&id==490709085&&count==1&&price==22500&&Number(7)==1;
            if(sku==105947&&!disguise)continue;
            if(sku is 0 or >int.MaxValue||!seen.Add(sku))throw new InvalidDataException("Monthly cash SKU is invalid or duplicated");
            if(existing.Contains(sku))continue;
            if(id is 0 or >int.MaxValue||count is 0 or >ushort.MaxValue||price is 0 or >int.MaxValue
                ||Number(4)!=0||Number(5)!=0||Number(7)>1||Number(8)!=0
                ||points.Contains(id)||bonuses.Contains(sku)&&!disguise||nonStackable.Contains(sku)||nonStackable.Contains(id)
                ||specificMileage.Contains(sku)||returning.Contains(sku)
                ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku)
                ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==sku))continue;
            var policies=Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==sku).ToArray();
            if(policies.Length!=1)continue;
            int at=policies[0]*5;double restriction=restrictions[at],limit=restrictions[at+3];
            if(restriction is <=0 or >int.MaxValue||restriction!=Math.Truncate(restriction)
                ||restrictions[at+2]!=102||restrictions[at+4]!=1
                ||limit is <=0 or >byte.MaxValue||limit!=Math.Truncate(limit)
                ||Enumerable.Range(0,restrictions.Length/5).Count(i=>restrictions[i*5]==restriction)!=1)continue;
            string? path=resources.TryResolve("stackable",id);if(path is null)continue;
            LocalItemTemplate template;ImmutableArray<LocalCashBonus> bonusItems=[];
            try
            {
                string text=resources.Text(path);LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(new GiftResourceScript(text));
                template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                if(template.Kind!=LocalItemKind.Stackable||!template.PvfGiftItem||template.CashPackage||!LocalItemRules.ValidTemplate(template))continue;
                if(disguise)
                {
                    if(restriction!=221||limit!=1||new GiftResourceScript(text).Section("stackable type")!="`[booster]` 0")continue;
                    bonusItems=LocalPvfCashDisguiseCatalog.ReadBonuses(resources.Text("etc/chn_cerashop_multibonus.etc"),sku,50);
                    foreach(var bonus in bonusItems)
                    {
                        string bonusPath=resources.Resolve("stackable",bonus.TemplateId);
                        LocalPvfCashDisguiseTemplates.Parse(bonus.TemplateId,resources.Text(bonusPath),resources.Hash(bonusPath));
                    }
                }
            }
            catch(InvalidDataException){continue;}
            // Checkout acquires the intact source; future opening/use is a different owner.
            gifts.Prepare(bonusItems.Select(bonus=>bonus.TemplateId).Append(id));
            if(!gifts.Templates.TryGetValue(id,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                throw new InvalidDataException("Monthly cash source differs from its frozen complete acquisition template");
            result.Add(new(sku,id,count,price){AccountRestriction=(uint)restriction,AccountLimit=(uint)limit,
                AccountPeriod=LocalCashPurchasePeriod.Monthly,BonusItems=bonusItems});
        }
        return result.ToImmutable();
    }
}

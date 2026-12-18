using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Complete ordinary acquisition is independent of the item's later use handler.</summary>
internal static class LocalPvfCashOrdinaryCatalog
{
    private static readonly string[] Sections=["item","avatar cube","creature","item etc","item mod or ext","premium"];
    internal static IEnumerable<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var nonstackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0||coupons.Length%3!=0)
            throw new InvalidDataException("Ordinary cash supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();
        foreach(string section in Sections)
        {
            string block=CommerceResourceTexts.Block(shop,section);
            var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
            if(rows.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))
                throw new InvalidDataException("Ordinary cash row grammar is invalid: "+section);
            foreach(Match row in rows)
            {
                uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
                    ?value:throw new InvalidDataException("Ordinary cash value exceeds its range");
                uint sku=Number(1),id=Number(2),count=Number(3),price=Number(6);
                // Only this verified account-once family is admitted. Other row buy
                // codes can own event/returning-user gates and remain unsupported.
                bool capsule=section=="creature"&&id==2683241&&Number(8)==70052&&Number(7)==0&&count==1
                    &&!mileage.Contains(sku)&&!returning.Contains(sku)&&!returning.Contains(Number(8));
                if(sku is 0 or uint.MaxValue||!seen.Add(sku))throw new InvalidDataException("Ordinary cash SKU is invalid or duplicated");
                if(existing.Contains(sku))continue;
                if(id==LocalCharacterSlots.TemplateId)continue; // Native account service, never a bag fallback.
                var originalPrices=Enumerable.Range(0,discounts.Length/2).Where(i=>discounts[i*2]==sku).ToArray();
                if(id is 0 or uint.MaxValue||count is 0 or >ushort.MaxValue||price is 0 or >int.MaxValue
                    ||Number(4)!=0||Number(5)!=0||Number(7)>2||Number(8)!=0&&!capsule
                    ||points.Contains(id)||bonuses.Contains(sku)
                    ||Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==sku)
                    ||originalPrices.Length>1||originalPrices.Any(i=>discounts[i*2+1]<price||discounts[i*2+1]>int.MaxValue)
                    ||Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==sku))continue;
                string? path=resources.TryResolve("stackable",id);if(path is null)continue;
                string text=resources.Text(path);
                LocalItemTemplate template;
                try
                {
                    var script=new GiftResourceScript(text);string type=script.Section("stackable type");
                    if(capsule&&type!="`[etc]` 0")continue;
                    bool avatarSource=LocalPvfAvatarSourceAcquisition.RequireMetadata(script);
                    bool actionSource=LocalPvfActionSourceAcquisition.RequireMetadata(script);
                    if(actionSource&&(nonstackable.Contains(sku)||nonstackable.Contains(id)||mileage.Contains(sku)||returning.Contains(sku)))continue;
                    if(section is "item mod or ext" or "premium" && !avatarSource&&!actionSource)continue;
                    bool ordinary=section=="creature"?(type is "`[feed]` 1" or "`[creature]` 1"||capsule&&type=="`[etc]` 0")
                        :type is "`[etc]` 0" or "`[material]` 0" or "`[material]` 1" or "`[waste]` 0"
                            or "`[town and dungeon]` 0" or "`[equipment effect]` 0" || avatarSource||actionSource;
                    if(!ordinary)continue;
                    LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
                    // This directory also contains immediate slot/vault services. A material
                    // with verified NPC exchange metadata is a separate intact bag source.
                    if(section=="item etc"&&id is not (490704493 or 490709218)
                        && !avatarSource&&!actionSource
                        &&!(type=="`[material]` 0"&&script.Fields.Any(field=>field.Name is "daily purchase limit" or "purchase limit")))continue;
                    template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                    if(template.Kind!=LocalItemKind.Stackable||template.CashPackage||!LocalItemRules.ValidTemplate(template))continue;
                }
                catch(InvalidDataException){continue;}
                gifts.Prepare([id]);
                if(!gifts.Templates.TryGetValue(id,out var prepared)||!LocalItemRules.SameBoxSourceTemplate(template,prepared))
                    throw new InvalidDataException("Prepared ordinary cash source differs from its complete acquisition template");
                yield return capsule?new(sku,id,count,price){AccountRestriction=Number(8),AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Lifetime}
                    :new(sku,id,count,price);
            }
        }
    }
}

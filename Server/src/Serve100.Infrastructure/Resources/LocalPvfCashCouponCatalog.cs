using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// AF044 04CFBB24->02BD0390 reads the source coupon group; 02BD0510 replaces
// the original SKU before C64 writes the coupon template and actual inventory slot.
internal static class LocalPvfCashCouponCatalog
{
    private sealed record Family(uint Group,uint Original,uint Destination,ImmutableArray<uint> Sources);
    private static readonly Family[] Families=
    [
        new(70,105867,108737,[490707210,490707954,490708164,490708222,490708241]),
        new(70,105868,108739,[490707210,490707954,490708164,490708222,490708241]),
        new(71,105867,108738,[490707990]),
        new(71,105868,108740,[490707990]),
        new(72,105898,108741,[490707938]),
        new(73,105867,108742,[490708242]),
        new(74,105867,108743,[490708243]),
        new(75,105898,108745,[490708655]),
        new(77,105965,108747,[490708542]),
        new(78,105965,108748,[490709174]),
        new(79,106034,108749,[490709160,490709555]),
        new(80,106034,108750,[490709587])
    ];
    private static string CouponRarity(uint group,uint source)=>group switch
    {
        70 when source==490707954=>"1",
        72=>"1",
        70 or 73 or 74 or 77 or 79=>"2",
        71 or 75 or 78 or 80=>"3",
        _=>throw new InvalidDataException("Coupon source family has no frozen rarity")
    };
    private static readonly HashSet<string> CouponFields=new(StringComparer.Ordinal)
    {
        "name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
        "minimum level","icon","stackable type","move wav","expiration date","stack limit"
    };
    private static bool AdditionalAnnualSourceField(uint source,GiftResourceScript.Field field)
        =>source is 490708164 or 490708241 or 490708242 or 490708243 && field.Name=="icon mark"
            && field.Value=="`Item/IconMark.img` 34"
            ||source==490708241 && field.Name switch
            {
                "purchase limit"=>field.Value=="`account` `accumulate` 1",
                "need material"=>field.Value=="490020676 15",
                "/purchase limit" or "/need material"=>field.Value.Length==0,
                _=>false
            };

    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,IReadOnlySet<uint> existing)
    {
        string shop=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(shop,"package");
        var matches=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(matches.Count>4096||!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Coupon cash package grammar is invalid");
        uint Number(Match row,int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
            ?value:throw new InvalidDataException("Coupon cash value is outside its unsigned range");
        var rows=new Dictionary<uint,Match>();
        foreach(Match row in matches)
        {
            uint sku=Number(row,1);
            if(sku is 0 or >int.MaxValue||!rows.TryAdd(sku,row))throw new InvalidDataException("Coupon cash SKU is invalid or duplicated");
        }
        // This shipped file ends after the triples, without [/coupon]. Block's Section fallback is required.
        string couponBlock=CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon");
        var couponMatches=Regex.Matches(couponBlock,@"\G\s*(\d+)\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        consumed=couponMatches.Count==0?0:couponMatches[^1].Index+couponMatches[^1].Length;
        if(couponMatches.Count>8192||!string.IsNullOrWhiteSpace(couponBlock[consumed..]))throw new InvalidDataException("Coupon substitution grammar is invalid");
        var mappings=couponMatches.Select(row=>(Group:Number(row,1),Original:Number(row,2),Destination:Number(row,3))).ToArray();
        if(mappings.Any(row=>row.Group is 0 or >int.MaxValue||row.Original is 0 or >int.MaxValue||row.Destination is 0 or >int.MaxValue))
            throw new InvalidDataException("Coupon substitution identity is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy only cera point"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        var nonstackable=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy"));
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        var returning=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"return user buy restrict code"));
        if(restrictions.Length%5!=0||discounts.Length%2!=0)throw new InvalidDataException("Coupon supplemental purchase policy grammar is invalid");
        bool Ordinary(Match row)=>Number(row,2) is >0 and <=int.MaxValue&&Number(row,3)==0&&Number(row,4)==0
            &&Number(row,5) is >0 and <=int.MaxValue&&Number(row,6)==2&&Number(row,7)==0
            &&row.Groups[8].Value=="-1"&&row.Groups[9].Value=="-1"&&Number(row,10)==255;
        bool Extra(uint sku,uint source)=>bonuses.Contains(sku)||points.Contains(source)||nonstackable.Contains(sku)||nonstackable.Contains(source)
            ||mileage.Contains(sku)||returning.Contains(sku)
            ||Enumerable.Range(0,restrictions.Length/5).Any(i=>restrictions[i*5+1]==sku)
            ||Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==sku);
        var result=ImmutableArray.CreateBuilder<LocalCashOffer>();
        foreach(var family in Families)
        {
            if(existing.Contains(family.Destination)||!existing.Contains(family.Original)
                ||!rows.TryGetValue(family.Original,out var original)||!rows.TryGetValue(family.Destination,out var destination))continue;
            var mapping=mappings.Where(row=>row.Destination==family.Destination||row.Group==family.Group&&row.Original==family.Original).ToArray();
            if(mapping.Length!=1||mapping[0]!=(family.Group,family.Original,family.Destination)||!Ordinary(original)||!Ordinary(destination))continue;
            uint source=Number(original,2),price=Number(destination,5);
            if(source!=Number(destination,2)||price>=Number(original,5)||Extra(family.Original,source)||Extra(family.Destination,source))continue;
            LocalItemTemplate purchased;var coupons=ImmutableArray.CreateBuilder<LocalItemTemplate>();
            try
            {
                string path=resources.Resolve("stackable",source),text=resources.Text(path);
                if(new GiftResourceScript(text).Section("stackable type")!="`[usable cera package]` 0")continue;
                LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(new GiftResourceScript(text));
                purchased=LocalPvfGiftItemTemplates.Parse(source,false,text,resources.Hash(path));
                if(!purchased.CashPackage||!LocalItemRules.ValidTemplate(purchased))continue;
                foreach(uint id in family.Sources)
                {
                    path=resources.Resolve("stackable",id);text=resources.Text(path);var script=new GiftResourceScript(text);
                    if(script.Fields.Any(field=>!CouponFields.Contains(field.Name)&&!AdditionalAnnualSourceField(id,field))||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1)
                        ||script.Section("stackable type")!=$"`[coupon]` {family.Group} 0"||script.Section("attach type")!="`[account]`"
                        ||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"||script.Section("grade")!="1"
                        ||script.Section("rarity")!=CouponRarity(family.Group,id))
                        throw new InvalidDataException("Coupon source has unsupported effects, qualification or instance metadata");
                    var template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                    if(template.Kind!=LocalItemKind.Stackable||!template.PvfGiftItem||template.CashPackage
                        ||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null||!LocalItemRules.ValidTemplate(template))
                        throw new InvalidDataException("Coupon source requires its complete ordinary acquisition identity");
                    coupons.Add(template);
                }
            }
            catch(InvalidDataException){continue;}
            // Preparing the intact purchased package does not require its future opening to be supported.
            var roots=family.Sources.Add(source);gifts.Prepare(roots);
            foreach(var template in coupons.Append(purchased))
                if(!gifts.Templates.TryGetValue(template.TemplateId,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                    throw new InvalidDataException("Coupon cash source differs from its frozen complete acquisition template");
            result.Add(new(family.Destination,source,1,price){OriginalCommodity=family.Original,RequiredCouponTemplates=coupons.ToImmutable()});
        }
        if(existing.Contains(102036)&&!existing.Contains(101662))
        {
            // Group26 substitutes the ordinary premium five-pack with an item-mod
            // quote. Its source is a tradable perpetual coupon, unlike groups79/80.
            Match? FindNine(string section,uint sku)
            {
                string text=CommerceResourceTexts.Block(shop,section);
                var candidates=Regex.Matches(text,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",
                    RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                int end=candidates.Count==0?0:candidates[^1].Index+candidates[^1].Length;
                if(candidates.Count>4096||!string.IsNullOrWhiteSpace(text[end..]))throw new InvalidDataException("Coupon26 quote grammar is invalid");
                var matching=candidates.Cast<Match>().Where(row=>Number(row,1)==sku).ToArray();
                return matching.Length==1?matching[0]:null;
            }
            var original=FindNine("premium",102036);var destination=FindNine("item mod or ext",101662);
            var mapping=mappings.Where(row=>row.Destination==101662||row.Group==26&&row.Original==102036).ToArray();
            bool Shape(Match row)=>Number(row,2)==2660834&&Number(row,3)==5&&Number(row,4)==0&&Number(row,5)==0
                &&Number(row,6)>0&&Number(row,6)<=int.MaxValue&&Number(row,7)==0&&Number(row,8)==0;
            if(original is not null&&destination is not null&&Shape(original)&&Shape(destination)
                &&mapping.Length==1&&mapping[0]==(26u,102036u,101662u)
                &&(ulong)Number(destination,6)*2==Number(original,6)&&!Extra(102036,2660834)&&!Extra(101662,2660834))
            {
                try
                {
                    string path=resources.Resolve("stackable",2683473),text=resources.Text(path);var script=new GiftResourceScript(text);
                    if(script.Fields.Any(f=>!CouponFields.Contains(f.Name)&&f.Name is not ("impossible contents" or "/impossible contents"))
                        ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
                        ||script.Section("stackable type")!="`[coupon]` 26 0"||script.Section("attach type")!="`[trade]`"
                        ||script.Section("grade")!="1"||script.Section("rarity")!="1"||script.Section("minimum level")!="1"
                        ||script.Section("usable job")!="`[all]`"||script.Section("impossible contents")!="`gift`"
                        ||!script.Fields.Any(f=>f.Name=="/impossible contents")||script.Section("expiration date").Length!=0)
                        throw new InvalidDataException("Coupon26 source requires its complete tradable ordinary definition");
                    var coupon=LocalPvfGiftItemTemplates.Parse(2683473,false,text,resources.Hash(path));
                    path=resources.Resolve("stackable",2660834);text=resources.Text(path);
                    LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(new GiftResourceScript(text));
                    var purchased=LocalPvfGiftItemTemplates.Parse(2660834,false,text,resources.Hash(path));
                    if(!coupon.PvfGiftItem||coupon.ResourceExpiration is not null||coupon.RelativeLifetimeSeconds!=0
                        ||coupon.DailyDeletion||coupon.WeeklyDeletionDay is not null||coupon.CashPackage
                        ||purchased.Kind!=LocalItemKind.Stackable||purchased.CashPackage)
                        throw new InvalidDataException("Coupon26 source has unverified lifetime or delivery semantics");
                    gifts.Prepare([2683473,2660834]);
                    foreach(var template in new[]{coupon,purchased})
                        if(!gifts.Templates.TryGetValue(template.TemplateId,out var frozen)||!LocalItemRules.SameBoxSourceTemplate(template,frozen))
                            throw new InvalidDataException("Coupon26 source differs from its complete frozen template");
                    result.Add(new(101662,2660834,5,Number(destination,6)){OriginalCommodity=102036,RequiredCouponTemplates=[coupon]});
                }
                catch(InvalidDataException){/* A missing or changed source cannot grant a coupon-free discount. */}
            }
        }
        return result.ToImmutable();
    }
}

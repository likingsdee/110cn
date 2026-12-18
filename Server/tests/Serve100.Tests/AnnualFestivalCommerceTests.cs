using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class AnnualFestivalCommerceTests
{
    // Coupon groups and substitutions are retained in this client's chn_coupon.etc.
    // The independent fixtures deliberately use synthetic package identities/prices.
    private sealed record CouponFamily(uint Group,uint Original,uint Destination,uint Source,byte Rarity);
    private static readonly CouponFamily[] Families=
    [
        new(70,105867,108737,490707210,2),new(70,105868,108739,490707210,2),
        new(71,105867,108738,490707990,3),new(71,105868,108740,490707990,3),
        new(72,105898,108741,490707938,1),new(73,105867,108742,490708242,2),
        new(74,105867,108743,490708243,2),new(75,105898,108745,490708655,3),
        new(77,105965,108747,490708542,2),new(78,105965,108748,490709174,3)
    ];
    private const string Common="[grade]\n1\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n";
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Annual2021 coupons preserve each original destination source and discounted quote",Coupons);
        yield return("Annual2021 coupons reject missing source altered group price and extra policy",CouponRefusals);
        yield return("Annual2021 production catalog binds regular and coupon purchases to complete shared bonus campaigns",PurchaseCatalog);
        yield return("Annual2021 NPC event visibility preserves active shops and rejects inactive or ambiguous event actors",NpcEvents);
    }
    private static ImmutableArray<LocalCashOffer> Prepare(CouponFamily family,string alteration="")
    {
        uint box=810100+family.Original%100;
        string rows=$"{family.Original} {box} 0 0 10000 `` 2 0 -1 -1 255\n{family.Destination} {box} 0 0 {(alteration=="price"?11000:7000)} `` 2 0 -1 -1 255";
        var texts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/(r)cerashop.etc"]="[package]\n"+rows+"\n[/package]\n"+
                (alteration=="limit"?$"[buy restrict item]\n900 {family.Destination} 101 1 1\n[/buy restrict item]\n":""),
            ["etc/chn_coupon.etc"]=$"[coupon]\n{family.Group} {family.Original} {family.Destination}\n",
            ["etc/chn_cerashop_multibonus.etc"]="",
            ["stackable/box.stk"]=Common+"[rarity]\n3\n[stackable type]\n`[usable cera package]` 0\n[expiration date]\n`2030-12-31 06:00:00`\n[package data]\n810001 1\n[/package data]\n",
            ["stackable/reward.stk"]=Common+"[rarity]\n1\n[stackable type]\n`[material]` 0\n[stack limit]\n1000\n"
        };
        var stackable=new Dictionary<long,string>{{box,"stackable/box.stk"},{810001,"stackable/reward.stk"}};
        // All source variants declared by a family must be available, even when
        // the chosen coupon is only one of those variants.
        uint[] sources=family.Group==70?[490707210,490707954,490708164,490708222,490708241]:[family.Source];
        foreach(uint id in sources)
        {
            string path=$"stackable/coupon-{id}.stk";
            texts[path]=Common+"[rarity]\n"+(id==490707954?1:family.Rarity)+
                $"\n[stackable type]\n`[coupon]` {(alteration=="group"?999:family.Group)} 0\n[expiration date]\n`2030-12-31 06:00:00`\n";
            if(id is 490708164 or 490708241 or 490708242 or 490708243)
                texts[path]+="[icon mark]\n`Item/IconMark.img` 34\n";
            if(id==490708241)
                texts[path]+="[purchase limit]\n`account` `accumulate` 1\n[/purchase limit]\n[need material]\n490020676 15\n[/need material]\n";
            if(alteration!="missing"||id!=family.Source)stackable[id]=path;
        }
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
        {{"stackable",stackable},{"equipment",new Dictionary<long,string>()}});
        return LocalPvfCashCouponCatalog.Prepare(resources,new(resources),new HashSet<uint>{family.Original});
    }
    private static Task Coupons()
    {
        foreach(var family in Families)
        {
            var offers=Prepare(family);
            Check.Equal(1,offers.Length);
            var offer=offers.Single();
            Check.Equal(family.Destination,offer.Commodity);Check.Equal(family.Original,offer.OriginalCommodity);
            Check.Equal(7000u,offer.Cera);Check.Equal(1u,offer.Count);
            Check.True(offer.RequiredCouponTemplates.Any(source=>source.TemplateId==family.Source&&source.ResourceExpiration is >0));
            Check.True(offer.RequiredCouponTemplates.All(source=>source.PvfGiftItem&&source.FirstBagSlot==65&&source.LastBagSlot==120));
        }
        return Task.CompletedTask;
    }
    private static Task CouponRefusals()
    {
        foreach(var family in Families)
            foreach(string alteration in new[]{"missing","group","price","limit"})
                Check.Equal(0,Prepare(family,alteration).Length);
        return Task.CompletedTask;
    }
    private static Task PurchaseCatalog()
    {
        var catalog=CommerceTests.FixtureCatalog(cashServices:true,change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]=texts["etc/(r)cerashop.etc"].Replace("[/package]",
                "105867 490708020 0 0 10000 `` 2 0 -1 -1 255\n105868 490708021 0 0 12000 `` 2 0 -1 -1 255\n108738 490708020 0 0 7000 `` 2 0 -1 -1 255\n[/package]");
            texts["etc/chn_coupon.etc"]="[coupon]\n71 105867 108738\n";
            var index=(Dictionary<long,string>)indices["stackable"];
            foreach(uint id in new uint[]{490708020,490708021})
            {
                string path=$"stackable/annual-{id}.stk";index[id]=path;
                texts[path]=Common+"[rarity]\n3\n[stackable type]\n`[usable cera package]` 0\n[expiration date]\n`2030-12-31 06:00:00`\n[package data]\n10 1\n[/package data]\n";
            }
            var rewards=Enumerable.Range(490708001,10).Select(id=>(uint)id).Append(490708019u)
                .Concat(Enumerable.Range(490709642,10).Select(id=>(uint)id));
            foreach(uint id in rewards)
            {
                string path=$"stackable/annual-{id}.stk";index[id]=path;
                texts[path]=Common+"[rarity]\n3\n[stackable type]\n`[booster]` 0\n[expiration date]\n`2030-12-31 06:00:00`\n[booster info]\n[etc]\n1 10 10000 1\n[/etc]\n[/booster info]\n";
            }
            index[490707990]="stackable/annual-coupon.stk";
            texts["stackable/annual-coupon.stk"]=Common+"[rarity]\n3\n[stackable type]\n`[coupon]` 71 0\n[expiration date]\n`2030-12-31 06:00:00`\n";
        });
        catalog.Prepare2021FestivalBonuses();
        var buyer=new LocalCharacter(1,0,"annual",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,1,0,0,0,0,"");
        var regular=catalog.ResolveCash(buyer,105867);var special=catalog.ResolveCash(buyer,105868);var coupon=catalog.ResolveCash(buyer,108738);
        Check.True(regular.FestivalBonus is not null&&special.FestivalBonus is not null&&coupon.FestivalBonus is not null);
        Check.True(LocalFestivalPurchaseBonusRules.Same(regular.FestivalBonus!,special.FestivalBonus!));
        Check.True(LocalFestivalPurchaseBonusRules.Same(regular.FestivalBonus!,coupon.FestivalBonus!));
        Check.Equal(10000u,regular.Cera);Check.Equal(7000u,coupon.Cera);
        Check.Equal(490708001u,regular.FestivalBonus!.Thresholds.Single(row=>row.PurchaseCount==1).Rewards.Single().TemplateId);
        Check.True(regular.FestivalBonus.Thresholds.Where(row=>row.PurchaseCount is 10 or 20 or 30)
            .All(row=>row.Rewards.Single().TemplateId==490708010));
        Check.Equal(31u,regular.FestivalBonus.Tail!.FromPurchaseCount);
        Check.True(catalog.TemplateIds.Contains(490708010u));
        return Task.CompletedTask;
    }
    private static Task NpcEvents()
    {
        var buyer=TownRouteCatalogTests.Character(30,10,11,12) with {Town=40,Area=4};
        LocalCommerceCatalog Catalog(string value)=>TownCommerceTests.Fixture((texts,_)=>
            texts["npc/local.npc"]+="[open visible event]\n"+value+"\n");
        Catalog("2156").RequireSale(buyer,1,2);
        Catalog("2535").RequireSale(buyer,1,2);
        Check.Throws<InvalidDataException>(()=>Catalog("2535").RequireSale(buyer with {Town=38,Area=1},1,2));
        foreach(string value in new[]{"59999","2156 59999","2535 59999","0","not-an-event"})
            Check.Throws<InvalidDataException>(()=>Catalog(value).RequireSale(buyer,1,2));
        return Task.CompletedTask;
    }
}

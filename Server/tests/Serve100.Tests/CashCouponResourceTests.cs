using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashCouponResourceTests
{
    private const uint Original=106034,Package=490709585;
    private const string Rows="106034 490709585 0 0 33800 `` 2 0 -1 -1 255\n108749 490709585 0 0 30420 `` 2 0 -1 -1 255\n108750 490709585 0 0 23660 `` 2 0 -1 -1 255";
    private const string Substitutions="79 106034 108749\n80 106034 108750";
    private const string PackageText="[name]\n`Intact coupon purchase package`\n[grade]\n1\n[rarity]\n2\n[stackable type]\n`[usable cera package]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[expiration date]\n`2030-12-09 06:00:00`\n[package data]\n822601 1\n[/package data]\n";
    private static string Coupon(uint group)=>"[name]\n`Synthetic coupon`\n[grade]\n1\n[rarity]\n"+(group==79?"2":"3")
        +"\n[stackable type]\n`[coupon]` "+group+" 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[expiration date]\n`2030-12-09 06:00:00`\n";
    private static ImmutableArray<LocalCashOffer> Offers(string? rows=null,string? substitutions=null,string policy="",string bonus="",
        string? coupon79=null,string? package=null,IReadOnlySet<uint>? existing=null,bool missingSource=false,bool add26=false,string? coupon26=null)
    {
        var texts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/(r)cerashop.etc"]="[package]\n"+(rows??Rows)+"\n[/package]\n"+policy,
            ["etc/chn_coupon.etc"]="[coupon]\n"+(substitutions??Substitutions)+"\n", // Native file has no closing marker.
            ["etc/chn_cerashop_multibonus.etc"]=bonus,
            ["stackable/package.stk"]=package??PackageText,
            ["stackable/coupon-a.stk"]=coupon79??Coupon(79),["stackable/coupon-b.stk"]=Coupon(79),["stackable/coupon-c.stk"]=Coupon(80),
            ["stackable/reward.stk"]="[name]\n`Material`\n[grade]\n1\n[rarity]\n1\n[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n"
        };
        var stackable=new Dictionary<long,string>{{Package,"stackable/package.stk"},{490709160,"stackable/coupon-a.stk"},
            {490709555,"stackable/coupon-b.stk"},{490709587,"stackable/coupon-c.stk"},{822601,"stackable/reward.stk"}};
        if(add26)
        {
            texts["etc/(r)cerashop.etc"]+="[premium]\n102036 2660834 5 0 0 1160 `five` 0 0\n[/premium]\n[item mod or ext]\n101662 2660834 5 0 0 580 `five` 0 0\n[/item mod or ext]\n";
            texts["etc/chn_coupon.etc"]+="26 102036 101662\n";
            texts["stackable/option.stk"]=texts["stackable/reward.stk"].Replace("`[material]` 0","`[etc]` 0");
            texts["stackable/coupon26.stk"]=coupon26??Coupon(26).Replace("[rarity]\n3","[rarity]\n1")
                .Replace("`[account]`","`[trade]`").Replace("[expiration date]\n`2030-12-09 06:00:00`\n","")
                +"[impossible contents]\n`gift`\n[/impossible contents]\n";
            stackable[2660834]="stackable/option.stk";stackable[2683473]="stackable/coupon26.stk";
        }
        if(missingSource)stackable.Remove(490709160);
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
        {{"stackable",stackable},{"equipment",new Dictionary<long,string>()}});
        var gifts=new LocalPvfGiftBoxCatalog(resources);
        var result=LocalPvfCashCouponCatalog.Prepare(resources,gifts,existing??(add26?new HashSet<uint>{Original,102036}:new HashSet<uint>{Original}));
        foreach(var offer in result)
            foreach(var source in offer.RequiredCouponTemplates)
                Check.True(gifts.Templates.TryGetValue(source.TemplateId,out var frozen)&&LocalItemRules.SameBoxSourceTemplate(source,frozen));
        return result;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in AnnualFestivalCommerceTests.Cases())yield return test;
        yield return("Coupon79/80 checkout freezes three exact sources and replacement prices without granting a coupon-free discount",Resources);
        yield return("Coupon79/80 catalog rejects extra purchase policy ambiguous substitution and unproved source effects",Refusals);
        yield return("Coupon26 cross-directory five-pack preserves quantity source policy and verified half price",AvatarCoupon);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual main commerce prepares coupon26 79 and80 destinations and all four complete source identities",Actual);}

    private static Task AvatarCoupon()
    {
        var offer=Offers(add26:true).Single(row=>row.Commodity==101662);
        Check.Equal(102036u,offer.OriginalCommodity);Check.Equal(2660834u,offer.TemplateId);Check.Equal(5u,offer.Count);Check.Equal(580u,offer.Cera);
        Check.Equal(2683473u,offer.RequiredCouponTemplates.Single().TemplateId);Check.True(offer.RequiredCouponTemplates.Single().ResourceExpiration is null);
        Check.Equal(2,Offers(add26:true,existing:new HashSet<uint>{Original}).Length);
        foreach(string invalid in new[]{Coupon(26),Coupon(79),"[stackable type]\n`[coupon]` 26 0\n"})
            Check.Equal(2,Offers(add26:true,coupon26:invalid).Length);
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        var offers=Offers();Check.Equal(2,offers.Length);
        var nine=offers.Single(row=>row.Commodity==108749);var seven=offers.Single(row=>row.Commodity==108750);
        Check.Equal(Original,nine.OriginalCommodity);Check.Equal(Package,nine.TemplateId);Check.Equal(1u,nine.Count);Check.Equal(30420u,nine.Cera);
        Check.Equal(Original,seven.OriginalCommodity);Check.Equal(Package,seven.TemplateId);Check.Equal(1u,seven.Count);Check.Equal(23660u,seven.Cera);
        Check.True(nine.RequiredCouponTemplates.Select(row=>row.TemplateId).Order().SequenceEqual(new uint[]{490709160,490709555}));
        Check.Equal(490709587u,seven.RequiredCouponTemplates.Single().TemplateId);
        long expiry=new DateTimeOffset(2030,12,9,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        foreach(var coupon in offers.SelectMany(row=>row.RequiredCouponTemplates))
        {
            Check.True(coupon.PvfGiftItem&&!coupon.CashPackage);Check.Equal(LocalItemKind.Stackable,coupon.Kind);
            Check.Equal(expiry,coupon.ResourceExpiration!.Value);Check.Equal(0u,coupon.RelativeLifetimeSeconds);
            Check.Equal((byte)1,coupon.MinimumLevel);Check.Equal(ushort.MaxValue,coupon.UsableJobs);
            Check.Equal(uint.MaxValue,coupon.StackLimit);Check.True(LocalItemRules.ValidTemplate(coupon));
        }
        Check.True(Offers(existing:new HashSet<uint>()).IsEmpty); // A replacement never creates an unproved original product.
        Check.Equal(1,Offers(existing:new HashSet<uint>{Original,108749}).Length);
        Check.Equal(2,Offers(substitutions:Substitutions+"\n26 102036 101662").Length); // No expansion to another coupon group.
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        foreach(string policy in new[]{
            "[buy restrict item]\n950 106034 102 1 1\n[/buy restrict item]\n",
            "[buy only cera point]\n490709585\n[/buy only cera point]\n",
            "[discount list]\n106034 40000\n[/discount list]\n",
            "[not stackable buy]\n490709585\n[/not stackable buy]\n",
            "[specific product mileage]\n106034 1\n[/specific product mileage]\n",
            "[return user buy restrict code]\n106034 1\n[/return user buy restrict code]\n"})Check.True(Offers(policy:policy).IsEmpty);
        Check.True(Offers(bonus:"106034 1").IsEmpty);
        Check.Equal(1,Offers(policy:"[buy restrict item]\n951 108749 100 1 0\n[/buy restrict item]\n").Length);
        Check.Equal(1,Offers(substitutions:Substitutions+"\n79 106034 108749").Length);
        Check.True(Offers(substitutions:Substitutions.Replace("79 106034 108749","80 106034 108749")).IsEmpty);
        Check.Equal(1,Offers(substitutions:Substitutions.Replace("79 106034 108749","79 106035 108749")).Length);
        Check.Equal(1,Offers(rows:Rows.Replace("108749 490709585","108749 822601")).Length);
        Check.Equal(1,Offers(rows:Rows.Replace("30420 `` 2 0","30420 `` 99 0")).Length);
        Check.Equal(1,Offers(rows:Rows.Replace("30420 `` 2 0 -1 -1 255","30420 `` 2 70200 -1 -1 255")).Length);
        Check.True(Offers(rows:Rows.Replace("33800 `` 2 0","33800 `` 1 0")).IsEmpty);
        Check.True(Offers(package:PackageText.Replace("`[usable cera package]` 0","`[cera package]` 0")).IsEmpty);
        foreach(string source in new[]{Coupon(79).Replace("79 0","79 1"),Coupon(79).Replace("`[coupon]` 79 0","`[etc]` 0"),
            Coupon(79).Replace("`[account]`","`[trade]`"),Coupon(79).Replace("[minimum level]\n1","[minimum level]\n2"),
            Coupon(79)+"[hp recovery]\n100 0\n",Coupon(79)+"[usable period]\n1\n",Coupon(79)+"[unproved qualification]\n1\n"})
            Check.Equal(1,Offers(coupon79:source).Length);
        Check.Equal(1,Offers(missingSource:true).Length);
        Check.Throws<InvalidDataException>(()=>Offers(rows:Rows+" trailing"));
        Check.Throws<InvalidDataException>(()=>Offers(substitutions:Substitutions+" trailing"));
        Check.Throws<InvalidDataException>(()=>Offers(substitutions:Substitutions+"\n79 106034"));
        Check.Throws<InvalidDataException>(()=>Offers(policy:"[buy restrict item]\n950 108749 102 1\n[/buy restrict item]\n"));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds);catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        foreach(uint shared in new uint[]{490017334,490017335,490017336,490017337,490709560})
            Check.True(items.Get(shared) is {AccountCommonInventory:true,PvfGiftItem:true},"Shared material must retain its complete native acquisition before gift registration");
        var resources=new CommerceResourceTexts(provider);
        var character=new LocalCharacter(1,0,"coupon",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        foreach(var expected in new[]{(Sku:108749u,Price:30420u,Sources:new uint[]{490709160,490709555}),
            (Sku:108750u,Price:23660u,Sources:new uint[]{490709587})})
        {
            var offer=catalog.ResolveCash(character,expected.Sku);Check.Equal(Original,offer.OriginalCommodity);Check.Equal(Package,offer.TemplateId);
            Check.Equal(1u,offer.Count);Check.Equal(expected.Price,offer.Cera);
            Check.True(offer.RequiredCouponTemplates.Select(source=>source.TemplateId).Order().SequenceEqual(expected.Sources));
            foreach(var source in offer.RequiredCouponTemplates)
            {
                string path=resources.Resolve("stackable",source.TemplateId);
                var frozen=LocalPvfGiftItemTemplates.Parse(source.TemplateId,false,resources.Text(path),resources.Hash(path));
                Check.True(LocalItemRules.SameBoxSourceTemplate(frozen,source));
                Check.True(catalog.TemplateIds.Contains(source.TemplateId));
                Check.True(items.Get(source.TemplateId) is {} loaded&&LocalItemRules.SameBoxSourceTemplate(source,loaded));
                Check.Equal(new DateTimeOffset(2030,12,9,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),source.ResourceExpiration!.Value);
            }
        }
        var avatar=catalog.ResolveCash(character,101662);Check.Equal(102036u,avatar.OriginalCommodity);
        Check.Equal(5u,avatar.Count);Check.Equal(580u,avatar.Cera);Check.Equal(2660834u,avatar.TemplateId);
        var coupon=avatar.RequiredCouponTemplates.Single();Check.Equal(2683473u,coupon.TemplateId);Check.True(coupon.ResourceExpiration is null);
        Check.True(items.Get(coupon.TemplateId) is {} current&&LocalItemRules.SameBoxSourceTemplate(coupon,current));
        Check.True(catalog.TemplateIds.Contains(coupon.TemplateId));
        string couponPath=resources.Resolve("stackable",coupon.TemplateId);
        Check.True(LocalItemRules.SameBoxSourceTemplate(coupon,LocalPvfGiftItemTemplates.Parse(coupon.TemplateId,false,resources.Text(couponPath),resources.Hash(couponPath))));
        Check.Equal(33800u,catalog.ResolveCash(character,Original).Cera);return Task.CompletedTask;
    }
}

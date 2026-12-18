using MySqlConnector;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashMonthlyPurchaseTests
{
    private const uint Sku=700501,Source=822501;
    private const string Definition="[name]\n`Monthly material`\n[grade]\n1\n[rarity]\n1\n[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n[usable period]\n15\n";
    private static ImmutableArray<LocalCashOffer> Offers(string row="700501 822501 1 0 0 37 `one` 0 0",string restriction="950 700501 102 1 1",
        string extra="",string coupon="",string bonus="",string? definition=null,IReadOnlySet<uint>? existing=null)
    {
        var texts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/(r)cerashop.etc"]="[item event]\n"+row+"\n[/item event]\n[buy restrict item]\n"+restriction+"\n[/buy restrict item]\n"+extra,
            ["etc/chn_coupon.etc"]=coupon,["etc/chn_cerashop_multibonus.etc"]=bonus,["stackable/monthly.stk"]=definition??Definition
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            {"stackable",new Dictionary<long,string>{{Source,"stackable/monthly.stk"}}},
            {"equipment",new Dictionary<long,string>()}
        };
        var resources=new CommerceResourceTexts(texts,indices);var gifts=new LocalPvfGiftBoxCatalog(resources);
        var result=LocalPvfCashMonthlyCatalog.Prepare(resources,gifts,existing??new HashSet<uint>());
        if(!result.IsEmpty)
        {
            Check.True(gifts.Templates.ContainsKey(Source));Check.Equal(1296000u,gifts.Templates[Source].RelativeLifetimeSeconds);
            Check.True(gifts.Get(Source) is null); // Ordinary material has complete acquisition without an opening/use owner.
        }
        return result;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Monthly cash ordinary acquisition preserves source TTL and exact period102 account qualification",Resources);
        yield return("Monthly cash native first-day0600 calendar handles exact boundary year rollover and leap February",Calendar);
        yield return("Monthly disguise bundle requires the complete fifty plus fifty bonus and exact restriction",DisguiseResources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual seven monthly item-event SKUs and disguise bonus rollback replay account limit and cold facts",Actual);}

    private static Task DisguiseResources()
    {
        string bonus="[one plus one bonus item info ipg]\n[bonus item]\n105947 490708133 50 490708134 50\n[/bonus item]\n[/one plus one bonus item info ipg]\n";
        ImmutableArray<LocalCashOffer> Prepare(string bonusText,string policy="221 105947 102 1 1",string price="22500")
        {
            var texts=new Dictionary<string,string>
            {
                ["etc/(r)cerashop.etc"]="[item event]\n105947 490709085 1 0 0 "+price+" `one` 1 0\n[/item event]\n[buy restrict item]\n"+policy+"\n[/buy restrict item]\n",
                ["etc/chn_coupon.etc"]="",["etc/chn_cerashop_multibonus.etc"]=bonusText,
                ["stackable/box.stk"]=Definition.Replace("`[material]` 0","`[booster]` 0")
            };
            var index=new Dictionary<long,string>{{490709085,"stackable/box.stk"}};
            foreach(var row in CashDisguiseResourceTests.Definitions())
            {string path=$"stackable/{row.Key}.stk";texts[path]=row.Value;index[row.Key]=path;}
            var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
                {{"stackable",index},{"equipment",new Dictionary<long,string>()}});
            return LocalPvfCashMonthlyCatalog.Prepare(resources,new(resources),new HashSet<uint>());
        }
        var offer=Prepare(bonus).Single();Check.Equal(221u,offer.AccountRestriction);Check.Equal(2,offer.BonusItems.Length);
        Check.True(offer.BonusItems.Select(b=>b.TemplateId).SequenceEqual(new uint[]{490708133,490708134}));
        Check.True(offer.BonusItems.All(b=>b.Count==50));
        foreach(string changed in new[]{"",bonus.Replace("133 50","133 49"),bonus.Replace("490708134 50",""),
            bonus.Replace("[/one plus one bonus item info ipg]","[bonus item]\n105947 490708133 50 490708134 50\n[/bonus item]\n[/one plus one bonus item info ipg]")})
            Check.True(Prepare(changed).IsEmpty);
        Check.True(Prepare(bonus,"221 105947 102 2 1").IsEmpty);Check.True(Prepare(bonus,price:"22000").IsEmpty);
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        var offer=Offers().Single();Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(37u,offer.Cera);
        Check.Equal(950u,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);Check.Equal(LocalCashPurchasePeriod.Monthly,offer.AccountPeriod);
        Check.Equal(1,Offers(row:"700502 822501 2 0 0 19 `different` 1 0",restriction:"951 700502 102 2 1").Length);
        Check.True(Offers(existing:new HashSet<uint>{Sku}).IsEmpty);
        foreach(string restriction in new[]{"950 700501 101 1 1","950 700501 0 1 1","950 700501 102 1 0","950 700501 102 0 1",
            "950 700501 102 256 1","950 700501 102 1 1\n950 700502 102 1 1","950 700501 102 1 1\n951 700501 102 1 1"})
            Check.True(Offers(restriction:restriction).IsEmpty);
        foreach(string row in new[]{"700501 822501 1 1 0 37 `x` 0 0","700501 822501 1 0 1 37 `x` 0 0","700501 822501 1 0 0 37 `x` 2 0",
            "700501 822501 1 0 0 37 `x` 99 0","700501 822501 1 0 0 37 `x` 1 70000","700501 822501 0 0 0 37 `x` 0 0"})
            Check.True(Offers(row:row).IsEmpty);
        foreach(string extra in new[]{"[discount list]\n700501 38\n[/discount list]\n","[buy only cera point]\n822501\n[/buy only cera point]\n",
            "[not stackable buy]\n700501\n[/not stackable buy]\n","[specific product mileage]\n700501 1\n[/specific product mileage]\n",
            "[return user buy restrict code]\n700501 1\n[/return user buy restrict code]\n"})Check.True(Offers(extra:extra).IsEmpty);
        Check.True(Offers(coupon:"[coupon]\n79 700400 700501\n").IsEmpty); // Shipped coupon table ends at EOF, without a closing tag.
        Check.True(Offers(bonus:"700501 1").IsEmpty);
        Check.True(Offers(definition:Definition+"[monthly delete item]\n1\n").IsEmpty);
        Check.Throws<InvalidDataException>(()=>Offers(row:"700501 822501 1 0 0 37 `x` 0 0 truncated"));
        Check.Throws<InvalidDataException>(()=>Offers(restriction:"950 700501 102 1"));return Task.CompletedTask;
    }
    private static Task Calendar()
    {
        var offset=TimeSpan.FromHours(8);
        foreach(var row in new[]{
            (Now:new DateTimeOffset(2026,10,1,5,59,59,offset),Start:new DateTimeOffset(2026,9,1,6,0,0,offset),Next:new DateTimeOffset(2026,10,1,6,0,0,offset)),
            (Now:new DateTimeOffset(2026,10,1,6,0,0,offset),Start:new DateTimeOffset(2026,10,1,6,0,0,offset),Next:new DateTimeOffset(2026,11,1,6,0,0,offset)),
            (Now:new DateTimeOffset(2026,12,31,23,59,59,offset),Start:new DateTimeOffset(2026,12,1,6,0,0,offset),Next:new DateTimeOffset(2027,1,1,6,0,0,offset)),
            (Now:new DateTimeOffset(2028,2,29,23,59,59,offset),Start:new DateTimeOffset(2028,2,1,6,0,0,offset),Next:new DateTimeOffset(2028,3,1,6,0,0,offset))})
        {
            Check.Equal(row.Start.ToUnixTimeSeconds(),LocalCashPurchaseLimits.MonthStart(row.Now));
            Check.Equal(row.Next.ToUnixTimeSeconds(),LocalCashPurchaseLimits.NextMonthStart(row.Now));
            Check.Equal(row.Start.ToUnixTimeSeconds(),LocalCashPurchaseLimits.MonthStart(row.Now.ToUniversalTime()));
        }
        return Task.CompletedTask;
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        var resources=new CommerceResourceTexts(provider);
        var character=new LocalCharacter(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        (uint Sku,uint Source,uint Price,uint Limit)[] expected=[(105880,490708194,12000,168),(105741,490706390,2000,143),
            (105692,490705612,9999,132),(105693,490705613,8888,133),(105694,490705614,1999,134),(105695,490705615,1599,135),
            (105947,490709085,22500,221)];
        foreach(var row in expected)
        {
            var offer=catalog.ResolveCash(character,row.Sku);Check.Equal(row.Source,offer.TemplateId);Check.Equal(row.Price,offer.Cera);
            Check.Equal(row.Limit,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);Check.Equal(LocalCashPurchasePeriod.Monthly,offer.AccountPeriod);
            Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Monthly),catalog.CashPurchasePolicies[row.Limit]);
            Check.Equal(1u,catalog.CashPurchaseLimits[row.Limit]);Check.True(catalog.TemplateIds.Contains(row.Source));
            var source=items.Get(row.Source);Check.True(source is not null&&source.PvfGiftItem&&!source.CashPackage);
            string path=resources.Resolve("stackable",row.Source);
            var frozen=LocalPvfGiftItemTemplates.Parse(row.Source,false,resources.Text(path),resources.Hash(path));
            Check.True(LocalItemRules.SameBoxSourceTemplate(frozen,source!));
            Check.Equal(row.Sku is 105741 or 105947?0u:1296000u,source!.RelativeLifetimeSeconds);
        }
        await CommerceIntegrationTests.MonthlyDisguiseActual(catalog,items);
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task MonthlyDisguiseActual(ILocalCommerceCatalog catalog,ILocalItemTemplates items)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=50000,asset_revision=asset_revision+1");
        var store=(await path.OpenStoreAsync());ImmutableArray<LocalItemAsset> committed;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()))))
        {
            await Enter(owner);string before=MonthlyCashFacts(path);
            Sql(path,"CREATE TRIGGER reject_disguise_bonus BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=490708134 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='disguise bonus rollback'; END IF; END");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,new LocalCashBuyCommand(2890,105947))).Result);
            Check.Equal(before,MonthlyCashFacts(path));Sql(path,"DROP TRIGGER reject_disguise_bonus");
            var bought=await Run(owner,new LocalCashBuyCommand(2891,105947));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            Check.Equal(27500L,bought.Assets!.Cera);Check.Equal(1u,bought.Assets.CashPurchases[221].Count);
            committed=LocalItemRules.All(bought.Assets).ToImmutableArray();Check.Equal(3,committed.Length);
            foreach(var (id,count) in new(uint,uint)[]{(490709085,1),(490708133,50),(490708134,50)})
                Check.Equal(count,committed.Single(row=>row.Template.TemplateId==id).Count);
            string paid=MonthlyCashFacts(path);Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(2891,105947))).Result);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(2892,105947))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var coldStore=(await path.RestartStoreAsync());
        await using var cold=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,items,new LocalEntryExecutor(coldStore,new Characters())));
        await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);
        Check.Equal(27500L,saved.Cera);AssertCartRows(committed,LocalItemRules.All(saved));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(2893,105947))).Result);
        await cold.SubmitAsync(new LocalExitCommand(0));
    }
}

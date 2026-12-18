using MySqlConnector;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashActionSourceTests
{
    private const string Common="[name]\n`Intact action source`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[stack limit]\n10\n";
    internal const string Skin=Common+"[stackable type]\n`[etc]` 1\n[action type]\n`[open creature skin slot]`\n[/action type]\n[use action packet]\n0\n[action usable place]\n`[village]`\n[/action usable place]\n";
    internal const string Avatar=Common+"[stackable type]\n`[etc]` 0\n[action type]\n`[change avatar]` 400001 400002 0 5 400003 400004 0 5\n[/action type]\n[stackable action limit indexes]\n400001 400003\n[/stackable action limit indexes]\n[action usable place]\n`[village]` `[seria room]` `[dont use assult]`\n[/action usable place]\n[string data]\n`A later use selection`\n[/string data]\n[int data]\n9997\n[int data]\n";
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    private static LocalItemTemplate Parse(string text,uint id=CashOrdinaryPurchaseTests.Source)
        =>LocalPvfGiftItemTemplates.Parse(id,false,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Action source MySQL acquisition charges CERA only and retains source instead of applying its later action",CommerceIntegrationTests.ActionSourceStorage);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Action source acquisition validates complete native metadata and grants ordinary cores without selected targets",Metadata);
        yield return("Action source ordinary purchase retains source type directory and every supplemental cash qualification",Purchases);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual pet skin and artifact clone sources acquire intact and monthly clone source retains fifteen days",Actual);}

    private static Task Metadata()
    {
        var now=DateTimeOffset.UnixEpoch.AddDays(1);
        foreach(string text in new[]{Skin,Avatar,Avatar.Replace("[int data]\n9997\n[int data]","[int data]\n-2147483648 2147483647\n[/int data]",StringComparison.Ordinal)})
        {
            var source=Parse(text);Check.Equal(LocalItemKind.Stackable,source.Kind);Check.True(source.PvfGiftItem&&!source.CashPackage);
            Check.Equal((ushort)65,source.FirstBagSlot);Check.Equal((ushort)120,source.LastBagSlot);
            var grant=LocalGiftBoxRules.Grant(source,3,now);Check.Equal(3u,grant.Count);Check.Equal(119,grant.Raw119.Length);
            Check.True(grant.Raw119.All(value=>value==0)&&grant.Detail.IsDefaultOrEmpty&&grant.PreserveIdentity==Guid.Empty);
            Check.True(grant.Attributes.ExpiresAt is null);Check.Equal(820102u,Parse(text,820102).TemplateId);
        }
        var timed=Parse(Avatar+"[usable period]\n15\n");Check.Equal(1296000u,timed.RelativeLifetimeSeconds);
        Check.Equal(now.AddDays(15).ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(timed,1,now).Attributes.ExpiresAt!.Value);
        foreach(string changed in new[]{Skin.Replace("`[etc]` 1","`[etc]` 0",StringComparison.Ordinal),Skin.Replace("`[etc]` 1","`[etc]` 2",StringComparison.Ordinal),
            Skin.Replace("`[open creature skin slot]`","`[open creature skin slot]` 1",StringComparison.Ordinal),Skin.Replace("[/action type]\n","",StringComparison.Ordinal),
            Skin.Replace("[use action packet]\n0","[use action packet]\n2",StringComparison.Ordinal),Skin+"[int data]\n1\n[/int data]\n",
            Skin+"[creature detail]\n1\n",Skin+"[unproved acquisition field]\n1\n",Skin+"[action type]\n`[open creature skin slot]`\n[/action type]\n",
            Avatar.Replace("`[etc]` 0","`[etc]` 1",StringComparison.Ordinal),Avatar.Replace("400001 400002 0 5","400001 400002 0",StringComparison.Ordinal),
            Avatar.Replace("400001 400002 0 5","400001 400002 1 5",StringComparison.Ordinal),Avatar.Replace("400001 400002 0 5","400001 400002 0 6",StringComparison.Ordinal),
            Avatar.Replace("400001 400002 0 5","0 400002 0 5",StringComparison.Ordinal),Avatar.Replace("400001 400002 0 5","2147483648 400002 0 5",StringComparison.Ordinal),
            Avatar.Replace("400003 400004 0 5","400001 400004 0 5",StringComparison.Ordinal),Avatar.Replace("400001 400003\n","400001 400004\n",StringComparison.Ordinal),
            Avatar.Replace("400001 400003\n","400001 400001\n",StringComparison.Ordinal),Avatar.Replace("[/stackable action limit indexes]\n","",StringComparison.Ordinal),
            Avatar.Replace("`[village]`","`[unknown place]`",StringComparison.Ordinal),Avatar.Replace("[/action usable place]\n","",StringComparison.Ordinal),
            Avatar.Replace("9997\n[int data]","2147483648\n[int data]",StringComparison.Ordinal),Avatar+"[int data]\n1\n",
            Avatar.Replace("[/string data]\n","",StringComparison.Ordinal),Avatar+"[avatar instance detail]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Parse(changed));
        return Task.CompletedTask;
    }

    private static Task Purchases()
    {
        foreach(string section in new[]{"item etc","item mod or ext","premium"})
        foreach(string source in new[]{Skin,Avatar})
        {
            var offer=CashOrdinaryPurchaseTests.Catalog(definition:source,section:section).ResolveCash(Character,CashOrdinaryPurchaseTests.Sku);
            Check.Equal(CashOrdinaryPurchaseTests.Source,offer.TemplateId);Check.Equal(5u,offer.Count);Check.Equal(7u,offer.Cera);
            Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.CharacterRestriction);
            foreach(string policy in new[]{"[buy restrict item]\n950 700301 90 1 0\n[/buy restrict item]\n",
                "[buy only cera point]\n820101\n[/buy only cera point]\n","[not stackable buy]\n700301\n[/not stackable buy]\n",
                "[not stackable buy]\n820101\n[/not stackable buy]\n","[specific product mileage]\n700301 1\n[/specific product mileage]\n",
                "[return user buy restrict code]\n700301 1\n[/return user buy restrict code]\n"})
                Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:source,section:section,policy:policy).ResolveCash(Character,CashOrdinaryPurchaseTests.Sku));
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:source,section:section,
                row:"700301 820101 5 0 0 7 `source` 0 70052").ResolveCash(Character,CashOrdinaryPurchaseTests.Sku));
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:source,section:section,
                coupon:"[coupon]\n26 700302 700301\n[/coupon]\n").ResolveCash(Character,CashOrdinaryPurchaseTests.Sku));
        }
        foreach(string section in new[]{"item etc","premium"})
            Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(section:section).ResolveCash(Character,CashOrdinaryPurchaseTests.Sku));
        Check.Throws<InvalidDataException>(()=>CashOrdinaryPurchaseTests.Catalog(definition:Skin.Replace("`[etc]` 1","`[etc]` 0",StringComparison.Ordinal),section:"item etc")
            .ResolveCash(Character,CashOrdinaryPurchaseTests.Sku));
        return Task.CompletedTask;
    }

    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        var resources=new CommerceResourceTexts(provider);var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));
        foreach(var expected in new[]{(Sku:105301u,Source:490703887u,Cera:3000u,Lifetime:0u),
            (Sku:105744u,Source:490706392u,Cera:40000u,Lifetime:0u),(Sku:105880u,Source:490708194u,Cera:12000u,Lifetime:1296000u)})
        {
            var offer=catalog.ResolveCash(Character,expected.Sku);Check.Equal(expected.Source,offer.TemplateId);Check.Equal(expected.Cera,offer.Cera);Check.Equal(1u,offer.Count);
            string path=resources.Resolve("stackable",expected.Source);string text=resources.Text(path);string hash=resources.Hash(path);
            var complete=LocalPvfGiftItemTemplates.Parse(expected.Source,false,text,hash);
            Check.True(LocalItemRules.SameBoxSourceTemplate(complete,items.Get(expected.Source)!));Check.Equal(hash,complete.ResourceHash);
            Check.Equal(expected.Lifetime,complete.RelativeLifetimeSeconds);var grant=LocalGiftBoxRules.Grant(complete,1,now);
            Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Raw119.Length==119);Check.Equal(LocalItemKind.Stackable,grant.Template.Kind);
            if(expected.Lifetime!=0)Check.Equal(now.AddDays(15).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            else Check.True(grant.Attributes.ExpiresAt is null);
            if(expected.Sku==105880){Check.Equal(168u,offer.AccountRestriction);Check.Equal(LocalCashPurchasePeriod.Monthly,offer.AccountPeriod);}
            else{Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.CharacterRestriction);}
        }
        await CommerceIntegrationTests.ActualActionSourceStorage(catalog,items,now);
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task ActionSourceStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        string definition=CashActionSourceTests.Skin+CashOrdinaryPurchaseTests.NpcMaterials+CashOrdinaryPurchaseTests.NpcDaily;
        var catalog=CashOrdinaryPurchaseTests.Catalog(definition:definition,section:"item etc");var items=new CashOrdinaryPurchaseTests.Items(definition);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters())));await Enter(owner);
        var before=await store.ReadAssetsAsync(Account(owner),default);
        for(ushort sequence=901;sequence<=902;sequence++)
            Check.Equal(LocalCommerceStatus.CashBought,(await Run(owner,new LocalCashBuyCommand(sequence,CashOrdinaryPurchaseTests.Sku))).Result);
        var after=await store.ReadAssetsAsync(Account(owner),default);Check.Equal(before.Cera-14,after.Cera);Check.Equal(before.Gold,after.Gold);
        var sources=LocalItemRules.All(after).Where(row=>row.Template.TemplateId==CashOrdinaryPurchaseTests.Source).ToArray();
        Check.Equal(10L,sources.Sum(row=>(long)row.Count));Check.True(sources.All(row=>row.Detail.IsDefaultOrEmpty&&row.Raw119.Length==119&&row.InstanceId!=Guid.Empty));
        Check.True(LocalFateExchangeRules.Same(before.Exchange,after.Exchange));Check.Equal(0,Account(owner).Selected!.Gameplay.CharacterCashPurchases.Count);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(902,CashOrdinaryPurchaseTests.Sku))).Result);
        Check.True(LocalItemRules.SameAssets(after,await store.ReadAssetsAsync(Account(owner),default)));
    }
    internal static async Task ActualActionSourceStorage(LocalCommerceCatalog catalog,ILocalItemTemplates items,DateTimeOffset now)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=50000,asset_revision=asset_revision+1");
        var store=(await path.OpenStoreAsync());
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now));await Enter(owner);
        var before=await store.ReadAssetsAsync(Account(owner),default);var command=new LocalCashBuyCommand(903,ImmutableArray.Create(105301u,105744u));
        Check.Equal(LocalCommerceStatus.CashBought,(await Run(owner,command)).Result);var after=await store.ReadAssetsAsync(Account(owner),default);
        Check.Equal(7000L,after.Cera);Check.Equal(before.Gold,after.Gold);var sources=LocalItemRules.All(after);
        Check.True(sources.Select(row=>row.Template.TemplateId).Order().SequenceEqual(new uint[]{490703887,490706392}));
        Check.True(sources.All(row=>row.Count==1&&row.InstanceId!=Guid.Empty&&row.Detail.IsDefaultOrEmpty&&row.Raw119.Length==119&&row.Attributes.ExpiresAt is null));
        Check.True(LocalFateExchangeRules.Same(before.Exchange,after.Exchange));Check.Equal(0,Account(owner).Selected!.Gameplay.CharacterCashPurchases.Count);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);Check.True(LocalItemRules.SameAssets(after,await store.ReadAssetsAsync(Account(owner),default)));
    }
}

using Serve100.Game;
using Serve100.Protocol;
using System.Collections.Immutable;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalMileageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mileage item credit preserves purchase-source and daily accounting with an explicit source limit",Wallet);
        yield return("110CN purchase mileage keeps crediting spent-down accounts without overflowing wallet fields",UncappedWallet);
        yield return("Mileage price rounding uses the native float rule and rejects unsupported rates",Rounding);
        yield return("Mileage native507 and full413 vectors preserve action and independent wallet fields",Protocol);
        yield return("Mileage Host507 owns only action72 and projects committed balance with exact inventory and replay refusal",HostProjection);
        yield return("Mileage box use debits exactly one complete source and rejects lock expiry arguments and overflow",Items);
        yield return("Mileage box resource binds exact action72 amount finite source and town-only use metadata",Resources);
        yield return("Mileage cart keeps item quotas and credits full CERA awards across the former 20000 limit",Carts);
        yield return("110CN avatar expansion past the legacy stages credits an account at 20000 and validates the precise reward",ExpansionMileage);
        yield return("Mileage shop freezes positive free periodic and explicitly annual account purchase policies",ShopResources);
        yield return("Mileage purchase resources use category percentages and fixed product overrides without changing prices",AwardResources);
        yield return("Mileage remains optional for a complete ordinary catalog without mileage resource ownership",OptionalCatalog);
    }
    private static Task OptionalCatalog()
    {
        var catalog=CommerceTests.FixtureCatalog();
        Check.Equal(0u,catalog.PurchaseMileage(99,7));Check.Equal<uint?>(0u,catalog.MileagePurchaseLimit);
        var buyer=new LocalCharacter(1,0,"OPTIONAL",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        Check.Equal(7u,catalog.ResolveCash(buyer,99).Cera);return Task.CompletedTask;
    }
    private static Task Wallet()
    {
        var before=new LocalMileageWallet(25,19990,7);
        var item=LocalMileageRules.AddItem(before,600);
        Check.Equal(new LocalMileageWallet(625,19990,7),item);
        var purchase=LocalMileageRules.AddPurchase(item,1014,20000);
        Check.Equal(new LocalMileageWallet(635,20000,7),purchase);
        Check.Equal(purchase,LocalMileageRules.AddPurchase(purchase,1014,20000));
        Check.Equal(new LocalMileageWallet(35,20000,7),LocalMileageRules.Spend(purchase,600));
        Check.Equal(purchase,LocalMileageRules.Spend(purchase,0));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.Spend(purchase,636));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddItem(before,0));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddItem(new(int.MaxValue,0,0),1));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddPurchase(new(int.MaxValue,0,0),1,20000));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddPurchase(before,1,0));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.Validate(new(-1,0,0)));
        Check.Equal(new LocalMileageWallet(25,19990,7),before);
        return Task.CompletedTask;
    }
    private static Task UncappedWallet()
    {
        var before=new LocalMileageWallet(50,20000,3);
        var credited=LocalMileageRules.AddPurchase(before,1014,null);
        Check.Equal(new LocalMileageWallet(1064,21014,3),credited);
        var spent=LocalMileageRules.Spend(credited,1064);
        Check.Equal(new LocalMileageWallet(1014,22028,3),LocalMileageRules.AddPurchase(spent,1014,null));
        Check.Equal(new LocalMileageWallet(11,int.MaxValue,3),LocalMileageRules.AddPurchase(new(1,int.MaxValue-1,3),10,null));
        Check.Equal(new LocalMileageWallet(10,int.MaxValue,3),LocalMileageRules.AddPurchase(new(0,int.MaxValue,3),10,null));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddPurchase(new(int.MaxValue,20000,3),1,null));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.AddPurchase(before,uint.MaxValue,null));
        return Task.CompletedTask;
    }
    private static Task Rounding()
    {
        Check.Equal(1014u,LocalMileageRules.PurchaseAward(33800,3));
        Check.Equal(913u,LocalMileageRules.PurchaseAward(30420,3));
        Check.Equal(20u,LocalMileageRules.PurchaseAward(666,3));
        Check.Equal(0u,LocalMileageRules.PurchaseAward(0,3));
        Check.Equal(1u,LocalMileageRules.PurchaseAward(50,1));
        Check.Equal(0u,LocalMileageRules.PurchaseAward(49,1));
        Check.Throws<InvalidDataException>(()=>LocalMileageRules.PurchaseAward(33800,101));
        return Task.CompletedTask;
    }
    private static Task Protocol()
    {
        var dto=LocalQuestTicketPackets.Read(Convert.FromHexString("41000000000000480000000000000000000000"));
        Check.Equal(72u,dto.Action);Check.Equal((ushort)65,dto.Slot);
        Check.Bytes(Convert.FromHexString("0141000048000000"),LocalQuestTicketPackets.Accepted(dto));
        Check.Bytes(Convert.FromHexString("00000041000048000000"),LocalQuestTicketPackets.Rejected(dto));
        Check.Bytes(Convert.FromHexString("00580200000700000003000000"),LocalMileagePackets.Snapshot(600,7,3));
        Check.Throws<ProtocolException>(()=>LocalMileagePackets.Snapshot(-1,0,0));
        return Task.CompletedTask;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(LocalCharacter character,LocalTownPoint point)=>true;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class MileageItems(LocalMileageItemDefinition definition):ILocalMileageItemCatalog
    {public LocalMileageItemDefinition? GetMileageItem(uint id)=>id==definition.Template.TemplateId?definition:null;}
    private static Task Items()
    {
        var character=new LocalCharacter(1,0,"MILE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character){Mileage=new(20,10,3)};
        var template=new LocalItemTemplate(820201,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64))
            {PvfGiftItem=true,ResourceExpiration=2000000000};
        var now=DateTimeOffset.Parse("2026-11-11T12:00:00+08:00");var grant=LocalGiftBoxRules.Grant(template,2,now);
        var source=new LocalItemAsset(Guid.NewGuid(),template,2,0,65,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[source],Mileage=account.Mileage};
        var definition=new LocalMileageItemDefinition(template,600,["village","seria room"]);
        var request=new LocalMileageItemCommand(1,65,0);var towns=new Towns();
        var plan=LocalMileageItemRules.Plan(account,before,request,definition,towns,now.ToUnixTimeMilliseconds()) with {Catalog=new MileageItems(definition)};
        Check.Equal(new LocalMileageWallet(620,10,3),plan.Assets.Mileage);Check.Equal(1u,plan.Assets.Items.Single().Count);
        Check.Equal(source.InstanceId,plan.Assets.Items.Single().InstanceId);Check.Equal(character,plan.Character);
        LocalMileageItemRules.ValidatePlan(account,before,plan);
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.Plan(account,before with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},request,definition,towns,now.ToUnixTimeMilliseconds()));
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.Plan(account,before,request with {Action=239},definition,towns,now.ToUnixTimeMilliseconds()));
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.Plan(account,before,request,definition,towns,2000000000000));
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.Plan(account,before,request,definition with {Amount=0},towns,now.ToUnixTimeMilliseconds()));
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Mileage=new(621,10,3)}}));
        Check.Throws<InvalidDataException>(()=>LocalMileageItemRules.ValidatePlan(account,before,plan with {Definition=definition with {Amount=601},Assets=plan.Assets with {Mileage=new(621,10,3)}}));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        const string text="[name]\n`mileage`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[stack limit]\n1000\n[expiration date]\n`2030-04-08 06:00:00`\n[action type]\n`[add mileage]` 600\n[/action type]\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n[use action packet]\n1\n";
        var definition=LocalMileageResources.Parse(820201,text,new string('A',64));
        Check.Equal(600,definition.Amount);Check.True(definition.Places.SequenceEqual(new[]{"village","seria room"}));
        string daily=text.Replace("[expiration date]\n`2030-04-08 06:00:00`\n","")+"[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n[daily delete item]\n1\n";
        var dailyDefinition=LocalMileageResources.Parse(820202,daily,new string('A',64));Check.True(dailyDefinition.Template.DailyDeletion);
        var autumn=LocalMileageResources.Parse(820203,text.Replace("`[seria room]`","`[seria room]` `[dont use assult]`"),new string('A',64));
        Check.True(autumn.Places.Contains("dont use assult"));
        Check.Throws<InvalidDataException>(()=>LocalMileageResources.Parse(820202,daily.Replace("ban redeemitem","allow unknown"),new string('A',64)));
        foreach(string invalid in new[]{text.Replace("600","0"),text.Replace("600","2147483648"),text.Replace("[add mileage]","[add money]"),
            text.Replace("[use action packet]\n1","[use action packet]\n0"),text.Replace("[village]","[dungeon]"),
            text.Replace("[/action type]\n",""),text+"[extra wallet action]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalMileageResources.Parse(820201,invalid,new string('A',64)));
        return Task.CompletedTask;
    }
    private sealed class CartCatalog:ILocalCommerceCatalog,ILocalItemTemplates
    {
        public bool UnsupportedDaily;
        public uint? MileagePurchaseLimit=>null;
        public uint PurchaseMileage(uint commodity,uint cera)=>commodity switch
        {
            820303=>31u,106473=>LocalMileageRules.PurchaseAward(cera,1),_=>0
        };
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity switch
        {
            106473=>new(commodity,490712533,1,1980){TargetAvatarExpansion=368},
            820301=>new(commodity,820302,1,0){MileageOnly=true,MileagePrice=400,AccountRestriction=LocalMileagePurchaseRules.Counter(commodity),AccountLimit=2,AccountPeriod=LocalCashPurchasePeriod.Lifetime},
            820304=>new(commodity,820302,1,0){MileageOnly=true,AccountRestriction=303,AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Daily},
            820305=>new(commodity,820302,1,0){NativeFreePointOnly=true,AccountRestriction=310,AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Weekly},
            LocalPremiumRules.Commodity=>new(commodity,LocalPremiumRules.TemplateId,1,0){Gold=LocalPremiumRules.Gold,Premium=new(LocalPremiumRules.Conqueror,LocalPremiumRules.Duration,LocalPremiumRules.SourceHash)},
            820303=>new(commodity,820302,1,100){AccountRestriction=UnsupportedDaily?300u:0,AccountLimit=UnsupportedDaily?1u:0,AccountPeriod=LocalCashPurchasePeriod.Daily},_=>throw new InvalidDataException()
        };
        public LocalItemTemplate? Get(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64)){PvfGiftItem=true};
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
    }
    private static Task Carts()
    {
        var character=new LocalCharacter(1,0,"CART",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,500){Mileage=new(1500,19990,3)};
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Cera=500,Mileage=account.Mileage};
        var catalog=new CartCatalog();var line=new LocalCashBuySelection(820301,0,255,255){MileagePage=true};var now=DateTimeOffset.UtcNow;
        var plan=LocalCashCartRules.Plan(account,before,[line,line],now,catalog,catalog,null);
        Check.Equal(new LocalMileageWallet(700,19990,3),plan.Assets.Mileage);Check.Equal(500L,plan.Assets.Cera);
        Check.Equal(2u,plan.Assets.CashPurchases[LocalMileagePurchaseRules.Counter(820301)].Count);
        Check.Equal(2L,LocalItemRules.All(plan.Assets).Sum(item=>(long)item.Count));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[line,line,line],now,catalog,catalog,null));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[line with {MileagePage=false}],now,catalog,catalog,null));
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[line,new(820303,0,255,255)],now,catalog,catalog,null));
        var full=LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(catalog.Get(820302)!,56000,now)],new(),preferQuickSlots:false);
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,full,[line],now,catalog,catalog,null));
        var cera=LocalCashCartRules.Plan(account,before,[new(820303,0,255,255)],now,catalog,catalog,null);
        Check.Equal(400L,cera.Assets.Cera);Check.Equal(new LocalMileageWallet(1531,20021,3),cera.Assets.Mileage);
        var pair=LocalCashCartRules.Plan(account,before,[new(820303,0,255,255),new(820303,0,255,255)],now,catalog,catalog,null);
        Check.Equal(300L,pair.Assets.Cera);Check.Equal(new LocalMileageWallet(1562,20052,3),pair.Assets.Mileage);
        var overflow=before with {Mileage=new(int.MaxValue-31,20000,3)};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account with {Mileage=overflow.Mileage},overflow,
            [new(820303,0,255,255),new(820303,0,255,255)],now,catalog,catalog,null));
        Check.Equal(500L,overflow.Cera);Check.Equal(new LocalMileageWallet(int.MaxValue-31,20000,3),overflow.Mileage);
        catalog.UnsupportedDaily=true;Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[new(820303,0,255,255)],now,catalog,catalog,null));
        return Task.CompletedTask;
    }
    private static Task ExpansionMileage()
    {
        var character=new LocalCharacter(1,0,"EXPAND",0,110,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64));
        character=character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with {AvatarExpansion=360}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,2000){Mileage=new(0,20000,3)};
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Cera=2000,Mileage=account.Mileage};
        var catalog=new CartCatalog();
        var order=new LocalPremiumPurchase([new(106473,0,255,255)],DateTimeOffset.UtcNow);
        var plan=LocalCashCartRules.Plan(account,before,order.Lines,order.PurchasedAt,catalog,catalog,null);
        Check.Equal((ushort)368,plan.Character.Gameplay.SpecialAssets.AvatarExpansion);
        Check.Equal(20L,plan.Assets.Cera);
        Check.Equal(new LocalMileageWallet(20,20020,3),plan.Assets.Mileage);
        LocalPremiumRules.ValidatePlan(account,before,plan.Character,plan.Assets,order,catalog);
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.ValidatePlan(account,before,plan.Character,
            plan.Assets with {Mileage=before.Mileage},order,catalog));
        return Task.CompletedTask;
    }
    private static Task ShopResources()
    {
        const string shop="[item]\n1000258 820302 1 0 3000 0 `` 101 0\n1000257 820302 1 0 0 0 `` 2 0\n[/item]\n[item second]\n1000263 820302 1 0 0 0 `` 2 0\n[/item second]\n[purchasing limit]\n1000258 1 0 0 0 0\n[/purchasing limit]\n[buy restrict item]\n302 1000257 101 1 1 303 1000263 1 1 1\n[/buy restrict item]\n[limit mileage by cash]\n20000\n[/limit mileage by cash]\n";
        var definition=LocalMileageShopCatalog.Parse(shop,id=>new CartCatalog().Get(id)!);
        Check.Equal(20000u,definition.PurchaseSourceLimit);Check.Equal(3,definition.Offers.Length);
        var paid=definition.Offers.Single(offer=>offer.Commodity==1000258);Check.Equal(3000u,paid.MileagePrice);Check.True(paid.MileageOnly);
        Check.Equal(LocalCashPurchasePeriod.Lifetime,paid.AccountPeriod);Check.Equal(1u,paid.AccountLimit);
        Check.Equal(LocalCashPurchasePeriod.Daily,definition.Offers.Single(offer=>offer.Commodity==1000263).AccountPeriod);
        foreach(string invalid in new[]{shop.Replace("1 0 3000 0","1 1 3000 0"),shop.Replace("1 0 3000 0","1 0 3000 1"),
            shop.Replace("1000258 1 0 0 0 0","1000258 1 1 0 0 0"),shop.Replace("1000258 1 0 0 0 0","1000258 2 0 0 0 0"),
            shop.Replace("303 1000263 1 1 1","303 1000263 1 1 0"),shop+"[unknown payment rule]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalMileageShopCatalog.Parse(invalid,id=>new CartCatalog().Get(id)!));
        return Task.CompletedTask;
    }
    private static Task AwardResources()
    {
        const string shop="[package]\n105867 490708020 0 0 39900 `` 2 0 -1 -1 255\n[/package]\n[item]\n100100 820302 1 0 0 50 `` 0 0\n[/item]\n[mileage rate by category]\n`package` 3 `item` 1\n[/mileage rate by category]\n[specific product mileage]\n100100 7\n[/specific product mileage]\n";
        var policy=LocalMileagePurchasePolicy.Parse(shop);Check.Equal(1197u,policy.Award(105867,39900));
        Check.Equal(7u,policy.Award(100100,50));Check.Equal(0u,policy.Award(999,50));
        Check.Throws<InvalidDataException>(()=>LocalMileagePurchasePolicy.Parse(shop.Replace("`package` 3","`package` 101")));
        Check.Throws<InvalidDataException>(()=>LocalMileagePurchasePolicy.Parse(shop.Replace("100100 7","100100 7 100100 8")));
        return Task.CompletedTask;
    }
}

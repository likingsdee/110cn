using MySqlConnector;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const string DisjointGiftFlag="[set disjoint instance type]\n";
    private const string BanTransportGiftFlag="[set ban transport stone]\n";
    private const string RestrictionSelectionSource="[stackable type]\n`[booster selection]` 0\n[booster selection num]\n1\n[booster select category]\n0 0\n[equipment]\n20 1\n[/equipment]\n[/booster select category]\n";
    internal static IEnumerable<(string,Func<Task>)> GiftRestrictionCases()
    {
        yield return("Gift instance restrictions exact markers equipment-only grants JSON and random preflight",GiftRestrictionRules);
    }
    internal static IEnumerable<(string,Func<Task>)> GiftRestrictionMySqlCases()
    {
        yield return("Gift instance restrictions SQLite rollback reconnect and disassembly rejection",GiftRestrictionStorage);
    }
    private static LocalGiftBoxDefinition RestrictionDefinition(string text)=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text,
        (id,count,why)=>new(id,count,id==20?UpgradeEquipment:GiftTemplate(id),why));

    private static Task GiftRestrictionRules()
    {
        var (account,before)=GiftState();
        string[] sources=[RestrictionSelectionSource,
            "[stackable type]\n`[usable cera package]` 0\n[package data]\n20 1\n[/package data]\n",
            "[stackable type]\n`[booster]` 0\n[booster info]\n[equipment]\n1 20 100 1\n[/equipment]\n[/booster info]\n"];
        foreach(string source in sources)
        {
            var definition=RestrictionDefinition(source+DisjointGiftFlag+BanTransportGiftFlag);
            Check.True(definition.SetDisjointInstanceType && definition.SetBanTransportStone);
            var choices=definition.SelectionCount<0?ImmutableArray<LocalGiftBoxSelection>.Empty:[new(20,0)];
            var plan=LocalGiftBoxRules.Plan(account,before,65,choices,definition,GiftNow,random:_=>0);
            var reward=LocalItemRules.All(plan.Assets).Single();
            Check.True(reward.Attributes.DisjointRestricted && reward.Attributes.BanTransportStone);
            Check.True(LocalItemRules.SupportedNew(reward));
            LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            Check.True(reward.Raw119.All(b=>b==0));
            Check.True(!LocalItemRules.Same(reward,reward with {Attributes=reward.Attributes with {DisjointRestricted=false}}));
            Check.True(!LocalItemRules.Same(reward,reward with {Attributes=reward.Attributes with {BanTransportStone=false}}));
            Check.Equal(reward.Attributes,JsonSerializer.Deserialize<LocalItemAttributes>(JsonSerializer.Serialize(reward.Attributes))!);
            foreach(string flag in new[]{DisjointGiftFlag,BanTransportGiftFlag})
                foreach(string malformed in new[]{flag+flag,flag+"0\n",flag+"1\n"})
                    Check.Throws<InvalidDataException>(()=>RestrictionDefinition(source+malformed));
        }
        var selected=RestrictionDefinition(RestrictionSelectionSource+DisjointGiftFlag+BanTransportGiftFlag);
        foreach(var bad in new LocalGiftBoxReward[]{new(GiftStackId,1,GiftTemplate(GiftStackId)),
            new(20,1,UpgradeEquipment with {ResourceHash=""}),new(0,1,null){Wallet=new(Gold:1)},new(20,1,UpgradeEquipment,"Unavailable reward")})
        {
            var invalid=selected with {Categories=[new([bad],[])]};
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(bad.TemplateId,0)],invalid,GiftNow));
        }
        var mixedRandom=selected with {SelectionCount=-1,RandomUse=true,Categories=[],RandomPools=[new(1,
            [new(100,new(20,1,UpgradeEquipment)),new(1,new(GiftStackId,1,GiftTemplate(GiftStackId)))])]};
        int draws=0;
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[],mixedRandom,GiftNow,random:_=>{draws++;return 0;}));
        Check.Equal(0,draws);
        foreach(string flag in new[]{DisjointGiftFlag,BanTransportGiftFlag})
            Check.Throws<InvalidDataException>(()=>BoxDefinition(BoxText()+flag));
        var stack=GiftRow(GiftTemplate(GiftStackId),65);
        Check.True(!LocalItemRules.OrdinaryNew(stack with {Attributes=stack.Attributes with {DisjointRestricted=true}}));
        Check.True(!LocalItemRules.OrdinaryNew(stack with {Attributes=stack.Attributes with {BanTransportStone=true}}));
        string oldJson=JsonSerializer.Serialize(new LocalItemAttributes(1,45));
        Check.True(!oldJson.Contains(nameof(LocalItemAttributes.DisjointRestricted),StringComparison.Ordinal));
        Check.True(!oldJson.Contains(nameof(LocalItemAttributes.BanTransportStone),StringComparison.Ordinal));
        var legacy=JsonSerializer.Deserialize<LocalItemAttributes>(oldJson)!;
        Check.True(!legacy.DisjointRestricted && !legacy.BanTransportStone);
        return Task.CompletedTask;
    }

    private sealed class RestrictionCatalog(LocalGiftBoxDefinition definition) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog inner=CommerceTests.FixtureCatalog(equipment:true);
        public LocalGiftBoxDefinition? FindGiftBox(uint id)=>id==definition.Template.TemplateId?definition:inner.FindGiftBox(id);
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==900001?new(id,GiftBoxId,1,7):inner.ResolveCash(c,id);
        public LocalCashPackageOffer ResolvePackage(uint id)=>inner.ResolvePackage(id);
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>inner.ResolveNpc(c,npc,shop,id);
        public uint SalePrice(uint id)=>inner.SalePrice(id);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>inner.DisassemblyRewards(id,random);
        public void RequireNpc(LocalCharacter c,uint npc)=>inner.RequireNpc(c,npc);
    }
    private static async Task GiftRestrictionStorage()
    {
        foreach(bool disjoint in new[]{true,false})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
            var definition=RestrictionDefinition(RestrictionSelectionSource+BanTransportGiftFlag+(disjoint?DisjointGiftFlag:""));
            var catalog=new RestrictionCatalog(definition);var store=(await path.OpenStoreAsync());
            GameSession CreateOwner(MySqlStateStore database)=>new(8,new LocalCommerceExecutor(database,catalog,new UpgradeTemplates(),
                new LocalEntryExecutor(database,new Characters()),clock:()=>GiftNow));
            LocalItemAsset awarded;
            await using(var owner=CreateOwner(store))
            {
                await Enter(owner);
                var bought=await Run(owner,new LocalCashBuyCommand(940,900001));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
                var before=bought.Assets!;var source=before.Items.Single();
                var request=new LocalCashPackageOpenCommand(941,source.Slot){RequestOpcode=160,Selections=[new(20,0)]};
                string original=CashCartFacts(path);
                Sql(path,"CREATE TRIGGER reject_restricted_gift BEFORE INSERT ON local_weapon_assets FOR EACH ROW BEGIN IF NEW.template_id=20 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='restriction rollback'; END IF; END");
                Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,request)).Result);
                Check.Equal(original,CashCartFacts(path));
                Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
                Sql(path,"DROP TRIGGER reject_restricted_gift");
                var opened=await Run(owner,request);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
                awarded=LocalItemRules.All(opened.Assets!).Single();
                Check.Equal(disjoint,awarded.Attributes.DisjointRestricted);Check.True(awarded.Attributes.BanTransportStone);
                Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,request)).Result);
                Check.True(LocalItemRules.Same(awarded,LocalItemRules.All(await store.ReadAssetsAsync(Account(owner),default)).Single()));
                await owner.SubmitAsync(new LocalExitCommand(0));
            }
            var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);
            await using var reconnect=CreateOwner(reopened);await Enter(reconnect);
            var restored=await reopened.ReadAssetsAsync(Account(reconnect),default);
            Check.True(LocalItemRules.Same(awarded,LocalItemRules.All(restored).Single()));
            string committed=CashCartFacts(path);
            var result=await Run(reconnect,new LocalDisassembleCommand(942,0,ushort.MaxValue,1,[awarded.Slot]));
            Check.Equal(disjoint?LocalCommerceStatus.Rejected:LocalCommerceStatus.Disassembled,result.Result);
            if(disjoint)
            {
                Check.Equal("Acquired equipment forbids disassembly",result.Reason!);
                Check.Equal(committed,CashCartFacts(path));
                Check.True(LocalItemRules.SameAssets(restored,await reopened.ReadAssetsAsync(Account(reconnect),default)));
            }
        }
    }
}

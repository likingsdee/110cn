using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashOwlPurchaseTests
{
    internal const uint Sku=101307,Source=51,OtherSource=2660234,Restriction=34;
    internal const string Row="101307 51 1 0 0 3800 `one` 0 0",Policy="34 101307 0 1 0";
    internal const string Definition="[name]\n`Synthetic unlimited owl`\n[explain]\n`Intact source; later use is separate.`\n[grade]\n1\n[attach type]\n`[trade]`\n[rarity]\n2\n"
        +"[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[icon]\n`Item/test.img` 5\n[field image]\n`Item/test.img` 22\n"
        +"[stackable type]\n`[unlimited waste]` 0\n[cool time]\n3000\n[cooltime group]\n70\n[move wav]\n`FOOD_TOUCH`\n"
        +"[item category]\n[/item category]\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private static readonly DateTimeOffset Now=new(2026,10,17,12,0,0,TimeSpan.FromHours(8));
    internal static LocalItemTemplate Template(uint id=Source)=>LocalPvfGiftItemTemplates.Parse(id,false,Definition,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Definition))));
    internal sealed class Items:ILocalItemTemplates
    {
        private readonly CommerceIntegrationTests.Items _other=new();
        public LocalItemTemplate? Get(uint id)=>id is Source or OtherSource?Template(id):_other.Get(id);
    }
    internal static LocalCommerceCatalog Catalog(string row=Row,string policy=Policy,string extra="",string coupon="",string bonus="",string? definition=null)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="[item etc]\n"+row+"\n[/item etc]\n[buy restrict item]\n"+policy+"\n[/buy restrict item]\n"+extra;
            texts["etc/chn_coupon.etc"]=coupon;texts["etc/chn_cerashop_multibonus.etc"]=bonus;
            texts["stackable/owl-test.stk"]=definition??Definition;((Dictionary<long,string>)indices["stackable"])[Source]="stackable/owl-test.stk";
        });
    private static ImmutableArray<LocalCashOffer> Offers(string row=Row,string policy=Policy,string extra="",string coupon="",string bonus="",string? definition=null,IReadOnlySet<uint>? existing=null)
    {
        var texts=new Dictionary<string,string>
        {
            ["etc/(r)cerashop.etc"]="[item etc]\n"+row+"\n[/item etc]\n[buy restrict item]\n"+policy+"\n[/buy restrict item]\n"+extra,
            ["etc/chn_coupon.etc"]=coupon,["etc/chn_cerashop_multibonus.etc"]=bonus,["stackable/owl-test.stk"]=definition??Definition
        };
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{Source,"stackable/owl-test.stk"}},["equipment"]=new Dictionary<long,string>()
        });
        var gifts=new LocalPvfGiftBoxCatalog(resources);var offers=LocalPvfCashOwlCatalog.Prepare(resources,gifts,existing??new HashSet<uint>());
        if(!offers.IsEmpty)Check.True(LocalItemRules.SameBoxSourceTemplate(Template(),gifts.Templates[Source]));
        return offers;
    }
    internal static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Owl MySQL permanent purchase cart rollback replay two-character independence and deleted-source cold load",CommerceIntegrationTests.CashOwlStorage);
        yield return("Owl MySQL rejects either owned-family source in bag or personal cargo and permits account-cargo holdings",CommerceIntegrationTests.CashOwlOwnedStorage);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Owl cash exact native source price lifetime restriction and complete resource policy reject mutations",Resources);
        yield return("Cash owned-item qualification matches template identity only in bag and personal cargo",Owned);
        yield return("Lifetime character cash counts and complete851 survive calendar changes and selected-character projection",Limits);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual unlimited owl cash101307 prepares intact source and native permanent character qualification",Actual);}

    private static Task Resources()
    {
        var offer=Offers().Single();Check.Equal(Sku,offer.Commodity);Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(3800u,offer.Cera);
        Check.Equal(Restriction,offer.CharacterRestriction);Check.Equal(1u,offer.CharacterDailyLimit);Check.Equal(LocalCashPurchasePeriod.Lifetime,offer.CharacterPeriod);
        Check.Equal(0u,offer.AccountRestriction);Check.True(offer.OwnedItemExclusions.SequenceEqual(new uint[]{Source,OtherSource}));
        Check.True(Offers(existing:new HashSet<uint>{Sku}).IsEmpty);
        foreach(string row in new[]{"101308 51 1 0 0 3800 `x` 0 0","101307 2660234 1 0 0 3800 `x` 0 0","101307 51 2 0 0 3800 `x` 0 0",
            "101307 51 1 1 0 3800 `x` 0 0","101307 51 1 0 1 3800 `x` 0 0","101307 51 1 0 0 3799 `x` 0 0",
            "101307 51 1 0 0 0 `x` 0 0","101307 51 1 0 0 3800 `x` 1 0","101307 51 1 0 0 3800 `x` 0 1"})Check.True(Offers(row:row).IsEmpty);
        foreach(string policy in new[]{"","35 101307 0 1 0","34 101307 1 1 0","34 101307 101 1 0","34 101307 0 2 0","34 101307 0 1 1",
            Policy+"\n35 101307 0 1 0",Policy+"\n34 101308 0 1 0"})Check.True(Offers(policy:policy).IsEmpty);
        foreach(string extra in new[]{"[buy only cera point]\n51\n[/buy only cera point]\n","[discount list]\n101307 4000\n[/discount list]\n",
            "[not stackable buy]\n51\n[/not stackable buy]\n","[specific product mileage]\n101307 1\n[/specific product mileage]\n",
            "[return user buy restrict code]\n101307 1\n[/return user buy restrict code]\n"})Check.True(Offers(extra:extra).IsEmpty);
        Check.True(Offers(coupon:"[coupon]\n26 101308 101307\n").IsEmpty);Check.True(Offers(bonus:"101307 10 1").IsEmpty);
        foreach(string definition in new[]{Definition+"[action type]\n`[unknown]` 121\n",Definition+"[usable period]\n1\n",
            Definition+"[daily delete item]\n1\n",Definition+"[unknown acquisition flag]\n1\n",Definition+"[cool time]\n3000\n",
            Definition.Replace("`[unlimited waste]` 0","`[unlimited waste]` 1",StringComparison.Ordinal),
            Definition.Replace("[rarity]\n2","[rarity]\n3",StringComparison.Ordinal),Definition.Replace("[/impossible contents]\n","",StringComparison.Ordinal)})
            Check.True(Offers(definition:definition).IsEmpty);
        Check.Throws<InvalidDataException>(()=>Offers(row:Row+"\n"+Row));Check.Throws<InvalidDataException>(()=>Offers(row:Row+" truncated"));
        Check.Throws<InvalidDataException>(()=>Offers(policy:"34 101307 0 1"));
        var catalog=Catalog();var resolved=catalog.ResolveCash(Character,Sku);
        Check.Equal(offer.TemplateId,resolved.TemplateId);Check.Equal(offer.Cera,resolved.Cera);Check.Equal(offer.CharacterPeriod,resolved.CharacterPeriod);
        Check.True(offer.OwnedItemExclusions.SequenceEqual(resolved.OwnedItemExclusions));
        Check.Equal(1u,catalog.CharacterCashPurchaseLimits[Restriction]);Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Lifetime),catalog.CharacterCashPurchasePolicies[Restriction]);
        return Task.CompletedTask;
    }
    private static Task Owned()
    {
        var offer=Offers().Single();var assets=new LocalAssetsSnapshot(Guid.Empty,0,1,0,[]);
        LocalCashOwnedItems.RequirePurchase(assets,offer);
        foreach(uint id in new[]{Source,OtherSource})foreach(byte location in new byte[]{0,2,12,3,44})
        {
            var row=new LocalItemAsset(Guid.NewGuid(),Template(id),1,location,65,new(0,0),new byte[119].ToImmutableArray(),[]);
            var before=assets with {Items=[row]};
            if(location is 0 or 2)
            {
                Check.Throws<InvalidDataException>(()=>LocalCashOwnedItems.RequirePurchase(before,offer));
                // Direct rule vector: native lookup does not inspect quantity or expiry either.
                Check.Throws<InvalidDataException>(()=>LocalCashOwnedItems.RequirePurchase(before with {Items=[row with {Count=0,Attributes=row.Attributes with {ExpiresAt=1}}]},offer));
            }
            else LocalCashOwnedItems.RequirePurchase(before,offer);
        }
        foreach(var group in new[]{default(ImmutableArray<uint>),ImmutableArray.Create(0u),ImmutableArray.Create(uint.MaxValue),ImmutableArray.Create(51u,51u),Enumerable.Range(1,256).Select(i=>(uint)i).ToImmutableArray()})
            Check.Throws<InvalidDataException>(()=>LocalCashOwnedItems.RequirePurchase(assets,offer with {OwnedItemExclusions=group}));
        LocalCashOwnedItems.RequirePurchase(assets,offer with {OwnedItemExclusions=[]});return Task.CompletedTask;
    }
    internal static Dictionary<uint,(uint Reset,uint Remaining)> Read851(byte[] body)
    {
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(body);Check.Equal(4+checked((int)count)*12,body.Length);
        var rows=new Dictionary<uint,(uint,uint)>();for(int i=0;i<count;i++)
        {
            int at=4+i*12;Check.True(rows.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)),
                (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)))));
        }
        return rows;
    }
    private static Task Limits()
    {
        var accounts=new Dictionary<uint,uint>{{810,1},{811,1}};
        var policies=new Dictionary<uint,LocalCashPurchasePolicy>{{810,new(1,LocalCashPurchasePeriod.Weekly)},{811,new(1,LocalCashPurchasePeriod.Monthly)}};
        var characters=new Dictionary<uint,uint>{{Restriction,1},{812,1}};
        var characterPolicies=new Dictionary<uint,LocalCashPurchasePolicy>{{Restriction,new(1,LocalCashPurchasePeriod.Lifetime)},{812,new(1,LocalCashPurchasePeriod.Daily)}};
        var assets=new LocalAssetsSnapshot(Guid.Empty,0,1,0,[]){CashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty.Add(810,new(LocalCashPurchaseLimits.WeekStart(Now),1))};
        var first=Character with {Gameplay=Character.Gameplay with {CharacterCashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty
            .Add(Restriction,new(1,1)).Add(812,new(LocalCashPurchaseLimits.DayStart(Now),1)).Add(999,new(1,1))}};
        byte[] Project(LocalCharacter character,DateTimeOffset now)=>LocalCommerceModule.CashLimitsPacket(assets,accounts,now,character,characters,policies,characterPolicies);
        var rows=Read851(Project(first,Now));Check.Equal(4,rows.Count);Check.Equal((0x7FFF53F0u,0u),rows[Restriction]);
        Check.Equal(0u,rows[810].Remaining);Check.Equal(1u,rows[811].Remaining);Check.Equal(0u,rows[812].Remaining);Check.True(!rows.ContainsKey(999));
        var second=first with {Id=2,Gameplay=first.Gameplay with {CharacterCashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty}};
        Check.Equal((0x7FFF53F0u,1u),Read851(Project(second,Now))[Restriction]);
        foreach(var now in new[]{Now.AddDays(1),Now.AddDays(7),Now.AddMonths(1),Now.AddYears(1)})
        {
            Check.Equal((0x7FFF53F0u,0u),Read851(Project(first,now))[Restriction]);
            Check.Equal(1u,Read851(Project(first,now))[812].Remaining);
            var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Lifetime,now,new(1,1));
            Check.Equal(1L,window.Start);Check.Equal(0x7FFF53F0L,window.Reset);Check.Equal(1u,window.Used);Check.True(!window.Future);
        }
        Check.Equal(1u,first.Gameplay.CharacterCashPurchases[Restriction].Count);return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();var items=new LocalPvfItemTemplates(provider);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        var offer=catalog.ResolveCash(Character,Sku);Check.Equal(Source,offer.TemplateId);Check.Equal(3800u,offer.Cera);Check.Equal(1u,offer.Count);
        Check.Equal(Restriction,offer.CharacterRestriction);Check.Equal(1u,offer.CharacterDailyLimit);Check.Equal(LocalCashPurchasePeriod.Lifetime,offer.CharacterPeriod);
        Check.True(offer.OwnedItemExclusions.SequenceEqual(new uint[]{Source,OtherSource}));
        Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Lifetime),catalog.CharacterCashPurchasePolicies[Restriction]);
        var resources=new CommerceResourceTexts(provider);foreach(uint id in new[]{Source,OtherSource})
        {
            string path=resources.Resolve("stackable",id);var source=LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(path),resources.Hash(path));
            if(id==Source)Check.True(LocalItemRules.SameBoxSourceTemplate(source,items.Get(id)!));
            Check.Equal(uint.MaxValue,source.StackLimit);Check.True(source.PvfGiftItem&&!source.CashPackage);
            Check.True(source.ResourceExpiration is null&&source.RelativeLifetimeSeconds==0&&!source.DailyDeletion&&source.WeeklyDeletionDay is null);
            var grant=LocalGiftBoxRules.Grant(source,1,Now);Check.True(grant.Raw119.Length==119&&grant.Detail.IsDefaultOrEmpty&&grant.Attributes.ExpiresAt is null);
        }
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    private static string OwlFacts(CommerceTestDatabase path)
    =>ReadCommerceFacts(path,
        "SELECT cera,asset_revision FROM local_entry_accounts",
        "SELECT id,revision,gameplay_json FROM local_entry_characters ORDER BY id",
        "SELECT instance_id,count,location,slot,raw119 FROM local_item_assets ORDER BY instance_id");
    private static async Task SeedOwl(CommerceTestDatabase path,uint owned=0,byte location=0)
    {
        await Seed(path);var store=(await path.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(account,"OWLALT",new Characters().Get(0)!,1,default)){create.Commit();account=create.Proposed;}
        var first=account.Characters.OrderBy(c=>c.Id).First();
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=first,Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        ImmutableArray<LocalAssetGrant> grants=owned==0?[]:[LocalGiftBoxRules.Grant(CashOwlPurchaseTests.Template(owned),1,DateTimeOffset.UtcNow)];
        var next=LocalAssetMutations.PlanChange(account,before,[],grants,new(Cera:100000-before.Cera));
        using(var change=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default)){change.Commit();account=change.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        // Test-owned database only; place the seeded source before any gameplay owner connects.
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
        if(owned!=0&&location!=0)
        {
            if(location==12)
            {
                Sql(path,"UPDATE local_entry_accounts SET cargo_capacity=24,asset_revision=asset_revision+1");
                Sql(path,"UPDATE local_item_assets SET character_id=NULL,location=12,slot=0");
            }
            else Sql(path,$"UPDATE local_item_assets SET location={location},slot=0");
        }
    }
    internal static async Task CashOwlStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await SeedOwl(path);
        var catalog=CashOwlPurchaseTests.Catalog();var items=new CashOwlPurchaseTests.Items();var store=(await path.OpenStoreAsync());
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));Guid firstUid;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);string original=OwlFacts(path);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3400,[CashOwlPurchaseTests.Sku,CashOwlPurchaseTests.Sku]))).Result);Check.Equal(original,OwlFacts(path));
            Sql(path,"CREATE TRIGGER reject_owl_grant BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='owl rollback'");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,new LocalCashBuyCommand(3401,CashOwlPurchaseTests.Sku))).Result);Check.Equal(original,OwlFacts(path));
            Sql(path,"DROP TRIGGER reject_owl_grant");var command=new LocalCashBuyCommand(3402,CashOwlPurchaseTests.Sku);var bought=await Run(owner,command);
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(96200L,bought.Assets!.Cera);
            var source=LocalItemRules.All(bought.Assets).Single();firstUid=source.InstanceId;Check.True(firstUid!=Guid.Empty);
            Check.Equal(CashOwlPurchaseTests.Source,source.Template.TemplateId);Check.True(source.Raw119.Length==119&&source.Detail.IsDefaultOrEmpty&&source.Attributes.ExpiresAt is null);
            Check.Equal(new LocalCashPurchaseCount(1,1),bought.Account.Selected!.Gameplay.CharacterCashPurchases[CashOwlPurchaseTests.Restriction]);
            Check.True(!bought.Assets.CashPurchases.ContainsKey(CashOwlPurchaseTests.Restriction));string paid=OwlFacts(path);
            now=now.AddDays(1);Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);Check.Equal(paid,OwlFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3403,CashOwlPurchaseTests.Sku))).Result);Check.Equal(paid,OwlFacts(path));
            await owner.SubmitAsync(new LocalReturnCommand());await OwlSelect(owner,1);
            Check.True(!Account(owner).Selected!.Gameplay.CharacterCashPurchases.ContainsKey(CashOwlPurchaseTests.Restriction));
            var alternate=await Run(owner,new LocalCashBuyCommand(3404,CashOwlPurchaseTests.Sku));Check.Equal(LocalCommerceStatus.CashBought,alternate.Result);Check.Equal(92400L,alternate.Assets!.Cera);
            Check.Equal(new LocalCashPurchaseCount(1,1),alternate.Account.Selected!.Gameplay.CharacterCashPurchases[CashOwlPurchaseTests.Restriction]);
            await owner.SubmitAsync(new LocalReturnCommand());await OwlSelect(owner,0);Check.Equal(firstUid,(await store.ReadAssetsAsync(Account(owner),default)).Items.Single().InstanceId);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        // The permanent fact remains after the item is removed from this isolated offline fixture.
        Sql(path,$"DELETE FROM local_item_assets WHERE instance_id='{firstUid:N}'");
        var coldStore=(await path.RestartStoreAsync());await coldStore.InitializeLocalEntryAsync(default);
        await using var cold=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,items,new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now));await Enter(cold);
        Check.True((await coldStore.ReadAssetsAsync(Account(cold),default)).Items.IsEmpty);
        foreach(var later in new[]{now,now.AddDays(7),now.AddMonths(1),now.AddYears(1)})
        {
            now=later;string before=OwlFacts(path);Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(3410,CashOwlPurchaseTests.Sku))).Result);Check.Equal(before,OwlFacts(path));
            Check.Equal(new LocalCashPurchaseCount(1,1),Account(cold).Selected!.Gameplay.CharacterCashPurchases[CashOwlPurchaseTests.Restriction]);
        }
    }
    private static async Task OwlSelect(GameSession owner,ushort index)
    {await owner.SubmitAsync(new LocalSelectCommand(index));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}
    internal static async Task CashOwlOwnedStorage()
    {
        foreach(uint id in new[]{CashOwlPurchaseTests.Source,CashOwlPurchaseTests.OtherSource})foreach(byte location in new byte[]{0,2,12})
        {
            await using var path=await CommerceTestDatabase.CreateAsync();await SeedOwl(path,id,location);
            var store=(await path.OpenStoreAsync());var catalog=CashOwlPurchaseTests.Catalog();
            await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new CashOwlPurchaseTests.Items(),new LocalEntryExecutor(store,new Characters())));await Enter(owner);
            string before=OwlFacts(path);var bought=await Run(owner,new LocalCashBuyCommand(3420,CashOwlPurchaseTests.Sku));
            if(location is 0 or 2)
            {
                Check.Equal(LocalCommerceStatus.Rejected,bought.Result);Check.Equal(before,OwlFacts(path));
                Check.True(!Account(owner).Selected!.Gameplay.CharacterCashPurchases.ContainsKey(CashOwlPurchaseTests.Restriction));
            }
            else
            {
                Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(96200L,bought.Assets!.Cera);
                Check.True(LocalItemRules.All(bought.Assets).Any(row=>row.Location==12&&row.Template.TemplateId==id));
                Check.Equal(1,LocalItemRules.All(bought.Assets).Count(row=>row.Location==0&&row.Template.TemplateId==CashOwlPurchaseTests.Source));
                Check.Equal(new LocalCashPurchaseCount(1,1),bought.Account.Selected!.Gameplay.CharacterCashPurchases[CashOwlPurchaseTests.Restriction]);
            }
        }
    }
}

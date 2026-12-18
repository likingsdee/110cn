using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FestivalPurchaseBonusIntegrationTests
{
    private const uint Campaign=20211,Regular=820601,Discount=820602,Package=820603,Coupon=820604,Bonus=820605;
    private static readonly uint Counter=LocalFestivalPurchaseBonusRules.Counter(Campaign);
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static readonly long End=Now.AddDays(30).ToUnixTimeSeconds();
    private static readonly string Hash=new('F',64);
    private static readonly LocalFestivalPurchaseBonusDefinition Definition=new(Campaign,[new(2,[new(Bonus,1)])]);
    private static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,
        id==Coupon?100u:1u,0,1,ushort.MaxValue,Hash)
        {PvfGiftItem=true,CashPackage=id==Package,ResourceExpiration=End,RelativeLifetimeSeconds=id==Bonus?86400u:0u};
    private sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id is Package or Coupon or Bonus?Template(id):null;}
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint sku)=>sku switch
        {
            Regular=>new(Regular,Package,1,100){FestivalBonus=Definition},
            Discount=>new(Discount,Package,1,50){FestivalBonus=Definition,OriginalCommodity=Regular,RequiredCouponTemplates=[Template(Coupon)]},
            _=>throw new InvalidDataException("Unknown synthetic annual product")
        };
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? random=null)=>throw new InvalidDataException();
    }
    // Delegate to the real writer; the generic route deliberately throws. This
    // observes the executor's transaction selection without replacing SQL work.
    private sealed class RoutedStore(ILocalAssetsStore inner):ILocalAssetsStore
    {
        public int PremiumCalls {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>inner.ReadAssetsAsync(account,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)
            =>throw new InvalidOperationException("Annual cart used the generic asset writer");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,CancellationToken t)
            =>throw new InvalidOperationException("Annual cart omitted its complete purchase proof");
        public ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,
            LocalAssetsSnapshot n,LocalPremiumPurchase p,ILocalCommerceCatalog catalog,ILocalItemTemplates items,ILocalCashAvatarCatalog? avatars,CancellationToken t)
        {PremiumCalls++;return inner.PreparePremiumCartAsync(a,b,c,n,p,catalog,items,avatars,t);}
    }
    private sealed class Buyer(LocalAccountSnapshot account,LocalAssetsSnapshot assets,ILocalAssetsStore store)
    {
        public LocalAccountSnapshot Account {get;private set;}=account;
        public LocalAssetsSnapshot Assets {get;private set;}=assets;
        public RoutedStore Store {get;}=new(store);
        private LocalCommerceReplay? _replay;
        public async Task<LocalCommerceOutcome> Buy(ushort sequence,params LocalCashBuySelection[] lines)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets);
            if(_replay is not null)states=states.Add(typeof(LocalCommerceReplay),_replay);
            var context=new CommandContext(Account.OwnerGuid,new(true,0,null,states));
            var command=new LocalCashBuyCommand(sequence,lines.Select(line=>line.Commodity).ToImmutableArray()){Selections=lines.ToImmutableArray()};
            var effect=await new LocalCommerceExecutor(Store,new Catalog(),new Items(),new FoundationExecutor(),clock:()=>Now).ExecuteAsync(command,context,default);
            using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalCommerceOutcome)published.Outcome!;
            if(outcome.Apply){Account=outcome.Account;Assets=outcome.Assets!;_replay=outcome.Replay??_replay;}
            return outcome;
        }
    }
    private static LocalCashBuySelection Line(uint sku=Regular,ushort slot=0)=>new(sku,0,255,255)
        {CouponTemplate=sku==Discount?Coupon:0,CouponSlot=slot};
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Annual festival MySQL pure cart commits shared coupon thresholds rolls back each SQL stage replays and restores cross-character facts",AtomicCart);
        yield return("Annual festival MySQL lifetime counter crosses255 and survives a new owner and cold store",WideCounter);
    }
    private static async Task Fund(QuestCinematicTests.Fixture fixture)
    {
        // This local-account fixture starts with zero CERA. Set only its
        // synthetic wallet before the transaction under test, then cold-read it.
        await fixture.ExecuteMySqlAsync("UPDATE local_entry_accounts SET cera=1000 WHERE account='local'");
        fixture.Account=await fixture.EntryStore.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);Check.Equal(1000L,fixture.Assets.Cera);
    }
    private static async Task SeedCoupon(QuestCinematicTests.Fixture fixture)
    {
        var next=LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],[LocalGiftBoxRules.Grant(Template(Coupon),2,Now)],new(),preferQuickSlots:false);
        using var write=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default);
        write.Commit();fixture.Account=write.ProposedAccount;fixture.Assets=write.ProposedAssets;
        Check.Equal((ushort)65,LocalItemRules.All(fixture.Assets).Single(row=>row.Template.TemplateId==Coupon).Slot);
    }
    private static uint Quantity(LocalAssetsSnapshot assets,uint id)=>checked((uint)LocalItemRules.All(assets).Where(row=>row.Template.TemplateId==id).Sum(row=>(long)row.Count));
    private static void Facts(LocalAssetsSnapshot assets,long cera,uint coupons,uint packages,uint bonus,uint purchases)
    {
        Check.Equal(cera,assets.Cera);Check.Equal(coupons,Quantity(assets,Coupon));Check.Equal(packages,Quantity(assets,Package));Check.Equal(bonus,Quantity(assets,Bonus));
        Check.Equal(new LocalCashPurchaseCount(1,purchases),assets.CashPurchases[Counter]);
        foreach(var row in LocalItemRules.All(assets).Where(row=>row.Template.TemplateId is Package or Bonus))
        {
            Check.True(row.InstanceId!=Guid.Empty);Check.True(LocalItemRules.OrdinaryNew(row));Check.Equal(119,row.Raw119.Length);Check.True(row.Detail.IsEmpty);
            Check.True(LocalItemRules.SameBoxSourceTemplate(Template(row.Template.TemplateId),row.Template));
            Check.Equal(row.Attributes.ExpiresAt!.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan()[56..]));
            Check.Equal(row.Template.TemplateId==Bonus?Now.AddDays(1).ToUnixTimeSeconds():End,row.Attributes.ExpiresAt.Value);
        }
    }
    private static async Task<string> DatabaseFacts(QuestCinematicTests.Fixture fixture)
    {
        await using var connection=await fixture.OpenMySqlAsync();using var transaction=await connection.BeginTransactionAsync();
        var facts=new List<List<object[]>>();
        foreach(string text in new[]{"SELECT cera,asset_revision FROM local_entry_accounts ORDER BY account",
            "SELECT id,revision,gold,coin FROM local_entry_characters ORDER BY id",
            "SELECT character_id,instance_id,location,slot,count,template_json,attributes_json,raw119,detail FROM local_item_assets ORDER BY character_id,location,slot",
            "SELECT restriction_id,period_start,count FROM local_cash_purchases ORDER BY account,restriction_id,period_start"})
        {
            using var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText=text;
            await using var reader=await command.ExecuteReaderAsync();var table=new List<object[]>();
            while(await reader.ReadAsync()){var row=new object[reader.FieldCount];reader.GetValues(row);table.Add(row);}facts.Add(table);
        }
        return JsonSerializer.Serialize(facts);
    }
    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,ushort id)
    {
        if(account.Selected is {} selected&&selected.Id!=id)
        {
            using var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default);
            roster.Commit();account=roster.Proposed;
        }
        using var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(row=>row.Id==id)},false,default);
        write.Commit();return write.Proposed;
    }
    private static async Task<ushort> AddOtherCharacter(QuestCinematicTests.Fixture fixture)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=fixture.Account.Selected!.Gameplay};
        ushort first=fixture.Account.Selected.Id;
        using(var list=await fixture.EntryStore.PrepareSaveAsync(fixture.Account,fixture.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();fixture.Account=list.Proposed;}
        using(var create=await fixture.EntryStore.PrepareCreateAsync(fixture.Account,"FestivalAlt",template,7,default))
        {create.Commit();fixture.Account=create.Proposed;}
        ushort other=fixture.Account.Characters.Single(row=>row.Id!=first).Id;
        fixture.Account=await Select(fixture.EntryStore,fixture.Account,first);fixture.Assets=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);
        return other;
    }
    private static async Task AtomicCart()
    {
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();ushort other=await AddOtherCharacter(fixture);await Fund(fixture);await SeedCoupon(fixture);
        var buyer=new Buyer(fixture.Account,fixture.Assets,fixture.AssetsStore);var before=buyer.Assets;ushort first=buyer.Account.Selected!.Id;
        var originalCoupon=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Coupon);string unchanged=await DatabaseFacts(fixture);
        var lines=new[]{Line(),Line(Discount,originalCoupon.Slot)};
        string[] failures=[
            "BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.cera<>OLD.cera THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='annual wallet rollback'; END IF; END",
            "BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+Bonus+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='annual bonus rollback'; END IF; END",
            "BEFORE INSERT ON local_cash_purchases FOR EACH ROW BEGIN IF NEW.restriction_id="+Counter+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='annual counter rollback'; END IF; END"];
        ushort sequence=6100;
        foreach(string failure in failures)
        {
            await fixture.ExecuteMySqlAsync("CREATE TRIGGER reject_annual "+failure);
            try
            {
                Status(await buyer.Buy(sequence++,lines),LocalCommerceStatus.PersistenceFailure);
                Check.Equal(unchanged,await DatabaseFacts(fixture));
                Check.True(LocalItemRules.SameAssets(before,await fixture.AssetsStore.ReadAssetsAsync(buyer.Account,default)));
            }
            finally{await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_annual");}
        }
        Check.Equal(3,buyer.Store.PremiumCalls);
        var bought=await buyer.Buy(6110,lines);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(4,buyer.Store.PremiumCalls);
        Facts(buyer.Assets,before.Cera-150,1,2,1,2);Check.Equal(before.Premium,buyer.Assets.Premium);
        Check.Equal(before.AccountRevision+1,buyer.Assets.AccountRevision);Check.Equal(before.Revision+1,buyer.Assets.Revision);
        var coupon=LocalItemRules.All(buyer.Assets).Single(row=>row.Template.TemplateId==Coupon);Check.Equal(originalCoupon.InstanceId,coupon.InstanceId);Check.Equal(originalCoupon.Attributes.ExpiresAt,coupon.Attributes.ExpiresAt);
        var committed=LocalItemRules.All(buyer.Assets);string committedFacts=await DatabaseFacts(fixture);
        Check.Equal(LocalCommerceStatus.Replayed,(await buyer.Buy(6110,lines)).Result);Check.Equal(4,buyer.Store.PremiumCalls);Check.Equal(committedFacts,await DatabaseFacts(fixture));
        var oldAccount=buyer.Account;await fixture.EntryStore.ReleaseOwnerAsync(oldAccount.OwnerGuid,default);
        var cold=await fixture.ColdMySqlStoreAsync();LocalAccountSnapshot account;
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(cold,account,first);var restored=await cold.ReadAssetsAsync(account,default);
        Facts(restored,before.Cera-150,1,2,1,2);SameRows(committed,LocalItemRules.All(restored));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await fixture.AssetsStore.ReadAssetsAsync(oldAccount,default);});
        account=await Select(cold,account,other);var alternate=await cold.ReadAssetsAsync(account,default);
        Check.Equal(new LocalCashPurchaseCount(1,2),alternate.CashPurchases[Counter]);Check.Equal(0u,Quantity(alternate,Bonus));
        var alternateBuyer=new Buyer(account,alternate,cold);Check.Equal(LocalCommerceStatus.CashBought,(await alternateBuyer.Buy(6111,Line())).Result);
        Check.Equal(1,alternateBuyer.Store.PremiumCalls);Check.Equal(new LocalCashPurchaseCount(1,3),alternateBuyer.Assets.CashPurchases[Counter]);
        account=await Select(cold,alternateBuyer.Account,first);restored=await cold.ReadAssetsAsync(account,default);
        Facts(restored,before.Cera-250,1,2,1,3);SameRows(committed,LocalItemRules.All(restored));
        await cold.ReleaseOwnerAsync(account.OwnerGuid,default);
    }
    private static void Status(LocalCommerceOutcome outcome,LocalCommerceStatus expected)
        =>Check.True(outcome.Result==expected,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
    private static void SameRows(ImmutableArray<LocalItemAsset> expected,ImmutableArray<LocalItemAsset> actual)
    {
        Check.Equal(expected.Length,actual.Length);
        foreach(var row in expected)Check.True(actual.Any(candidate=>LocalItemRules.Same(row,candidate)));
    }
    private static async Task WideCounter()
    {
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql();
        await Fund(fixture);
        await fixture.ExecuteMySqlAsync("INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',"+Counter+",1,255)");
        var before=await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default);var buyer=new Buyer(fixture.Account,before,fixture.AssetsStore);
        Status(await buyer.Buy(6120,Line(),Line()),LocalCommerceStatus.CashBought);Check.Equal(1,buyer.Store.PremiumCalls);
        Facts(buyer.Assets,before.Cera-200,0,2,0,257);var committed=LocalItemRules.All(buyer.Assets);
        await fixture.EntryStore.ReleaseOwnerAsync(buyer.Account.OwnerGuid,default);var cold=await fixture.ColdMySqlStoreAsync();LocalAccountSnapshot account;
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(cold,account,buyer.Account.Selected!.Id);var restored=await cold.ReadAssetsAsync(account,default);
        Facts(restored,before.Cera-200,0,2,0,257);SameRows(committed,LocalItemRules.All(restored));await cold.ReleaseOwnerAsync(account.OwnerGuid,default);
    }
}

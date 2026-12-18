using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashFatiguePurchaseTests
{
    internal const uint Sku=700201,OtherSku=700202,Source=820001,OtherSource=820002,Restriction=960,OtherRestriction=961;
    private const string Rows="700201 820001 1 0 0 3 `daily source` 1 0\n700202 820002 1 0 0 4 `other source` 1 0";
    private const string Policies="960 700201 1 1 0\n961 700202 1 1 0";
    internal static string Definition(uint id)=>"[name]\n`Synthetic fatigue purchase`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[attach type]\n`[account]`\n[stackable type]\n`[expert town potion]` 0\n[stack limit]\n1\n[daily delete item]\n1\n"
        +"[action type]\n`[add fatigue]` "+(id==OtherSource?10:30)+"\n[/action type]\n"
        +"[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n[use action packet]\n1\n[cool time]\n1000\n[cooltime maintenance]\n1 1 1\n";
    internal static LocalItemTemplate Template(uint id)
    {
        string text=Definition(id);
        return LocalPvfGiftItemTemplates.Parse(id,false,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
    internal static LocalCommerceCatalog Catalog(string rows=Rows,string policies=Policies,string ceraOnly="820001 820002",
        string suffix="",string bonus="",string? sourceDefinition=null,bool prepare=true)
        =>CommerceTests.FixtureCatalog(cashServices:true,recoveryRows:"99 10 3 0 0 7 `ordinary` 0 0\n"+rows,
            change:(texts,indices)=>
            {
                string script=texts["etc/(r)cerashop.etc"];
                script=script.Replace("[/buy restrict item]",policies+"\n"+CashGiftCatalogTests.Policies+"\n[/buy restrict item]",StringComparison.Ordinal)
                    +"\n[buy only cera]\n"+ceraOnly+"\n[/buy only cera]\n"
                    +"[item event second category]\n"+CashGiftCatalogTests.Rows+"\n[/item event second category]\n"+suffix;
                texts["etc/(r)cerashop.etc"]=script;texts["etc/chn_cerashop_multibonus.etc"]+=bonus;
                foreach(uint id in new[]{Source,OtherSource,CashGiftCatalogTests.Box,CashGiftCatalogTests.OtherBox,CashGiftCatalogTests.Permanent,CashGiftCatalogTests.Timed})
                {
                    string path="stackable/cash-fatigue-test-"+id+".stk";
                    texts[path]=id is Source or OtherSource
                        ?id==Source&&sourceDefinition is not null?sourceDefinition:Definition(id)
                        :CashGiftCatalogTests.Definition(id);
                    ((Dictionary<long,string>)indices["stackable"])[id]=path;
                }
            },prepare:prepare);
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    internal sealed class Items(LocalCommerceCatalog catalog):ILocalItemTemplates
    {
        private readonly CashGiftCatalogTests.Items _existing=new(catalog);
        public LocalItemTemplate? Get(uint id)=>id is Source or OtherSource?Template(id):_existing.Get(id);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cash fatigue MySQL daily limit replay rollback two-character independence rollover and reconnect",CommerceIntegrationTests.CashFatiguePurchaseStorage);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash fatigue purchase class qualifies distinct synthetic SKUs and rejects changed payment policy or source",Resources);
        yield return("Cash851 merges account-week and character-day full catalogs across periods and selected characters",Limits);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual three cash fatigue SKUs acquire complete finite daily sources linked to their use definitions",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);
        Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(3u,offer.Cera);
        Check.Equal(Restriction,offer.CharacterRestriction);Check.Equal(1u,offer.CharacterDailyLimit);
        Check.Equal(0u,offer.AccountRestriction);Check.Equal(0u,offer.AccountLimit);
        Check.Equal(OtherSource,catalog.ResolveCash(Character,OtherSku).TemplateId);
        Check.Equal(1u,catalog.CharacterCashPurchaseLimits[Restriction]);Check.Equal(1u,catalog.CharacterCashPurchaseLimits[OtherRestriction]);
        Check.Equal(1u,catalog.CashPurchaseLimits[310]);Check.Equal(2u,catalog.CashPurchaseLimits[940]);
        Check.True(!catalog.CashPurchaseLimits.ContainsKey(Restriction)&&!catalog.CharacterCashPurchaseLimits.ContainsKey(310));
        Check.True(catalog.TemplateIds.Contains(Source)&&catalog.TemplateIds.Contains(OtherSource));
        var changed=Catalog(rows:Rows.Replace("700201","700203",StringComparison.Ordinal),policies:Policies.Replace("700201","700203",StringComparison.Ordinal));
        Check.Equal(Source,changed.ResolveCash(Character,700203).TemplateId);
        // Qualification follows source/template membership in the payment table, never a SKU whitelist.
        foreach(string altered in new[]{Rows.Replace("`daily source` 1 0","`daily source` 0 0",StringComparison.Ordinal),
            Rows.Replace("`daily source` 1 0","`daily source` 2 0",StringComparison.Ordinal),
            Rows.Replace("`daily source` 1 0","`daily source` 1 1",StringComparison.Ordinal),
            Rows.Replace("820001 1 0 0 3","820001 2 0 0 3",StringComparison.Ordinal),
            Rows.Replace("820001 1 0 0 3","820001 1 1 0 3",StringComparison.Ordinal),
            Rows.Replace("820001 1 0 0 3","820001 1 0 1 3",StringComparison.Ordinal),
            Rows.Replace("820001 1 0 0 3","820001 1 0 0 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(rows:altered).ResolveCash(Character,Sku));
        foreach(string altered in new[]{Policies.Replace("960 700201 1 1 0","",StringComparison.Ordinal),
            Policies.Replace("960 700201 1 1 0","960 700201 101 1 0",StringComparison.Ordinal),
            Policies.Replace("960 700201 1 1 0","960 700201 1 2 0",StringComparison.Ordinal),
            Policies.Replace("960 700201 1 1 0","960 700201 1 1 1",StringComparison.Ordinal),
            Policies+"\n962 700201 1 1 0",Policies+"\n960 799999 1 1 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(policies:altered).ResolveCash(Character,Sku));
        foreach(string payment in new[]{"820002","700201 820002"})
            Check.Throws<InvalidDataException>(()=>Catalog(ceraOnly:payment).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(suffix:"[buy only cera point]\n820001\n[/buy only cera point]\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"\n700201 14 1\n").ResolveCash(Character,Sku));
        // Mutate the existing discount/coupon blocks instead of fabricating a second policy location.
        foreach(bool coupon in new[]{false,true})
        {
            var altered=CommerceTests.FixtureCatalog(cashServices:true,recoveryRows:Rows,change:(texts,indices)=>
            {
                texts["etc/(r)cerashop.etc"]=texts["etc/(r)cerashop.etc"].Replace("[/buy restrict item]",Policies+"\n[/buy restrict item]",StringComparison.Ordinal)
                    +"[buy only cera]\n820001 820002\n[/buy only cera]\n";
                if(coupon)texts["etc/chn_coupon.etc"]="[coupon]\n1 2 700201\n[/coupon]\n";
                else texts["etc/(r)cerashop.etc"]=texts["etc/(r)cerashop.etc"].Replace("[/discount list]","700201 1\n[/discount list]",StringComparison.Ordinal);
                foreach(uint id in new[]{Source,OtherSource})
                {string path="stackable/cash-fatigue-qualification-"+id+".stk";texts[path]=Definition(id);((Dictionary<long,string>)indices["stackable"])[id]=path;}
            });
            Check.Throws<InvalidDataException>(()=>altered.ResolveCash(Character,Sku));
        }
        foreach(string source in new[]{Definition(Source).Replace("[daily delete item]\n1\n","",StringComparison.Ordinal),
            Definition(Source).Replace("[stack limit]\n1","[stack limit]\n2",StringComparison.Ordinal),
            Definition(Source)+"[hp recovery]\n10\n",
            Definition(Source)+"[expert type]\n`[alchemist]`\n",Definition(Source)+"[usable period]\n7\n"})
        {
            var rejected=Catalog(sourceDefinition:source);Check.Throws<InvalidDataException>(()=>rejected.ResolveCash(Character,Sku));
            Check.True(!rejected.TemplateIds.Contains(Source),"Rejected cash source leaked into prepared template roots");
        }
        Check.Throws<InvalidDataException>(()=>Catalog(rows:Rows+"\n700201 820001 1 0 0 3 `duplicate` 1 0"));
        Check.Throws<InvalidDataException>(()=>Catalog(rows:Rows+"\ntruncated"));
        var late=Catalog(prepare:false);Check.Equal(0,late.CharacterCashPurchaseLimits.Count);late.Prepare();
        Check.Equal(1u,late.CharacterCashPurchaseLimits[Restriction]);return Task.CompletedTask;
    }
    private static Dictionary<uint,(uint Reset,uint Remaining)> Read851(byte[] body)
    {
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(body);Check.Equal(checked(4+(int)count*12),body.Length);
        var rows=new Dictionary<uint,(uint,uint)>();
        for(int i=0;i<count;i++)
        {int at=4+i*12;Check.True(rows.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)),
            (BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+4)),BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)))));}
        return rows;
    }
    private static Task Limits()
    {
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));
        long week=LocalCashPurchaseLimits.WeekStart(now),day=LocalCashPurchaseLimits.DayStart(now);var catalog=Catalog();
        var assets=new LocalAssetsSnapshot(Guid.Empty,0,1,0,[]){CashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty
            .Add(310,new(week,1)).Add(940,new(week,1)).Add(999,new(week,7))};
        var first=Character with {Gameplay=Character.Gameplay with {CharacterCashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty
            .Add(Restriction,new(day,1)).Add(1999,new(day,9))}};
        byte[] Project(LocalCharacter c)=>LocalCommerceModule.CashLimitsPacket(assets,catalog.CashPurchaseLimits,now,c,catalog.CharacterCashPurchaseLimits);
        var rows=Read851(Project(first));Check.Equal(5,rows.Count);
        Check.Equal((checked((uint)(week+604800)),0u),rows[310]);Check.Equal((checked((uint)(week+604800)),1u),rows[940]);
        Check.Equal((checked((uint)(week+604800)),1u),rows[941]);Check.Equal((checked((uint)(day+86400)),0u),rows[Restriction]);
        Check.Equal((checked((uint)(day+86400)),1u),rows[OtherRestriction]);Check.True(!rows.ContainsKey(999)&&!rows.ContainsKey(1999));
        var second=first with {Id=2,Gameplay=first.Gameplay with {CharacterCashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty}};
        var swapped=Read851(Project(second));Check.Equal(1u,swapped[Restriction].Remaining);Check.Equal(rows[940],swapped[940]);
        Check.Equal(1u,first.Gameplay.CharacterCashPurchases[Restriction].Count);Check.Equal(9u,first.Gameplay.CharacterCashPurchases[1999].Count);
        var stale=first with {Gameplay=first.Gameplay with {CharacterCashPurchases=first.Gameplay.CharacterCashPurchases.SetItem(Restriction,new(day-86400,1))}};
        Check.Equal(1u,Read851(Project(stale))[Restriction].Remaining);
        var future=first with {Gameplay=first.Gameplay with {CharacterCashPurchases=first.Gameplay.CharacterCashPurchases.SetItem(Restriction,new(day+86400,1))}};
        Check.Equal(0u,Read851(Project(future))[Restriction].Remaining);
        // These are tests of the existing local-server policy, not evidence of a native client day boundary.
        var beforeReset=new DateTimeOffset(2026,10,17,5,59,59,TimeSpan.FromHours(8));
        Check.Equal(day-86400,LocalCashPurchaseLimits.DayStart(beforeReset));Check.Equal(day,LocalCashPurchaseLimits.DayStart(beforeReset.AddSeconds(1)));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();var items=new LocalPvfItemTemplates(provider);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        var character=Character with {Level=100};var restrictions=new HashSet<uint>();
        foreach(var (sku,id,amount) in new[]{(105747u,490706432u,(ushort)10),(105748u,490706433u,(ushort)30),(105952u,490709073u,(ushort)50)})
        {
            var offer=catalog.ResolveCash(character,sku);Check.Equal(id,offer.TemplateId);Check.Equal(1u,offer.Count);Check.True(offer.Cera>0);
            Check.True(offer.CharacterRestriction>0&&restrictions.Add(offer.CharacterRestriction));Check.Equal(1u,offer.CharacterDailyLimit);
            Check.Equal(0u,offer.AccountRestriction);Check.Equal(1u,catalog.CharacterCashPurchaseLimits[offer.CharacterRestriction]);
            var source=items.Get(id)??throw new InvalidDataException("Cash fatigue source was not prepared: "+id);
            Check.True(source.PvfGiftItem&&source.DailyDeletion);Check.Equal(1u,source.StackLimit);
            Check.True(source.ResourceExpiration is null&&source.RelativeLifetimeSeconds==0&&source.WeeklyDeletionDay is null);
            var use=items.GetFatigueItem(id);Check.True(use is not null,"Purchased source did not reach its prepared fatigue-use catalog: "+id);
            Check.Equal(source,use!.Template);Check.Equal(amount,use.Amount);Check.Equal(1000u,use.CooldownMilliseconds);
            Check.True(use.UsablePlaces.Contains("village")||use.UsablePlaces.Contains("seria room"));
        }
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task CashFatiguePurchaseStorage()
    {
        // Seed and mutate only this new, test-owned file database before an owner connects.
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        LocalAccountSnapshot seeded;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seeded=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(seeded,seeded with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();seeded=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(seeded,"FATIGUEALT",new Characters().Get(0)!,1,default)){create.Commit();seeded=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(seeded,seeded with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
        var catalog=CashFatiguePurchaseTests.Catalog();var items=new CashFatiguePurchaseTests.Items(catalog);
        var now=new DateTimeOffset(2026,10,17,12,0,0,TimeSpan.FromHours(8));long day=LocalCashPurchaseLimits.DayStart(now);Guid firstIdentity;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);string original=CashCartFacts(path);var progression=Account(owner).Selected!.Gameplay.Progression;
            var over=await Run(owner,new LocalCashBuyCommand(1700,[CashFatiguePurchaseTests.Sku,CashFatiguePurchaseTests.Sku]));
            Check.Equal(LocalCommerceStatus.Rejected,over.Result);Check.Equal(original,CashCartFacts(path));
            var bought=await Run(owner,new LocalCashBuyCommand(1701,CashFatiguePurchaseTests.Sku));
            Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.Equal(47L,bought.Assets!.Cera);
            var source=LocalItemRules.All(bought.Assets).Single();firstIdentity=source.InstanceId;Check.True(firstIdentity!=Guid.Empty);
            Check.Equal(CashFatiguePurchaseTests.Source,source.Template.TemplateId);Check.Equal(1u,source.Count);
            Check.Equal(day+86400,source.Attributes.ExpiresAt!.Value);Check.Equal(day+86400,(long)BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan(56,4)));
            Check.Equal(new LocalCashPurchaseCount(day,1),bought.Account.Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction]);
            Check.True(!bought.Assets.CashPurchases.ContainsKey(CashFatiguePurchaseTests.Restriction));
            Check.Equal(progression,bought.Account.Selected.Gameplay.Progression);Check.True(bought.Account.Selected.Gameplay.PotionCooldowns.IsEmpty);
            Check.True(bought.Account.Selected.Gameplay.GiftBoxUses.IsEmpty); // Buying the intact source does not execute its use action.
            string committed=CashCartFacts(path);now=now.AddSeconds(2);
            var replay=await Run(owner,new LocalCashBuyCommand(1701,CashFatiguePurchaseTests.Sku));
            Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(committed,CashCartFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(1702,CashFatiguePurchaseTests.Sku))).Result);
            Check.Equal(committed,CashCartFacts(path));
            Sql(path,"CREATE TRIGGER reject_daily_cash_grant BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='daily cash rollback'");
            var failed=await Run(owner,new LocalCashBuyCommand(1703,CashFatiguePurchaseTests.OtherSku));
            Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.Equal(committed,CashCartFacts(path));
            Check.True(!Account(owner).Selected!.Gameplay.CharacterCashPurchases.ContainsKey(CashFatiguePurchaseTests.OtherRestriction));
            Sql(path,"DROP TRIGGER reject_daily_cash_grant");
            await owner.SubmitAsync(new LocalReturnCommand());await Select(1);
            Check.True(Account(owner).Selected!.Gameplay.CharacterCashPurchases.IsEmpty);
            var other=await Run(owner,new LocalCashBuyCommand(1704,CashFatiguePurchaseTests.Sku));
            Check.Equal(LocalCommerceStatus.CashBought,other.Result);Check.Equal(44L,other.Assets!.Cera);
            Check.Equal(new LocalCashPurchaseCount(day,1),other.Account.Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction]);
            await owner.SubmitAsync(new LocalReturnCommand());await Select(0);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(1705,CashFatiguePurchaseTests.Sku))).Result);
            now=new DateTimeOffset(2026,10,18,6,0,0,TimeSpan.FromHours(8));
            var next=await Run(owner,new LocalCashBuyCommand(1706,CashFatiguePurchaseTests.Sku));
            Check.Equal(LocalCommerceStatus.CashBought,next.Result);Check.Equal(41L,next.Assets!.Cera);
            Check.Equal(new LocalCashPurchaseCount(day+86400,1),next.Account.Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction]);
            var fresh=LocalItemRules.All(next.Assets).Single(row=>row.Attributes.ExpiresAt==day+172800);
            Check.True(fresh.InstanceId!=firstIdentity);Check.Equal(1u,fresh.Count);
            await owner.SubmitAsync(new LocalExitCommand(0));
            async Task Select(ushort index)
            {await owner.SubmitAsync(new LocalSelectCommand(index));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}
        }
        await using var restored=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now));
        await Enter(restored);Check.Equal(day+86400,Account(restored).Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction].PeriodStart);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(restored,new LocalCashBuyCommand(1707,CashFatiguePurchaseTests.Sku))).Result);
        await restored.SubmitAsync(new LocalReturnCommand());await restored.SubmitAsync(new LocalSelectCommand(1));
        await restored.SubmitAsync(new LocalTownSyncCommand());await restored.SubmitAsync(new LocalTownSyncCommand());
        Check.Equal(day,Account(restored).Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction].PeriodStart);
        var nextOther=await Run(restored,new LocalCashBuyCommand(1708,CashFatiguePurchaseTests.Sku));
        Check.Equal(LocalCommerceStatus.CashBought,nextOther.Result);Check.Equal(38L,nextOther.Assets!.Cera);
        Check.Equal(day+86400,nextOther.Account.Selected!.Gameplay.CharacterCashPurchases[CashFatiguePurchaseTests.Restriction].PeriodStart);
    }
}

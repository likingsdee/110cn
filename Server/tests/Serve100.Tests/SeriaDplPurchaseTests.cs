using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class SeriaDplPurchaseTests
{
    private const uint Capsule=490016725,Box=490016727;
    private const long Expiry=1_922_220_000;
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Seria DPL exact two one-gold dated offers retain all unrelated special purchase rejections",Resources);
        yield return("Seria DPL one-gold purchases freeze full expiration cores with atomic debit replay and reconnect",Purchases);
        yield return("Seria DPL insufficient gold full bag expired goods and failed asset insert cannot charge",Refusals);
    }
    private static string Definition(uint id)=>"[price]\n1\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[stackable type]\n`["
        +(id==Box?"booster":"etc")+"]` 0\n[stack limit]\n99\n[expiration date]\n`2030-11-30 06:00:00`\n";
    private static LocalCommerceCatalog Catalog()=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
    {
        texts["map/local.map"]=texts["map/local.map"].Replace("1 `[left]`","2 `[left]`",StringComparison.Ordinal);
        texts["npc/local.npc"]="[role]\n`[item shop]` 15\n[/role]\n";
        ((Dictionary<long,string>)indices["npc"]).Remove(1);((Dictionary<long,string>)indices["npc"])[2]="npc/local.npc";
        ((Dictionary<long,string>)indices["itemshop"]).Remove(2);((Dictionary<long,string>)indices["itemshop"])[15]="itemshop/local.shp";
        texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2",StringComparison.Ordinal)
            .Replace("10\n[/item list]",$"10 {Capsule} {Box}\n[/item list]",StringComparison.Ordinal);
        foreach(uint id in new[]{Capsule,Box})
        {string path=$"stackable/dpl-{id}.stk";((Dictionary<long,string>)indices["stackable"])[id]=path;texts[path]=Definition(id);}
    });
    private static Task Resources()
    {
        var catalog=Catalog();var character=new LocalCharacter(1,0,"SYNTHETIC",0,22,1,0,
            new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,Hash);
        foreach(uint id in new[]{Capsule,Box})
        {
            Check.Equal(1u,catalog.ResolveNpc(character,2,15,id).UnitPrice);
            var template=LocalPvfGiftItemTemplates.Parse(id,false,Definition(id),Hash);
            Check.True(template.PvfGiftItem);Check.Equal((long?)Expiry,template.ResourceExpiration);
            foreach(string rule in new[]{"[purchase limit]\n1\n","[need material]\n3037 1\n","[usable period]\n1\n","[cash price]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.GoldPrice(Definition(id)+rule,id));
            Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.GoldPrice(Definition(id).Replace("[price]\n1","[price]\n2",StringComparison.Ordinal),id));
            Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.GoldPrice(Definition(id).Replace("2030-11-30","2031-11-30",StringComparison.Ordinal),id));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.GoldPrice(Definition(Capsule),123));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(character,1,15,Capsule));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(character,2,2,Capsule));
        return Task.CompletedTask;
    }
    private sealed class Items:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is Capsule or Box?LocalPvfGiftItemTemplates.Parse(id,false,Definition(id),Hash)
            :id==10?new(10,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash):null;
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public LocalCommerceCatalog Catalog {get;}=SeriaDplPurchaseTests.Catalog();
        public LocalCommerceReplay? Replay;
        public DateTimeOffset Now=new(2030,1,1,0,0,0,TimeSpan.Zero);
        public async Task<LocalCommerceOutcome> Buy(uint id,ushort sequence,LocalCommerceStatus expected)
        {
            var context=F.Context();if(Replay is not null)context=context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),Replay)}};
            var executor=new LocalCommerceExecutor(F.Store,Catalog,new Items(),F.Executor(),clock:()=>Now);
            var effect=await executor.ExecuteAsync(new LocalNpcBuyCommand(sequence,id,1,2,15),context,default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;Check.Equal(expected,result.Result);
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalCommerceReplay r:Replay=r;break;}
            return result;
        }
        public async Task Save(LocalAssetsSnapshot assets)
        {
            using var write=await F.Store.PrepareGameplayChangeAsync(F.Account,F.Assets,F.Account.Selected!,assets,default);
            write.Commit();F.Account=write.ProposedAccount;F.Assets=write.ProposedAssets;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public static async Task<Fixture> Create(long gold)
        {
            var f=await QuestCinematicTests.Fixture.Create("seria-dpl-purchase");await f.Position(38,0,100,100);
            var fixture=new Fixture{F=f};
            if(f.Assets.Gold!=gold)await fixture.Save(LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(Gold:gold-f.Assets.Gold)));
            return fixture;
        }
    }
    private static async Task Purchases()
    {
        var f=await Fixture.Create(2);var before=f.F.Account.Selected!;
        await f.Buy(Capsule,31,LocalCommerceStatus.Bought);Check.Equal(1L,f.F.Assets.Gold);
        await f.Buy(Box,32,LocalCommerceStatus.Bought);Check.Equal(0L,f.F.Assets.Gold);
        var rows=LocalItemRules.All(f.F.Assets);Check.Equal(2,rows.Length);
        foreach(var row in rows)
        {
            Check.Equal(1u,row.Count);Check.True(row.InstanceId!=Guid.Empty);Check.Equal((long?)Expiry,row.Attributes.ExpiresAt);
            Check.Equal((int)Expiry,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan()[56..]));Check.True(row.Detail.IsEmpty);
        }
        Check.True(LocalItemRules.SameProfile(before.Gameplay,f.F.Account.Selected!.Gameplay));Check.Equal(before.Level,f.F.Account.Selected.Level);
        string committed=f.F.Facts();var assets=f.F.Assets;await f.Buy(Box,32,LocalCommerceStatus.Replayed);await f.Unchanged(committed,assets);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal(0L,f.F.Assets.Gold);Check.True(rows.All(old=>LocalItemRules.All(f.F.Assets).Any(row=>LocalItemRules.Same(old,row))));
    }
    private static async Task Refusals()
    {
        var empty=await Fixture.Create(0);string facts=empty.F.Facts();var assets=empty.F.Assets;
        await empty.Buy(Capsule,40,LocalCommerceStatus.Rejected);await empty.Unchanged(facts,assets);
        var expired=await Fixture.Create(10);expired.Now=DateTimeOffset.FromUnixTimeSeconds(Expiry);
        facts=expired.F.Facts();assets=expired.F.Assets;await expired.Buy(Box,41,LocalCommerceStatus.Rejected);await expired.Unchanged(facts,assets);
        var full=await Fixture.Create(10);
        var filler=new Items().Get(10)!;
        int free=LocalItemRules.BagLastSlot(filler,full.F.Assets)-65+1
            +(LocalItemQuickSlots.Eligible(filler)?6:0)
            -full.F.Assets.Items.Count(i=>i.Location==0&&(i.Slot is >=65 and <=120 or >=3 and <=8));
        await full.Save(LocalAssetsRules.PlanGrant(full.F.Account,full.F.Assets,new LocalAssetGrant(filler,(uint)free,new(0,0))));
        facts=full.F.Facts();assets=full.F.Assets;
        await full.Buy(Capsule,42,LocalCommerceStatus.Rejected);await full.Unchanged(facts,assets);
        var failed=await Fixture.Create(10);facts=failed.F.Facts();assets=failed.F.Assets;
        failed.F.Sql("CREATE TRIGGER reject_seria_dpl BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'seria purchase rollback'); END");
        try{await failed.Buy(Box,43,LocalCommerceStatus.PersistenceFailure);await failed.Unchanged(facts,assets);}
        finally{failed.F.Sql("DROP TRIGGER reject_seria_dpl");}
        await failed.Buy(Box,44,LocalCommerceStatus.Bought);Check.Equal(9L,failed.F.Assets.Gold);
    }
}

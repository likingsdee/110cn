using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashCommunityMaterialTests
{
    private const uint Sku=700401,Source=822201;
    private const string Definition="[name]\n`Community material`\n[grade]\n1\n[rarity]\n1\n[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Source,false,Definition,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Definition))));
    private static LocalCommerceCatalog Catalog(string row="700401 822201 0 0 37 `one` 0 0 -1 -1 255",string policy="",string? definition=null,string bonus="",string coupon="")
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="\n[community package]\n"+row+"\n[/community package]\n"+policy;
            texts["stackable/community-material.stk"]=definition??Definition;
            ((Dictionary<long,string>)indices["stackable"])[Source]="stackable/community-material.stk";
            texts["etc/chn_cerashop_multibonus.etc"]=bonus;texts["etc/chn_coupon.etc"]=coupon;
        });
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    private sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==Source?Template:null;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Community eleven-field material checkout freezes complete source count1 without requiring a use owner",Resources);
        yield return("Community material SQLite CERA grant rollback replay and cold reconnect preserve the acquired identity",Storage);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual community material102463 has complete ordinary acquisition while limited102401 and32 wedding avatar packages remain distinct",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(37u,offer.Cera);
        Check.True(catalog.TemplateIds.Contains(Source));Check.True(catalog.FindGiftBox(Source) is null);
        Check.Equal(822201u,Catalog("700402 822201 0 0 11 `another` 0 0 -1 -1 255").ResolveCash(Character,700402).TemplateId);
        foreach(string row in new[]{"700401 822201 1 0 37 `x` 0 0 -1 -1 255","700401 822201 0 1 37 `x` 0 0 -1 -1 255",
            "700401 822201 0 0 0 `x` 0 0 -1 -1 255","700401 822201 0 0 37 `x` 99 0 -1 -1 255",
            "700401 822201 0 0 37 `x` 101 0 -1 -1 255","700401 822201 0 0 37 `x` 0 70200 -1 -1 255",
            "700401 822201 0 0 37 `x` 0 0 1 -1 255","700401 822201 0 0 37 `x` 0 0 -1 1 255","700401 822201 0 0 37 `x` 0 0 -1 -1 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(row).ResolveCash(Character,Sku));
        foreach(string policy in new[]{"[buy restrict item]\n79 700401 0 1 0\n[/buy restrict item]\n",
            "[discount list]\n700401 40\n[/discount list]\n","[buy only cera point]\n822201\n[/buy only cera point]\n",
            "[not stackable buy]\n700401\n[/not stackable buy]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(policy:policy).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"700401 1").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n1 2 700401\n[/coupon]\n").ResolveCash(Character,Sku));
        foreach(string definition in new[]{Definition.Replace("`[material]` 0","`[cera package]` 0"),
            Definition+"[purchase limit]\n`account` `monthly` 1\n[/purchase limit]\n",Definition+"[usable from]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition:definition).ResolveCash(Character,Sku));
        byte[] request=new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(Sku).U8(0).U8(0).U32(0).U16(0).Bytes();
        Check.Equal(Sku,LocalCommercePackets.ReadCash(request));Check.Equal(19,request.Length);
        Check.Bytes(LocalCommercePackets.CashBought(Sku),LocalCommercePackets.CashBought(Sku,0,0,-1));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("community-material");
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:100)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var executor=new LocalCommerceExecutor(f.Store,Catalog(),new Items(),new FoundationExecutor());LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,Sku),context,default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;if(prepared?.Commit() is {} failure)publication=failure;
            var result=(LocalCommerceOutcome)publication.Outcome!;if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        f.Sql("CREATE TRIGGER reject_community_material BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'community material rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(1)).Result);Check.Equal(100L,(await f.Store.ReadAssetsAsync(f.Account,default)).Cera);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.IsEmpty);f.Sql("DROP TRIGGER reject_community_material");
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2)).Result);var source=f.Assets.Items.Single();Check.Equal(Source,source.Template.TemplateId);
        Check.Equal(1u,source.Count);Check.Equal(63L,f.Assets.Cera);Check.True(LocalItemRules.SameBoxSourceTemplate(Template,source.Template));
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2)).Result);Check.Equal(revision,f.Assets.Revision);
        await f.Reconnect(Guid.NewGuid());Check.Equal(63L,f.Assets.Cera);Check.True(LocalItemRules.Same(source,f.Assets.Items.Single()));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var resources=new CommerceResourceTexts(provider);var gifts=new LocalPvfGiftBoxCatalog(resources);
        var offers=LocalPvfCashCommunityMaterialCatalog.Prepare(resources,gifts,new HashSet<uint>());
        Check.Equal(1,offers.Length);var offer=offers.Single();Check.Equal(102463u,offer.Commodity);Check.Equal(2683401u,offer.TemplateId);
        Check.Equal(1u,offer.Count);Check.Equal(32740u,offer.Cera);Check.True(gifts.Templates.ContainsKey(2683401));
        var source=gifts.Templates[2683401];Check.Equal((ushort)1000,checked((ushort)source.StackLimit));Check.Equal(0u,source.RelativeLifetimeSeconds);
        Check.True(source.ResourceExpiration is null);Check.True(gifts.Get(2683401) is null);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();Check.Equal(32740u,catalog.ResolveCash(Character,102463).Cera);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(Character,102401));return Task.CompletedTask;
    }
}

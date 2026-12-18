using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalAuctionResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction gold denominations follow exact PVF paths and exclude trade-point pseudo items",()=>Run(Gold));
        yield return("Auction iteminfo uses the complete nine-field 100-version record",()=>Run(ItemInfo));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 auction crystal and daily ticket eligibility survives cold item preparation",()=>Run(ActualSources));
        yield return("Actual100 auction parses gold denominations and the complete expanded iteminfo directory",()=>Run(Actual));
    }
    private static void ActualSources()
    {
        string directory=Path.Combine(Program.Root,"Data","Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(directory,"Script.pvf"),Path.Combine(directory,"Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(provider);
        uint[] tickets=[10157012,10157013,10157014];
        uint[] sources=Serve100.Game.LocalSharedMaterialRules.Templates.Concat(tickets).ToArray();
        templates.Prepare(sources);
        var catalog=new LocalAuctionCatalog(provider,new LocalPlayerMailPolicy(provider,templates));
        catalog.Prepare(sources);
        foreach(var id in sources)
        {
            var template=templates.Get(id)!;var permission=catalog.AuctionAttachment(id)!;
            bool daily=tickets.Contains(id);
            bool crystal=Serve100.Game.LocalSharedMaterialRules.TrySlot(id,out var slot)&&slot<=368;
            Check.Equal(crystal||daily?Serve100.Game.LocalMailAttachmentRule.Free:Serve100.Game.LocalMailAttachmentRule.Account,permission.Rule);
            Check.Equal(daily,template.DailyDeletion);Check.Equal(daily,permission.DailyDeletion);
            Check.Equal(template.ResourceHash,permission.ResourceHash);
            if(daily||crystal)Check.Equal((ushort)(daily?13006:13002),catalog.ItemInfo(id)!.Category);
        }
    }
    private static void Actual()
    {
        string directory=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(directory,"Script.pvf"),Path.Combine(directory,"Client100Profile.json"));
        var gold=LocalAuctionCatalog.ParseGoldAmounts(resources.ReadIndex("stackable",1024*1024).Entries);
        Check.Equal(1_000_000L,gold[2681725]);Check.Equal(200_000_000L,gold[2683073]);Check.True(!gold.ContainsKey(2681762));
        var metadata=LocalAuctionCatalog.ParseItemInfo(resources.ReadAuctionItemInfo());
        const uint pole=106010568;
        var templates=new LocalPvfItemTemplates(resources);
        templates.Prepare([pole]);
        var catalog=new LocalAuctionCatalog(resources,new LocalPlayerMailPolicy(resources,templates));
        catalog.Prepare([pole]);
        Check.Equal(Serve100.Game.LocalMailAttachmentRule.Free,catalog.AuctionAttachment(pole)!.Rule);
        Check.Equal(templates.Get(pole)!.ResourceHash,catalog.AuctionAttachment(pole)!.ResourceHash);
        Check.Equal((ushort)10403,metadata[pole].Category);
        Check.True(metadata.Count>20000);Check.Equal((ushort)13006,metadata[490709684].Category);
        var options=LocalAuctionItemCatalog.ParseOptionCategories(resources.ReadText("etc/randomoption/auctionrandomcategory.etc",1024*1024));
        Check.True(options.Count>50);Check.True(options[1].SetEquals([15,70,100,140]));Check.True(options[101].SetEquals([41,130,171]));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static void Gold()
    {
        var values=LocalAuctionCatalog.ParseGoldAmounts(new Dictionary<long,string>
        {
            [11]="stackable/cash/chn_Trade_Gold/gold_1m.stk",
            [12]="stackable/cash/chn_Trade_Gold/gold_150m.stk",
            [13]="stackable/cash/chn_Trade_Gold/trade_point.stk",
            [14]="stackable/cash/other/gold_200m.stk",
            [15]="stackable/cash/chn_Trade_Gold/gold_0m.stk"
        });
        Check.Equal(2,values.Count);Check.Equal(1_000_000L,values[11]);Check.Equal(150_000_000L,values[12]);
        Check.Throws<InvalidDataException>(()=>LocalAuctionCatalog.ParseGoldAmounts(new Dictionary<long,string>
            { [11]="stackable/cash/chn_Trade_Gold/gold_5000m.stk" }));
    }
    private static void ItemInfo()
    {
        var values=LocalAuctionCatalog.ParseItemInfo("-110 2 100 `魔法 武器` `` 10905 0 0 0\n110 2 100 `武器` `` 10905 0 0 2\n200 6 1 `礼盒` `说明` 13006 1 5 0 ");
        Check.Equal(2,values.Count);Check.Equal((ushort)10905,values[110].Category);
        Check.Equal((byte)2,values[110].Rarity);Check.Equal((byte)100,values[110].Level);
        Check.Equal(2,values[110].Extra2);Check.Equal(1,values[200].Extra0);Check.Equal(5,values[200].Extra1);
        Check.Throws<InvalidDataException>(()=>LocalAuctionCatalog.ParseItemInfo("110 2 100 `weapon` `` 10905"));
        Check.Throws<InvalidDataException>(()=>LocalAuctionCatalog.ParseItemInfo("110 2 100 `weapon` `` 10905 0 0 0 110 2 100 `dupe` `` 10905 0 0 0"));
        Check.Throws<InvalidDataException>(()=>LocalAuctionCatalog.ParseItemInfo("110 2 100 `weapon` `` 10905 0 0 0 garbage"));
    }
}

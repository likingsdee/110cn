using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashMaterialResourceTests
{
    internal const string Catalog="""
        [item]
        105494 490704411 1 0 0 1590 `other mould` 0 0
        105499 490704427 1 0 0 2590 `1` 0 0
        [/item]
        """;
    internal const string Definition="""
        [stackable type]
        `[material]` 0
        [attach type]
        `[account]`
        [usable job]
        `[all]`
        [/usable job]
        [minimum level]
        1
        [impossible contents]
        `gift`
        [/impossible contents]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash Linus mould grants the exact ordinary material and rejects altered acquisition rules",Resources);
    }
    private static Task Resources()
    {
        var offer=LocalPvfCashMaterialCatalog.Parse(Catalog,Definition).Single();
        Check.Equal(105499U,offer.Commodity);Check.Equal(490704427U,offer.TemplateId);Check.Equal(1U,offer.Count);Check.Equal(2590U,offer.Cera);
        Check.True(offer.BonusItems.IsEmpty);
        Check.Equal(0,LocalPvfCashMaterialCatalog.Parse(Catalog.Replace("105499","105500"),"").Length);
        var template=LocalPvfItemTemplates.Parse(offer.TemplateId,false,Definition,new string('A',64));
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);Check.Equal((ushort)176,template.LastBagSlot);
        Check.True(template.ResourceExpiration is null);
        foreach(string altered in new[]{Catalog.Replace("490704427","490704428"),Catalog.Replace("1 0 0 2590","2 0 0 2590"),
            Catalog.Replace("1 0 0 2590","1 1 0 2590"),Catalog.Replace("1 0 0 2590","1 0 1 2590"),Catalog.Replace("2590","2591"),
            Catalog.Replace("2590 `1` 0 0","2590 `1` 1 0"),Catalog.Replace("2590 `1` 0 0","2590 `1` 0 1"),
            Catalog.Replace("[/item]","105499 490704427 1 0 0 2590 `duplicate` 0 0\n[/item]"),
            Catalog+"\n[buy restrict item]\n0 105499 1 2 3\n[/buy restrict item]\n",
            Catalog+"\n[discount list]\n105499 100\n[/discount list]\n",
            Catalog+"\n[buy only cera point]\n490704427\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfCashMaterialCatalog.Parse(altered,Definition));
        foreach(string altered in new[]{Definition.Replace("[account]","[free]"),Definition.Replace("[material]","[waste]"),
            Definition.Replace("`gift`","`trade`"),Definition.Replace("\n1\n","\n2\n"),
            Definition+"\n[expiration date]\n`2030-12-09 06:00:00`\n",Definition+"\n[action type]\n`unsupported`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfCashMaterialCatalog.Parse(Catalog,altered));
        Check.Throws<InvalidDataException>(()=>LocalPvfCashMaterialCatalog.Parse(Catalog,Definition,"[bonus item]\n105499 14 1\n[/bonus item]"));
        return Task.CompletedTask;
    }
}

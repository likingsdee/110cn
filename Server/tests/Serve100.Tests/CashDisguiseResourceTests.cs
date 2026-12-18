using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashDisguiseResourceTests
{
    internal const string Catalog="""
        [item etc]
        105871 490708134 1 4000000 0 0 `gold product` 104 0
        105872 490708126 1 0 0 500 `1` 104 0
        105873 490708126 10 0 0 5000 `10` 104 0
        105874 490708126 50 0 0 25000 `50` 104 0
        105875 490708126 100 0 0 50000 `100` 104 0
        [/item etc]
        """;
    internal const string Bonuses="""
        [one plus one bonus item info ipg]
        [bonus item]
        105872 490708133 1 490708134 1
        [/bonus item]
        [bonus item]
        105873 490708133 10 490708134 10
        [/bonus item]
        [bonus item]
        105874 490708133 50 490708134 50
        [/bonus item]
        [bonus item]
        105875 490708133 100 490708134 100
        [/bonus item]
        [/one plus one bonus item info ipg]
        """;
    private static string Definition(string type)=>"[stackable type]\n`["+type+"]`\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n";
    internal static Dictionary<uint,string> Definitions()=>new()
    {
        [490708126]=Definition("random disguise").Replace("`[random disguise]`","`[random disguise]` 0"),
        [490708133]=Definition("random upgradable legacy").Replace("`[random upgradable legacy]`","`[random upgradable legacy]` 1"),
        [490708134]=Definition("material").Replace("`[material]`","`[material]` 1")
    };
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash disguise exact four bundles retain both bonus items and reject altered acquisition rules",Resources);
    }
    private static Task Resources()
    {
        var definitions=Definitions();var offers=LocalPvfCashDisguiseCatalog.Parse(Catalog,definitions,Bonuses);
        Check.Equal(4,offers.Length);Check.True(offers.All(o=>o.Commodity!=105871));
        foreach(var (id,count,price) in new (uint,uint,uint)[]{(105872,1,500),(105873,10,5000),(105874,50,25000),(105875,100,50000)})
        {
            var offer=offers.Single(o=>o.Commodity==id);Check.Equal(490708126U,offer.TemplateId);Check.Equal(count,offer.Count);Check.Equal(price,offer.Cera);
            Check.Equal(2,offer.BonusItems.Length);Check.Equal(490708133U,offer.BonusItems[0].TemplateId);Check.Equal(490708134U,offer.BonusItems[1].TemplateId);
            Check.True(offer.BonusItems.All(b=>b.Count==count));
        }
        foreach(string altered in new[]{Catalog.Replace("100 0 0 50000","99 0 0 50000"),Catalog.Replace("100 0 0 50000","100 1 0 50000"),
            Catalog.Replace("100 0 0 50000","100 0 1 50000"),Catalog.Replace("50000 `100` 104 0","50000 `100` 0 0"),
            Catalog.Replace("50000 `100` 104 0","50000 `100` 104 1"),Catalog.Replace("50000 `100`","0 `100`"),
            Catalog+"\n[buy restrict item]\n0 105875 1 2 3\n[/buy restrict item]\n",
            Catalog+"\n[discount list]\n105875 100\n[/discount list]\n",
            Catalog+"\n[buy only cera point]\n490708126\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfCashDisguiseCatalog.Parse(altered,definitions,Bonuses));
        foreach(string altered in new[]{"",Bonuses.Replace("105875 490708133 100 490708134 100","105875 490708133 100"),
            Bonuses.Replace("105875 490708133 100 490708134 100","105875 490708133 99 490708134 100"),
            Bonuses.Replace("[/one plus one bonus item info ipg]","[bonus item]\n105875 490708133 100 490708134 100\n[/bonus item]\n[/one plus one bonus item info ipg]")})
            Check.Throws<InvalidDataException>(()=>LocalPvfCashDisguiseCatalog.Parse(Catalog,definitions,altered));
        foreach(uint id in definitions.Keys.ToArray())
        {
            string original=definitions[id];var template=LocalPvfCashDisguiseTemplates.Parse(id,original,new string('A',64));
            Check.Equal(id,template.TemplateId);Check.True(template.ResourceExpiration is null);
            Check.Equal((ushort)(id==490708134?121:65),template.FirstBagSlot);
            Check.Equal((ushort)(id==490708134?176:120),template.LastBagSlot);
            foreach(string altered in new[]{original.Replace("[account]","[free]"),original+"[expiration date]\n`2030-12-09 06:00:00`\n",original+"[usable period]\n15\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfCashDisguiseTemplates.Parse(id,altered,new string('A',64)));
        }
        definitions.Remove(490708134);Check.Throws<InvalidDataException>(()=>LocalPvfCashDisguiseCatalog.Parse(Catalog,definitions,Bonuses));
        return Task.CompletedTask;
    }
}

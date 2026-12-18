using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private static Task ShopEof()
    {
        const string prefix="[NPC]\n1\n[type]\n`[etc shop]`\n[sell info]\n";
        const string tab="[tab]\n`plain`\n[item list]\n10 -1 -2 20\n[/item list]\n[/tab]\n";
        const string message="[message]\n`unchanged message`\n";
        var accepted=new[]{prefix+tab,prefix+tab+message,(prefix+tab+message).Replace("\n","\r\n"),prefix+tab+tab.Replace("10 -1 -2 20","30")+message};
        foreach(string source in accepted)
            for(int job=0;job<16;job++)
                Check.True(LocalPvfNpcShopCatalog.ParseProducts(source,job).SetEquals(source.Contains("\n30\n")?[10L,20L,30L]:[10L,20L]));
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(prefix+tab.Replace("10 -1 -2 20","12\r34")+"[/sell info]\n"+message,0).SetEquals([12L,34L]));
        var rejected=new[]{
            prefix+"[item list]\n10\n[/item list]\n",
            prefix+tab.Replace("[/item list]\n","")+message,
            prefix+tab.Replace("[/tab]\n","")+message,
            prefix+tab.Replace("[/item list]\n[/tab]","[/tab]\n[/item list]")+message,
            prefix+tab.Replace("`plain`","")+message,
            prefix+tab.Replace("`plain`","`plain")+message,
            prefix+tab.Replace("10 -1 -2 20","10 abc 20")+message,
            prefix+tab.Replace("10 -1 -2 20","4294967296")+message,
            prefix+tab.Replace("10 -1 -2 20","0")+message,
            prefix+tab+"[unknown fee]\n100\n"+message,
            prefix.Replace("[sell info]","[unknown fee]\n100\n[sell info]")+tab+message,
            prefix+tab+"[sell info]\n"+tab+message,
            prefix+tab+message+message,
            prefix+tab+message.Replace("`unchanged message`","plain"),
            prefix+tab+message.Replace("message`","message"),
            prefix+tab+message+"99\n",
            prefix+tab+"99\n"+message,
            prefix+tab.Replace("[item list]","[use category]\n`basic job`\n[item list]")+message,
            prefix+tab+"[/extra]\n"+message,
            prefix+tab+"[/sell info]\n[/sell info]\n"+message,
            prefix+tab.Replace("10 -1 -2 20","12\r34")+message,
            prefix+tab.Replace("[item list]","[item\r list]")+message,
            prefix+tab.TrimEnd('\n')+"\r"+message
        };
        foreach(string source in rejected)Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(source,0));
        LocalCommerceCatalog Catalog(string expiry="")=>CommerceTests.FixtureCatalog(priceSuffix:expiry,
            change:(texts,_)=>texts["itemshop/local.shp"]=prefix+tab.Replace("10 -1 -2 20","10")+message);
        var character=new LocalCharacter(1,0,"EOF",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,"");
        var catalog=Catalog();catalog.RequireSale(character,1,2);catalog.RequireRepair(character,ushort.MaxValue);
        Check.Equal(10U,catalog.ResolveNpc(character,1,2,10).TemplateId);
        var expired=Catalog("[expiration date]\n`2000-01-01 00:00:00`\n");
        var offer=expired.ResolveNpc(character,1,2,10);Check.True(offer.Purchase is not null);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(offer.Purchase!.Product,1,Now));
        return Task.CompletedTask;
    }
}

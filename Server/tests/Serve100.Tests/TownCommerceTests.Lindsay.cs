using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownCommerceTests
{
    private static void BalloonVisibility()
    {
        const string open="[interact balloon message]\n", close="[/interact balloon message]\n";
        const string trigger="[visible trigger quest]\n12121\n";
        LocalCommerceCatalog WithScript(string suffix)=>Fixture((texts,_)=>texts["npc/local.npc"]+=suffix);
        var visitor=Character(10,11,12);
        WithScript(open+trigger+"[occure range]\n150 300\n"+close).RequireSale(visitor,1,2);
        WithScript("  "+open+"\t"+trigger+"  "+close).RequireSale(visitor,1,2);
        WithScript("[dialog]\n`First line\n[visible trigger quest]\nLast line`\n[/dialog]\n")
            .RequireSale(visitor,1,2);
        foreach(string suffix in new[]{trigger,"  "+trigger,"\t[default npc visible]\n0\n",open+trigger,open+open+trigger+close+close,
            open+trigger+close+trigger,open+"[set invisible on proc]\n1\n"+close})
            Check.Throws<InvalidDataException>(()=>WithScript(suffix).RequireSale(visitor,1,2));
    }

    private static void ActualLindsay(LocalCommerceCatalog catalog)
    {
        const uint merchant=100000302, product=10313056;
        foreach(ushort[] history in new ushort[][]{[3515,6359,12120],[3515,6359,12121]})
        {
            var buyer=TownRouteCatalogTests.Character(100,history) with {Town=6,Area=3};
            Check.Equal(product,catalog.ResolveNpc(buyer,merchant,merchant,product).TemplateId);
            Check.True(catalog.NpcPurchaseOffers(buyer,merchant).Any(offer=>offer.TemplateId==product));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(buyer with {Town=38},merchant,merchant));
        }
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(
            TownRouteCatalogTests.Character(100,3515) with {Town=6,Area=3},merchant,merchant));
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(
            TownRouteCatalogTests.Character(100,3515,6359) with {Town=6,Area=3},merchant,merchant));
    }
}

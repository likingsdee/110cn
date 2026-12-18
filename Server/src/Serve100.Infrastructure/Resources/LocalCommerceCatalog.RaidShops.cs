using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _raidOffers=[];
    private readonly HashSet<(uint Npc,uint Shop)> _raidShops=[];
    private void PrepareRaidShops(HashSet<uint> supported)
    {
        const string menuPath="etc/additionalraidreward.etc";
        if(_resources.OptionalText(menuPath) is not {} menu)return;
        var templates=new Dictionary<uint,LocalItemTemplate>();
        foreach(string list in CommerceResourceTexts.Blocks(menu,"shop list"))
        foreach(string row in CommerceResourceTexts.Blocks(list,"shop"))
        {
            uint npc=0,shop=0;
            string path=menuPath;
            try
            {
                var registration=new GiftResourceScript(row);
                if(registration.Fields.Any(field=>field.Name is not ("category" or "background name" or "category explain" or "item shop" or "npc index"))
                    || !uint.TryParse(registration.Section("item shop"),out shop)||shop==0
                    || !uint.TryParse(registration.Section("npc index"),out npc)||npc==0)continue;
                if(_resources.TryResolve("itemshop",shop) is not {} shopPath)
                {
                    _townGaps.Add(new(npc,shop,"list/itemshop.lst","Raid menu shop is absent from the itemshop index","ShopIndex",menuPath));
                    continue;
                }
                path=shopPath;
                if(_resources.TryResolve("npc",npc) is not {} npcPath || _resources.OptionalText(npcPath) is null
                    || _resources.OptionalText(path) is not {} script)continue;
                PrepareRaidShop(npc,shop,path,script,templates,supported);
            }
            catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,path,ex.Message,"ShopRules",menuPath));}
        }
    }
    private void PrepareRaidShop(uint npc,uint shop,string path,string script,
        Dictionary<uint,LocalItemTemplate> templates,HashSet<uint> supported)
    {
        string declared=CommerceResourceTexts.Section(script,"NPC").Trim();
        if(declared.Length!=0&&declared!=npc.ToString(CultureInfo.InvariantCulture))return;
        // These two native lists describe disposition of items after purchase.
        // Only sell-info rows can authorize a BUY21, including the separate refund tabs.
        string sales=Regex.Replace(script,@"(?im)^\[(not trade items|not refundable items)\]\s*(?:\d+\s+)*\[/\1\][ \t]*$","");
        var offers=new Dictionary<uint,LocalNpcOffer?>();
        for(byte job=0;job<17;job++)
        {
            var products=LocalPvfNpcShopCatalog.ParseProducts(sales,job);
            foreach(long product in products)
            {
                uint id=checked((uint)product);
                if(!offers.TryGetValue(id,out var offer))
                {
                    try{offer=ReadNpcPurchase(id,templates,raidShop:true);}
                    catch(InvalidDataException ex)
                    {
                        offer=null;
                        _npcProductGaps.Add(new(npc,shop,id,path,ex.Message));
                    }
                    offers.Add(id,offer);
                }
                if(offer is null)continue;
                _raidShops.Add((npc,shop));
                _raidOffers[(npc,shop,job,id)]=offer;
                supported.Add(id);
                foreach(var payment in offer.Materials)supported.Add(payment.TemplateId);
            }
        }
    }
}

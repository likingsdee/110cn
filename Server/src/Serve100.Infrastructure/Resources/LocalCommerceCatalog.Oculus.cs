using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    // These are actual DGN identities, not the shared reward-counter alias.
    // No placement or rescue fact is inferred from this preparation-only set.
    private readonly HashSet<(uint Dungeon,uint Npc,uint Shop)> _oculusDungeonShops=[];

    private void PrepareOculusMerchants(HashSet<uint> supported)
    {
        Prepare(100000277,100000075,[10312870,10313330,10313331,10313949],[100000007,100002669]);
        Prepare(400001123,400000105,[490015880,490015881,490015882,490015883],[400000389]);

        void Prepare(uint npc,uint shop,uint[] supportedProducts,uint[] dungeons)
        {
            string? npcPath=_resources.OptionalIndex("npc").GetValueOrDefault((long)npc);
            string? shopPath=_resources.OptionalIndex("itemshop").GetValueOrDefault((long)shop);
            if(npcPath is null||shopPath is null)return;
            string? npcText=_resources.OptionalText(npcPath),shopText=_resources.OptionalText(shopPath);
            if(npcText is null||shopText is null)return;
            try
            {
                // Admit the matched single item-shop role and click flag only.
                // Delilah's simple-shop/clear-visible policy is independent.
                if(!Regex.IsMatch(CommerceResourceTexts.Block(npcText,"role"),
                        @"\A\s*`\[item shop\]`\s+"+shop.ToString(CultureInfo.InvariantCulture)+@"\s*\z",
                        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
                    ||new GiftResourceScript(npcText).Fields.Count(field=>field.Name=="/role")!=1
                    ||CommerceResourceTexts.Section(npcText,"enable click in dungeon").Trim()!="1"
                    ||CommerceResourceTexts.Section(shopText,"NPC").Trim()!=npc.ToString(CultureInfo.InvariantCulture)
                    ||CommerceResourceTexts.Section(shopText,"type").Trim()!="`[weapon shop]`")return;
                // Both matched shops have one unconditioned, closed item list.
                // Missing/extra terminators or new selectors cannot open a shop.
                var fields=new GiftResourceScript(shopText).Fields;
                string[] shape=["npc","type","sell info","item list","/item list","/sell info"];
                if(fields.Count is not (6 or 7)
                    ||!fields.Take(6).Select(field=>field.Name).SequenceEqual(shape,StringComparer.OrdinalIgnoreCase)
                    ||new[]{2,4,5}.Any(index=>fields[index].Value.Length!=0)
                    ||fields.Count==7&&!fields[6].Name.Equals("message",StringComparison.OrdinalIgnoreCase))return;
                // Validate every job's closed shop grammar before publishing any
                // edge. Attack enhancement and daily-limited powder stay absent.
                var products=Enumerable.Range(0,17).Select(job=>LocalPvfNpcShopCatalog.ParseProducts(shopText,job)).ToArray();
                foreach(uint dungeon in dungeons)_oculusDungeonShops.Add((dungeon,npc,shop));
                foreach(uint item in supportedProducts)
                {
                    string? itemPath=_resources.OptionalIndex("stackable").GetValueOrDefault((long)item);
                    if(itemPath is null||_resources.OptionalIndex("equipment").ContainsKey(item))continue;
                    string? definition=_resources.OptionalText(itemPath);
                    if(definition is null)continue;
                    try
                    {
                        if(LocalPvfPotionCatalog.IsOculusStat(item))
                            _=LocalPvfGiftItemTemplates.Parse(item,false,definition,_resources.Hash(itemPath));
                        var offer=LocalPvfNpcShopCatalog.DungeonOffer(item,definition,false);
                        for(byte job=0;job<17;job++)
                            if(products[job].Contains(item))
                            {_dungeonNpc[(npc,shop,job,item)]=offer;supported.Add(item);}
                    }
                    catch(InvalidDataException){/* One unavailable product does not hide the other matched offers. */}
                }
            }
            catch(InvalidDataException){/* Unmatched fields/products remain unavailable. */}
        }
    }
}

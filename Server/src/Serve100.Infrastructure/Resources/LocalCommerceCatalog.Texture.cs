using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private Dictionary<(uint Npc,uint Shop),uint>? _textureShopTabs;
    // Native014BF9E0 reads (NPC, shop, original tab key), then014BFB10
    // selects that original key directly. Ordinary shop hidden tabs remain hidden.
    private uint? TextureShopTab(uint npc,uint shop)
    {
        if(!_craftNpcs.TryGetValue(LocalEquipmentCraftMethod.Texture,out var candidates)||!candidates.Contains(npc))return null;
        if(_textureShopTabs is null)
        {
            var result=new Dictionary<(uint,uint),uint>();
            if(_resources.OptionalText("etc/equipmenttexturechange.etc") is {} text)
            {
                var tokens=CommerceResourceTexts.Block(text,"texture shop list").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(tokens.Length%3!=0||tokens.Length>3000)throw new InvalidDataException("Texture merchant list is incomplete or excessive");
                for(int at=0;at<tokens.Length;at+=3)
                {
                    if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint owner)||owner==0
                        ||!uint.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint index)||index==0
                        ||!uint.TryParse(tokens[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint tab)||tab>255
                        ||!result.TryAdd((owner,index),tab))throw new InvalidDataException("Texture merchant binding is invalid or duplicated");
                }
            }
            _textureShopTabs=result;
        }
        return _textureShopTabs.TryGetValue((npc,shop),out uint selected)?selected:null;
    }
}

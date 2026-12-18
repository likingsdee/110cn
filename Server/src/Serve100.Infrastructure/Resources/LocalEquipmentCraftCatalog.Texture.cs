using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    public const uint TextureVoucherTemplateId=490709546;
    private bool _texturePrepared;
    private ImmutableDictionary<uint,LocalEquipmentTextureDefinition> _textures=ImmutableDictionary<uint,LocalEquipmentTextureDefinition>.Empty;
    private ImmutableDictionary<byte,LocalEquipmentTextureCost> _textureCosts=ImmutableDictionary<byte,LocalEquipmentTextureCost>.Empty;
    private ImmutableDictionary<uint,LocalEquipmentTextureMythologyDefinition> _textureMythology=ImmutableDictionary<uint,LocalEquipmentTextureMythologyDefinition>.Empty;
    public LocalEquipmentTextureMythologyDefinition? FindTextureMythology(uint template)=>_textureMythology.GetValueOrDefault(template);
    public void PrepareTextureMythology(LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog mythology)
    {
        PrepareTextureRules();
        var next=ImmutableDictionary.CreateBuilder<uint,LocalEquipmentTextureMythologyDefinition>();
        foreach(uint id in _textures.Keys)
            if(items.Get(id) is {} template&&items.IsMythology(template)&&mythology.TextureMythology(template) is {} profile)
                next.Add(id,profile);
        _textureMythology=next.ToImmutable();
    }
    public LocalEquipmentTextureDefinition? FindTexture(uint template)=>_textures.GetValueOrDefault(template);
    public LocalEquipmentTextureCost QuoteTexture(byte texture)=>_textureCosts.GetValueOrDefault(texture)
        ??throw new InvalidDataException("Equipment texture cost is unavailable");
    private IEnumerable<uint> TextureTemplateIds=>_textures.Values.SelectMany(row=>row.Outputs)
        .Concat(_textureCosts.Values.SelectMany(row=>row.Materials.Keys.Concat(row.Substitutions.IsDefaultOrEmpty?[]:row.Substitutions.Select(s=>s.ReplaceMaterialId))))
        .Concat(_portableDevices.Values.Where(row=>row.Method==LocalEquipmentCraftMethod.Texture).Select(row=>row.TemplateId)).Distinct();
    private void PrepareTextureRules()
    {
        if(_texturePrepared)return;
        const string path="etc/equipmenttexturechange.etc";
        if(_resources.OptionalText(path) is not {} text){_texturePrepared=true;return;}
        var parsed=ParseTextureRules(text,_resources.Hash(path),_resources.BudgetPolicy.IsClient110);
        _textures=parsed.Groups;_textureCosts=parsed.Costs;_texturePrepared=true;
    }
    // The native table is directional: do not demand reciprocal groups. Every
    // group independently supplies the five texture indices used by C1538.
    public static (ImmutableDictionary<uint,LocalEquipmentTextureDefinition> Groups,
        ImmutableDictionary<byte,LocalEquipmentTextureCost> Costs) ParseTextureRules(string text,string hash,bool isClient110=false)
    {
        text=text.Replace("\r","");
        var groups=ImmutableDictionary.CreateBuilder<uint,LocalEquipmentTextureDefinition>();
        var costs=ImmutableDictionary.CreateBuilder<byte,LocalEquipmentTextureCost>();
        static uint[] Numbers(string value)
        {
            var tokens=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length==0||tokens.Any(token=>!uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
                throw new InvalidDataException("Texture resource contains an invalid integer");
            return tokens.Select(token=>uint.Parse(token,CultureInfo.InvariantCulture)).ToArray();
        }
        var rows=Regex.Matches(text,@"(?ims)^\[group\]\s*(.*?)^\[/group\][ \t]*$");
        if(rows.Count==0||rows.Count>100000)throw new InvalidDataException("Texture resource groups are absent or excessive");
        foreach(Match match in rows)
        {
            string block=match.Groups[1].Value;
            var shape=new GiftResourceScript(block).Fields.Select(field=>field.Name.ToLowerInvariant()).ToArray();
            if(!shape.SequenceEqual(new[]{"input","output","/output"}))throw new InvalidDataException("Texture group has unsupported fields");
            var input=Numbers(CommerceResourceTexts.Section(block,"input"));
            var output=Numbers(CommerceResourceTexts.Block(block,"output"));
            if(input.Length!=1||input[0]==0||output.Length!=5||output.Any(id=>id==0)||output.Distinct().Count()!=5
                ||groups.ContainsKey(input[0]))throw new InvalidDataException("Texture group is incomplete or ambiguous");
            if(!output.Contains(input[0]))
            {
                if(isClient110)continue;
                throw new InvalidDataException("Texture group is incomplete or ambiguous");
            }
            groups.Add(input[0],new(input[0],output.ToImmutableArray(),hash));
        }
        if(groups.Count==0)throw new InvalidDataException("Texture resource groups are absent or excessive");
        var costRows=Regex.Matches(text,@"(?ims)^\[cost\]\s*(.*?)^\[/cost\][ \t]*$");
        foreach(Match match in costRows)
        {
            string block=match.Groups[1].Value;
            var costFields=new GiftResourceScript(block).Fields;
            var costShape=costFields.Select(field=>field.Name.ToLowerInvariant()).ToArray();
            bool client110Cost=isClient110
                &&costShape.SequenceEqual(new[]{"texture","material","/material","change material","/change material"})
                &&costFields[^1].Value.Length==0;
            if(!costShape.SequenceEqual(new[]{"texture","material","/material"})&&!client110Cost)
                throw new InvalidDataException("Texture cost has unsupported fields");
            var texture=Numbers(CommerceResourceTexts.Section(block,"texture"));
            var material=Numbers(CommerceResourceTexts.Block(block,"material"));
            if(texture.Length!=1||texture[0]>4||costs.ContainsKey((byte)texture[0])||material.Length<4||material.Length%2!=0)
                throw new InvalidDataException("Texture cost is incomplete or ambiguous");
            var amounts=ImmutableDictionary.CreateBuilder<uint,uint>();long gold=0;bool hasGold=false;
            var slotMaterialIds=new List<uint>(material.Length/2);
            for(int i=0;i<material.Length;i+=2)
            {
                if(material[i+1]==0||material[i+1]>int.MaxValue)throw new InvalidDataException("Texture material amount is invalid");
                slotMaterialIds.Add(material[i]);
                if(material[i]==0)
                {if(hasGold)throw new InvalidDataException("Texture gold cost is duplicated");hasGold=true;gold=material[i+1];}
                else if(amounts.ContainsKey(material[i]))throw new InvalidDataException("Texture material is duplicated");
                else amounts.Add(material[i],material[i+1]);
            }
            if(!hasGold||amounts.Count==0)throw new InvalidDataException("Texture gold and material cost is missing");
            var substitutions=ImmutableArray.CreateBuilder<LocalEquipmentTextureSubstitution>();
            if(client110Cost)
            {
                string changeRaw=CommerceResourceTexts.Block(block,"change material").Trim();
                if(changeRaw.Length>0)
                {
                    var ch=Numbers(changeRaw);
                    if(ch.Length%3!=0)throw new InvalidDataException("Texture change material triples are incomplete");
                    for(int i=0;i<ch.Length;i+=3)
                    {
                        int slotIdx=(int)ch[i];
                        uint replaceId=ch[i+1],replaceCount=ch[i+2];
                        if(slotIdx>=0&&slotIdx<slotMaterialIds.Count&&slotMaterialIds[slotIdx]!=0&&replaceId!=0&&replaceCount is >0 and <=int.MaxValue)
                            substitutions.Add(new(slotMaterialIds[slotIdx],replaceId,replaceCount));
                    }
                }
            }
            costs.Add((byte)texture[0],new(gold,amounts.ToImmutable(),hash){Substitutions=substitutions.ToImmutable()});
        }
        if(costs.Count!=5)throw new InvalidDataException("Texture resource requires all five texture costs");
        // Retain known informational lists without interpreting them as payment
        // or authorization; the NPC role and current visible scene own access.
        var remaining=Regex.Replace(text,@"(?ims)^\[(group|cost)\]\s*.*?^\[/\1\][ \t]*$","");
        foreach(string name in new[]{"origin list","texture shop list"})
            remaining=Regex.Replace(remaining,@"(?ims)^\["+name+@"\]\s*.*?^\[/"+name+@"\][ \t]*$","");
        if(remaining.Trim().Length!=0)throw new InvalidDataException("Texture resource contains unsupported or unmatched fields");
        return(groups.ToImmutable(),costs.ToImmutable());
    }
}

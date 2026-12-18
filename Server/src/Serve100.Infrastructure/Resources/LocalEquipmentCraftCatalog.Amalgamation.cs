using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog : ILocalAmalgamationCatalog
{
    private const string AmalgamationRulesPath="etc/equipmentupgradesystem.etc";
    private sealed record AmalgamationRecipe(LocalAmalgamationQuote Quote,ImmutableHashSet<int> Rarities,
        int MinimumLevel,int MaximumLevel);
    private ImmutableDictionary<uint,AmalgamationRecipe>? _amalgamationRecipes;
    private ImmutableHashSet<uint> _amalgamationSources=ImmutableHashSet<uint>.Empty;
    // Separation can return a consumed source after restart, with no donor left in saved inventory.
    private IEnumerable<uint> AmalgamationMaterialIds=>_amalgamationRecipes?.SelectMany(row=>
        row.Value.Quote.Materials.Keys.Append(row.Key).Append(row.Value.Quote.RerollMaterialId))
        .Where(id=>id!=0).Distinct()??[];

    // The altar lists exactly these ordinary boxes. The quality catalog prepares both item templates at startup.
    public bool IsAmalgamationRerollBox(uint templateId)=>templateId is 15 or 897;

    public LocalAmalgamationQuote QuoteAmalgamation(uint sourceTemplate,uint targetTemplate)
    {
        var recipes=_amalgamationRecipes;
        if(recipes is null||!recipes.TryGetValue(sourceTemplate,out var recipe)||_amalgamationSources.Contains(targetTemplate)
            ||FindEquipment(targetTemplate) is not {} target||!recipe.Rarities.Contains(target.Rarity)
            ||target.MinimumLevel<recipe.MinimumLevel||target.MinimumLevel>recipe.MaximumLevel)
            throw new InvalidDataException("Equipment is ineligible for this amalgamation recipe");
        if(recipe.Quote.Group==1)
        {
            if(target.EquipmentType!="[weapon]"||!target.SupportsSirocoScent)
                throw new InvalidDataException("Weapon does not declare both Siroco scent option lists");
        }
        else if(FindEquipment(sourceTemplate) is not {} donor||donor.TargetEquipmentSlot!=target.TargetEquipmentSlot
            ||target.TargetEquipmentSlot is >=14 and <=18&&(donor.ArmorMaterial is null||donor.ArmorMaterial!=target.ArmorMaterial))
            throw new InvalidDataException("Fusion equipment needs the same slot and armor material");
        return recipe.Quote;
    }

    private static bool SupportsSirocoScent(string text)
    {
        // An unsupported scent definition must not disable ordinary reinforcement or forging.
        try
        {
            var script=CraftScript(text);
            return script.Section("custom ability type")=="`amalgamation enchant`"&&script.Section("custom ability count")=="2"
                &&CraftTokens(script.Section("custom ability info list")).SequenceEqual(new[]{"1","2"});
        }
        catch(InvalidDataException){return false;}
    }

    private void PrepareAmalgamationRules()
    {
        if(_amalgamationRecipes is not null)return;
        if(_resources.OptionalText(AmalgamationRulesPath) is not {} text)
        {_amalgamationRecipes=ImmutableDictionary<uint,AmalgamationRecipe>.Empty;return;}
        var script=CraftScript(text);
        var hashes=new List<string>{_resources.Hash(AmalgamationRulesPath)};
        var (first,second)=ReadScentPools(hashes);
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n',hashes))));
        var reroll=ReadScentRerollMaterial(hash);
        var groups=new Dictionary<byte,AmalgamationRecipe>();
        foreach(var fields in SelectionContainers(script.Fields,"amalgamation group",false))
        {
            byte group=(byte)CraftInt(SelectionField(fields,"index"),byte.MaxValue);
            if(group is not (1 or 2 or 4))continue;
            string[] shape=["index","need item","/need item","designate item rarity","/designate item rarity",
                "designate item level","/designate item level"];
            var expected=group==1?shape.Concat(["designate item equip type","/designate item equip type","ban transport"])
                :shape.Append("ban transport");
            if(!fields.Select(field=>field.Name).SequenceEqual(expected)||fields[^1].Value.Length!=0
                ||fields.Any(f=>f.Name.StartsWith('/')&&f.Value.Length!=0)
                ||group==1&&SelectionField(fields,"designate item equip type")!="`[weapon]`")
                throw new InvalidDataException("Unsupported amalgamation group rules");
            uint[] payment=GiftResourceScript.Integers(SelectionField(fields,"need item"));
            var materials=ImmutableDictionary.CreateBuilder<uint,uint>();
            if(payment.Length%2!=0)throw new InvalidDataException("Incomplete amalgamation cost");
            for(int n=0;n<payment.Length;n+=2)
                if(payment[n]==0||payment[n+1] is 0 or >int.MaxValue||!materials.TryAdd(payment[n],payment[n+1]))
                    throw new InvalidDataException("Amalgamation material or quantity is invalid");
            string[] levels=CraftTokens(SelectionField(fields,"designate item level"));
            if(levels.Length!=2)throw new InvalidDataException("Amalgamation level range is incomplete");
            int minimum=CraftInt(levels[0],100),maximum=CraftInt(levels[1],100);
            var rarities=CraftTokens(SelectionField(fields,"designate item rarity")).Select(n=>CraftInt(n,7)).ToImmutableHashSet();
            if(minimum==0||minimum>maximum||rarities.Count==0||!groups.TryAdd(group,
                new(new(group,materials.ToImmutable(),group==1?first:[],group==1?second:[],hash)
                    {RerollMaterialId=group==1?reroll.Id:0,RerollMaterialCount=group==1?reroll.Count:0,
                        RerollResourceHash=group==1?reroll.Hash:null},
                    rarities,minimum,maximum)))
                throw new InvalidDataException("Amalgamation group eligibility is invalid or duplicated");
        }
        var recipes=ImmutableDictionary.CreateBuilder<uint,AmalgamationRecipe>();
        var films=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<byte>>();
        var sources=ImmutableHashSet.CreateBuilder<uint>();
        foreach(var (id,group) in ReadAmalgamationRegistrations(script))
        {
            if(group is not (1 or 2 or 4))continue;
            sources.Add(id); // A disabled donor recipe must never turn that donor into an ordinary target.
            if(!groups.TryGetValue((byte)group,out var recipe)||group==1&&id!=10316033)
                throw new InvalidDataException("Unrecognized amalgamation source or group");
            if(group==4)
            {
                var film=PrepareOzmaFilm(id);
                if(film is null)continue; // A missing option/import closes only this source recipe.
                films.Add(id,film.Options);
                recipe=recipe with {Quote=recipe.Quote with {ResourceHash=CraftHash(recipe.Quote.ResourceHash,film.ResourceHash)}};
            }
            recipes.Add(id,recipe);
        }
        _ozmaFilmOptions=films.ToImmutable();
        _amalgamationSources=sources.ToImmutable();
        _amalgamationRecipes=recipes.ToImmutable();
    }

    private static IEnumerable<(uint Id,uint Group)> ReadAmalgamationRegistrations(GiftResourceScript script)
    {
        uint[] values=GiftResourceScript.Integers(CraftField(script,"amalgamation item list"));
        if(values.Length%2!=0)throw new InvalidDataException("Incomplete amalgamation source registration");
        var seen=new HashSet<uint>();
        for(int i=0;i<values.Length;i+=2)
        {
            uint id=values[i];
            if(id==0||!seen.Add(id))throw new InvalidDataException("Invalid or duplicate amalgamation source");
            yield return (id,values[i+1]);
        }
    }

    private (uint Id,uint Count,string? Hash) ReadScentRerollMaterial(string recipeHash)
    {
        // Installing or rerolling scent uses the same option pools; only the altar's reroll needs this material.
        const string path="etc/customability/amalgamationenchant.etc";
        try
        {
            if(_resources.OptionalText(path) is not {} text)return default;
            var script=CraftScript(text);
            uint[] cost=GiftResourceScript.Integers(CraftField(script,"material"));
            if(CraftField(script,"custom ability type")!="`amalgamation enchant`"||cost is not [>0,>0 and <=int.MaxValue]
                ||_resources.TryResolve("stackable",cost[0]) is not {} materialPath||_resources.OptionalText(materialPath) is null)
                return default;
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(recipeHash+"\n"+_resources.Hash(path))));
            return(cost[0],cost[1],hash);
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException){return default;}
    }

    private (ImmutableArray<LocalAmalgamationAffix>,ImmutableArray<LocalAmalgamationAffix>) ReadScentPools(List<string> hashes)
    {
        const string directory="etc/customability/",index=directory+"amalgamationenchant.lst";
        var lists=SelectionReadList(_resources.Text(index),directory,byte.MaxValue);
        hashes.Add(_resources.Hash(index));
        ImmutableArray<LocalAmalgamationAffix> ReadPool(int key)
        {
            if(!lists.TryGetValue(key,out var path))throw new InvalidDataException("Siroco enchant option list is absent");
            var options=SelectionReadList(_resources.Text(path),directory+"amalgamationenchant/",byte.MaxValue);
            hashes.Add(_resources.Hash(path));
            var pool=ImmutableArray.CreateBuilder<LocalAmalgamationAffix>();
            foreach(var (id,option) in options.OrderBy(entry=>entry.Key))
            {
                var resource=CraftScript(_resources.Text(option));
                int weight=CraftScalar(resource,"rate",1_000_000);
                if(weight==0)throw new InvalidDataException("Siroco enchant option weight is zero");
                pool.Add(new((byte)id,weight));
                hashes.Add(_resources.Hash(option));
            }
            return pool.ToImmutable();
        }
        return(ReadPool(1),ReadPool(2));
    }
}

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<uint,LocalEquipmentMaterialDefinition> _equipmentMaterials=[];
    private readonly ConcurrentDictionary<uint,ImmutableArray<(uint Material,uint Count)>> _client110EquipmentMaterials=[];
    private readonly object _client110OptionMaterialGate=new();
    private HashSet<(ushort OptionId,uint Material,uint Count)>? _client110OptionMaterials;

    private sealed record CachedClient110OptionMaterialEntry(ushort OptionId,uint Material,uint Count);
    private sealed record CachedClient110OptionMaterials(CachedClient110OptionMaterialEntry[] Entries);

    public bool IsClient110EquipmentMaterials=>_resources.BudgetPolicy.IsClient110;
    public LocalEquipmentMaterialDefinition? FindEquipmentMaterial(uint template)
    {Ready();return _equipmentMaterials.GetValueOrDefault(template);}

    public bool AllowsClient110EquipmentMaterial(uint template,uint material,uint count)
    {
        if(!_resources.BudgetPolicy.IsClient110||template==0||material==0||count is 0 or >100)return false;
        var costs=_client110EquipmentMaterials.GetOrAdd(template,ReadClient110EquipmentMaterials);
        foreach(var entry in costs)
            if(entry.Material==material&&entry.Count==count)return true;
        return false;
    }

    private ImmutableArray<(uint Material,uint Count)> ReadClient110EquipmentMaterials(uint template)
    {
        if(_resources.TryResolve("equipment",template) is not {} path)return [];
        if(_resources.OptionalText(path) is not {} text||!text.Contains("consume item",StringComparison.OrdinalIgnoreCase))return [];
        var result=ImmutableArray.CreateBuilder<(uint,uint)>();
        var seen=new HashSet<(uint,uint)>();
        bool insideThen=false;
        foreach(var field in new GiftResourceScript(text).Fields)
        {
            if(field.Name=="then")insideThen=true;
            else if(field.Name=="/then")insideThen=false;
            else if(insideThen&&field.Name=="consume item")
            {
                var tokens=field.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(tokens.Length==2
                    &&uint.TryParse(tokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint material)
                    &&uint.TryParse(tokens[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                    &&count is >0 and <=100
                    &&LocalSharedMaterialRules.TrySlot(material,out _)
                    &&seen.Add((material,count)))
                {
                    result.Add((material,count));
                }
            }
        }
        return result.ToImmutable();
    }

    public bool AllowsEquipmentOptionMaterial(ushort optionId,uint material,uint count)
    {
        if(!_resources.BudgetPolicy.IsClient110||optionId==0||material==0||count is 0 or >100)return false;
        return EnsureClient110OptionMaterials().Contains((optionId,material,count));
    }

    private HashSet<(ushort OptionId,uint Material,uint Count)> EnsureClient110OptionMaterials()
    {
        if(_client110OptionMaterials is {} existing)return existing;
        lock(_client110OptionMaterialGate)
        {
            if(_client110OptionMaterials is {} loaded)return loaded;
            var cached=_resources.Cached("commerce-110-option-materials-v1","all",ReadClient110OptionMaterials);
            var set=new HashSet<(ushort OptionId,uint Material,uint Count)>(cached.Entries.Length);
            foreach(var entry in cached.Entries)set.Add((entry.OptionId,entry.Material,entry.Count));
            _client110OptionMaterials=set;
            return set;
        }
    }

    private CachedClient110OptionMaterials ReadClient110OptionMaterials()
    {
        const string listPath="etc/newrandomoption/newrandomoption.lst";
        if(_resources.OptionalText(listPath) is not {} listText)return new([]);
        var entries=new List<CachedClient110OptionMaterialEntry>();
        var seen=new HashSet<(ushort,uint,uint)>();
        foreach(Match row in Regex.Matches(listText,@"(\d+)\s+`([^`]+)`"))
        {
            if(!ushort.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort optionId)||optionId==0)continue;
            string rel=row.Groups[2].Value.Replace('\\','/').TrimStart('/');
            string path=rel.StartsWith("etc/",StringComparison.OrdinalIgnoreCase)?rel:"etc/newrandomoption/"+rel;
            if(_resources.OptionalText(path) is not {} text||!text.Contains("consume item",StringComparison.OrdinalIgnoreCase))continue;
            bool insideThen=false;
            foreach(var field in new GiftResourceScript(text).Fields)
            {
                if(field.Name=="then")insideThen=true;
                else if(field.Name=="/then")insideThen=false;
                else if(insideThen&&field.Name=="consume item")
                {
                    var tokens=field.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    if(tokens.Length==2
                        &&uint.TryParse(tokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint material)
                        &&uint.TryParse(tokens[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                        &&count is >0 and <=100
                        &&LocalSharedMaterialRules.TrySlot(material,out _)
                        &&seen.Add((optionId,material,count)))
                    {
                        entries.Add(new(optionId,material,count));
                    }
                }
            }
        }
        return new(entries.ToArray());
    }

    private static LocalEquipmentMaterialDefinition? ParseEquipmentMaterial(ResourceItemFacts facts)
    {
        if(!facts.Equipment)return null;
        bool inside=false,self=false,found=false;int targets=0,costs=0;
        foreach(var field in facts.Script.Fields)
        {
            if(field.Name=="then")
            {if(inside)return null;inside=true;self=false;targets=0;costs=0;}
            else if(field.Name=="/then")
            {if(!inside||costs>0&&(!self||targets!=1))return null;inside=false;}
            else if(inside&&field.Name=="target")
            {
                targets++;
                self=field.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).SequenceEqual(new[]{"`myself`","-1"});
            }
            else if(field.Name=="consume item")
            {
                if(!inside||++costs!=1||!field.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).SequenceEqual(new[]{"3037","1"}))return null;
                found=true;
            }
        }
        return !inside&&found?new(facts.Id,facts.Hash,3037,1):null;
    }
}

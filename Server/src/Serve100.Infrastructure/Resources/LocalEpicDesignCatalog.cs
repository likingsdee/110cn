using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalEpicDesignCatalog(PvfResourceProvider provider):ILocalEpicDesignCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalEpicDesignDefinition> _sources=[];
    private readonly Dictionary<uint,LocalEpicDesignTarget> _targets=[];
    public LocalEpicDesignDefinition? Source(uint id){lock(_gate)return _sources.GetValueOrDefault(id);}
    public LocalEpicDesignTarget? Target(uint id){lock(_gate)return _targets.GetValueOrDefault(id);}
    public void Prepare(uint source,uint input)
    {
        lock(_gate)
        {
            var definition=PrepareSource(source);
            if(!definition.Replacements.TryGetValue(input,out uint output))throw new InvalidDataException("Epic design does not list the selected equipment");
            PrepareTargets([input,output]);
        }
    }
    public LocalEpicDesignDefinition PrepareAll(uint source)
    {
        lock(_gate)
        {
            var definition=PrepareSource(source);PrepareTargets(definition.Replacements.Keys.Concat(definition.Replacements.Values));return definition;
        }
    }
    private LocalEpicDesignDefinition PrepareSource(uint source)
    {
        if(_sources.TryGetValue(source,out var definition))return definition;
        if(_sources.Count>=4096)throw new InvalidDataException("Epic design source catalog exceeds its bound");
        string path=_resources.Resolve("stackable",source);definition=ParseSource(source,_resources.Text(path),_resources.Hash(path),_resources.BudgetPolicy.IsClient110);
        _sources.Add(source,definition);return definition;
    }
    private void PrepareTargets(IEnumerable<uint> ids)
    {
        foreach(uint id in ids.Distinct())
        {
            if(_targets.ContainsKey(id))continue;
            if(_targets.Count>=32768)throw new InvalidDataException("Epic design target catalog exceeds its bound");
            string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
            _targets.Add(id,ParseTarget(id,text,_resources.Hash(path),tokens,_resources.BudgetPolicy.IsClient110));
        }
    }
    public static LocalEpicDesignDefinition ParseSource(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        if(!LocalPvfActionSourceAcquisition.RequireMetadata(script,id,isClient110))throw new InvalidDataException("Epic design action acquisition metadata is absent");
        const string prefix="`[equipment item period change]`";
        string action=script.Section("action type");
        if(!action.StartsWith(prefix+" ",StringComparison.Ordinal))throw new InvalidDataException("Epic design source action differs");
        uint[] pairs=GiftResourceScript.Integers(action[prefix.Length..].Trim());
        if(pairs.Length==0||pairs.Length%2!=0)throw new InvalidDataException("Epic design requires complete replacement pairs");
        var map=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<pairs.Length;i+=2)
        {
            if(pairs[i]==pairs[i+1]||map.TryGetValue(pairs[i],out uint old)&&old!=pairs[i+1])
                throw new InvalidDataException("Epic design replacement is conflicting or unchanged");
            map[pairs[i]]=pairs[i+1];
        }
        var source=isClient110
            ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,text,hash,isClient110:true)
            :LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        return new(source,map.ToImmutable(),pairs.Length/2);
    }
    public static LocalEpicDesignTarget ParseTarget(uint id,string text,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens=null,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        var template=isClient110
            ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,true,text,hash,tokens,isClient110:true)
            :LocalPvfGiftItemTemplates.Parse(id,true,text,hash,tokens);
        if(template.Kind!=LocalItemKind.Equipment||!template.WornSlotIsNative||template.WornSlot is <14 or >25 or 24
            ||script.Section("attach type") is not ("`[trade]`" or "`[sealing]`" or "`[sealing trade]`" or "`[account]`" or "`[free]`"))
            throw new InvalidDataException("Epic design target is not ordinary same-owner equipment");
        return new(template,script.Section("attach type"));
    }
}

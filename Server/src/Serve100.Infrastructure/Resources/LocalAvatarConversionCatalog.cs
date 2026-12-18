using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarConversionCatalog(PvfResourceProvider provider):ILocalAvatarConversionCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalAvatarConversionDefinition> _sources=[];
    private readonly Dictionary<uint,LocalAvatarConversionTarget> _targets=[];
    private ImmutableDictionary<int,ImmutableDictionary<uint,uint>>? _referenceGroups;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _cases;
    public LocalAvatarConversionDefinition? GetConversion(uint id){lock(_gate)return _sources.GetValueOrDefault(id);}
    public LocalAvatarConversionTarget? GetTarget(uint id){lock(_gate)return _targets.GetValueOrDefault(id);}
    public void Prepare(uint source,uint input)
    {
        lock(_gate)
        {
            if(!_sources.TryGetValue(source,out var definition))
            {
                if(_sources.Count>=4096)throw new InvalidDataException("Conversion source catalog exceeds its bound");
                string path=_resources.Resolve("stackable",source),text=_resources.Text(path);
                definition=ParseSource(source,text,_resources.Hash(path),ResolveReferenceGroup);
                _sources.Add(source,definition);
            }
            if(!definition.Replacements.TryGetValue(input,out uint output))
                throw new InvalidDataException("This ticket does not list the selected avatar");
            foreach(uint id in new[]{input,output})
            {
                if(_targets.ContainsKey(id))continue;
                if(_targets.Count>=32768)throw new InvalidDataException("Conversion target catalog exceeds its bound");
                _cases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
                var product=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path),4,cases:_cases);
                byte grade=byte.Parse(new GiftResourceScript(text).Section("grade"),System.Globalization.CultureInfo.InvariantCulture);
                _targets.Add(id,new(product.Template,grade,LocalAvatarCloneCatalog.Parse(id,text,_resources.Hash(path)).IsClone));
            }
        }
    }
    private ImmutableDictionary<uint,uint>? ResolveReferenceGroup(int groupIndex)
    {
        if(_referenceGroups is null)
        {
            string? text=_resources.OptionalText("etc/changeavatarreference.etc");
            _referenceGroups=text is null
                ?ImmutableDictionary<int,ImmutableDictionary<uint,uint>>.Empty
                :ParseReferenceTable(text);
        }
        return _referenceGroups.GetValueOrDefault(groupIndex);
    }
    public static ImmutableDictionary<int,ImmutableDictionary<uint,uint>> ParseReferenceTable(string text)
    {
        var result=ImmutableDictionary.CreateBuilder<int,ImmutableDictionary<uint,uint>>();
        string normalized=text.Replace("\r\n","\n");
        // 原版 110CN etc/changeavatarreference.etc 第 6 组缺少 [/group] 闭合标记，按 [group] 切块解析。
        foreach(string part in Regex.Split(normalized,@"(?m)^\[group\]\s*$").Skip(1))
        {
            var actionMatch=Regex.Match(part,@"\[action type\]\s*([^\r\n]+)",RegexOptions.CultureInvariant);
            var indexMatch=Regex.Match(part,@"\[group index\]\s*(\d+)",RegexOptions.CultureInvariant);
            var listMatch=Regex.Match(part,@"(?s)\[change list\]\s*(.*?)\[/change list\]",RegexOptions.CultureInvariant);
            if(!actionMatch.Success||actionMatch.Groups[1].Value.Trim()!="`[change avatar]`"
                ||!indexMatch.Success||!listMatch.Success)
                continue;
            if(!int.TryParse(indexMatch.Groups[1].Value,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int groupIndex)||groupIndex<=0)
                continue;
            var values=Regex.Matches(listMatch.Groups[1].Value,@"[+-]?\d+").Select(m=>uint.Parse(m.Value,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if(values.Length==0||values.Length%4!=0)continue;
            var limMatch=Regex.Match(part,@"(?s)\[stackable action limit indexes\]\s*(.*?)\[/stackable action limit indexes\]",RegexOptions.CultureInvariant);
            var limits=limMatch.Success&&!string.IsNullOrWhiteSpace(limMatch.Groups[1].Value)
                ?Regex.Matches(limMatch.Groups[1].Value,@"\d+").Select(m=>uint.Parse(m.Value,System.Globalization.CultureInfo.InvariantCulture)).ToHashSet()
                :null;
            var map=ImmutableDictionary.CreateBuilder<uint,uint>();
            for(int i=0;i<values.Length;i+=4)
            {
                if(values[i]==0||values[i+1]==0||values[i+2]!=0||values[i+3]!=5)continue;
                if(limits is null||limits.Contains(values[i]))map[values[i]]=values[i+1];
            }
            if(map.Count>0)result[groupIndex]=map.ToImmutable();
        }
        return result.ToImmutable();
    }
    public static LocalAvatarConversionDefinition ParseSource(uint id,string text,string hash,Func<int,ImmutableDictionary<uint,uint>?>? resolveReferenceGroup=null)
    {
        var script=new GiftResourceScript(text);
        // Validate the complete action/acquisition grammar, including duplicated
        // blocks and action-limit indexes. No item-ID allowlist is shared across variants.
        if(!LocalPvfActionSourceAcquisition.RequireMetadata(script))
            throw new InvalidDataException("Conversion action metadata is unavailable");
        string action=script.Section("action type");
        const string prefix="`[change avatar]`";
        if(!action.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidDataException("Conversion action differs");
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(source.Kind!=LocalItemKind.Stackable||source.FirstBagSlot!=65)
            throw new InvalidDataException("Conversion source acquisition differs");
        if(LocalPvfActionSourceAcquisition.TryReadChangeAvatarReferenceGroup(script) is {} groupIndex)
        {
            var groupMap=resolveReferenceGroup?.Invoke(groupIndex)
                ??throw new InvalidDataException($"Conversion reference group {groupIndex} is unavailable");
            return new(source,groupMap){AllowsGradeUpgrade=true};
        }
        var values=Regex.Matches(action[prefix.Length..],@"[+-]?\d+").Select(m=>uint.Parse(m.Value,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var mappings=ImmutableDictionary.CreateBuilder<uint,uint>();
        var limitText=script.Section("stackable action limit indexes");
        var limits=limitText.Length==0?null:GiftResourceScript.Integers(limitText).ToHashSet();
        for(int i=0;i<values.Length;i+=4)
            if(limits is null||limits.Contains(values[i]))mappings.Add(values[i],values[i+1]);
        return new(source,mappings.ToImmutable());
    }
}

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen PVF definitions for native talisman reconfiguration sources (with 110CN dynamic resolution).</summary>
public sealed class LocalRuneReconfigurationCatalog(PvfResourceProvider provider):ILocalRuneReconfigurationCatalog
{
    public static readonly uint[] SourceIds=[10317421,490020876,490709409];
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly bool _isClient110=provider.BudgetPolicy.IsClient110;
    private ImmutableDictionary<uint,LocalItemTemplate> _sources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private readonly ConcurrentDictionary<uint,LocalItemTemplate?> _dynamic110=new();
    public LocalItemTemplate? GetSource(uint template)
    {
        if(_sources.TryGetValue(template,out var found))return found;
        if(!_isClient110)return null;
        return _dynamic110.GetOrAdd(template,TryResolveClient110Source);
    }
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_sources.Values;
    public int Prepare()
    {
        var next=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in SourceIds)
        {
            string path=_resources.Resolve("stackable",id);
            next[id]=ParseSource(id,_resources.Text(path),_resources.Hash(path),_isClient110);
        }
        _sources=next.ToImmutable();
        _dynamic110.Clear();
        return _sources.Count;
    }
    private LocalItemTemplate? TryResolveClient110Source(uint id)
    {
        if(_resources.TryResolve("stackable",id) is not {} path)return null;
        try
        {
            var template=ParseSource(id,_resources.Text(path),_resources.Hash(path),isClient110:true);
            return LocalItemRules.ValidTemplate(template)?template:null;
        }
        catch(Exception ex) when (ex is InvalidDataException or FileNotFoundException or KeyNotFoundException)
        {
            return null;
        }
    }
    public static LocalItemTemplate ParseSource(uint id,string definition,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(definition);
        if(script.Section("stackable type")!="`[town and dungeon]` 0"
            ||script.Section("action type")!="`[change rune type]` 0 0"
            ||script.Fields.Count(field=>field.Name=="stackable type")!=1
            ||script.Fields.Count(field=>field.Name=="action type")!=1)
            throw new InvalidDataException("Talisman reconfiguration source has a different native action");
        return isClient110
            ? LocalPvfItemTemplates.ParseGm(id,false,definition,hash)??LocalPvfGiftItemTemplates.Parse(id,false,definition,hash)
            : LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
    }
}

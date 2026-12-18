using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalWeiyangCompassBoxResourceText(string Path,string Text,string Hash);

/// <summary>Matched graded/range compass boxes. Ordinary gifts and shops retain source acquisition ownership.</summary>
public sealed class LocalWeiyangCompassBoxCatalog:ILocalWeiyangCompassBoxCatalog
{
    private readonly Func<uint,LocalWeiyangCompassBoxResourceText> _read;
    private readonly ILocalWeiyangAssetCatalog _templates;
    private readonly ILocalWeiyangDungeonCatalog _dungeons;
    private readonly bool _allowDynamicClient110Boxes;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalWeiyangCompassBoxDefinition>? _snapshot;
    private readonly ConcurrentDictionary<uint,LocalWeiyangCompassBoxDefinition?> _dynamicCache=new();
    public static ImmutableArray<uint> TemplateIds=>LocalWeiyangCompassBoxRules.TemplateIds;
    public LocalWeiyangCompassBoxCatalog(PvfResourceProvider provider,ILocalWeiyangAssetCatalog templates,ILocalWeiyangDungeonCatalog dungeons)
        :this(id=>
        {
            var index=provider.ReadCommerceIndex("stackable");
            if(!index.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Compass box is absent from the stackable index");
            return new(path,provider.ReadText(path,64*1024),Convert.ToHexString(SHA256.HashData(provider.Read(path,64*1024))));
        },templates,dungeons,provider.BudgetPolicy.IsClient110){}
    public LocalWeiyangCompassBoxCatalog(Func<uint,LocalWeiyangCompassBoxResourceText> read,
        ILocalWeiyangAssetCatalog templates,ILocalWeiyangDungeonCatalog dungeons,bool allowDynamicClient110Boxes=false)
    {_read=read??throw new ArgumentNullException(nameof(read));_templates=templates;_dungeons=dungeons;_allowDynamicClient110Boxes=allowDynamicClient110Boxes;}
    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return _snapshot.Count;
            var next=ImmutableDictionary.CreateBuilder<uint,LocalWeiyangCompassBoxDefinition>();
            foreach(uint id in TemplateIds)next.Add(id,Parse(id,_read(id),_templates,_dungeons));
            Volatile.Write(ref _snapshot,next.ToImmutable());return next.Count;
        }
    }
    public LocalWeiyangCompassBoxDefinition? GetBox(uint template)
    {
        var prepared=Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Compass boxes have not been prepared");
        if(prepared.TryGetValue(template,out var found))return found;
        if(!_allowDynamicClient110Boxes)return null;
        return _dynamicCache.GetOrAdd(template,TryParseDynamic);
    }
    private LocalWeiyangCompassBoxDefinition? TryParseDynamic(uint id)
    {
        try
        {
            var source=_read(id);
            if(!source.Text.Contains("[booster info]",StringComparison.OrdinalIgnoreCase))return null;
            return Parse(id,source,_templates,_dungeons,allowExtended:true);
        }
        catch(InvalidDataException){return null;}
        catch(FileNotFoundException){return null;}
    }
    public static LocalWeiyangCompassBoxDefinition Parse(uint id,LocalWeiyangCompassBoxResourceText source,
        ILocalWeiyangAssetCatalog templates,ILocalWeiyangDungeonCatalog dungeons,bool allowExtended=false)
    {
        if((!allowExtended&&!LocalWeiyangCompassBoxRules.Owns(id))||source.Path.Length==0||!source.Path.Replace('\\','/').StartsWith("stackable/",StringComparison.OrdinalIgnoreCase)
            ||source.Text.Length>64*1024||source.Hash is not {Length:64}||!source.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Compass box resource identity is invalid");
        var template=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,source.Text,source.Hash,isClient110:allowExtended);
        var definition=LocalPvfGiftBoxCatalog.Parse(template,source.Text,(target,count,reason)=>
        {
            if(reason is not null)throw new InvalidDataException(reason);
            var item=templates.Get(target);var compass=dungeons.GetCompassTemplate(target);
            if(count!=1||item is not {Kind:LocalItemKind.WeiyangCompass,Weiyang:{Floor:>=1 and <=18}}
                ||!LocalWeiyangAssetRules.ValidTemplate(item)||compass is not {Floor:>=1 and <=18,StackLimit:1}
                ||compass.Floor!=item.Weiyang.Floor
                ||compass.Source.Sha256!=item.ResourceHash||compass.DungeonId!=item.Weiyang.DungeonId)
                throw new InvalidDataException("Compass box result requires its complete registered instance");
            return new(target,count,item){AttachType=LocalWeiyangCompassBoxRules.RewardAttachType(item)};
        },resolveSpecial:null,isClient110:allowExtended);
        if(!definition.RandomUse||definition.RequestOpcode!=160||definition.RandomPools.IsDefaultOrEmpty
            ||definition.Usage is not null||definition.UsableFrom is not null||definition.MaximumLevel!=255
            ||definition.SetDisjointInstanceType||definition.SetEpicExchangeInstanceType||definition.SetBanTransportStone)
            throw new InvalidDataException("Compass box requires its complete random pool and supported source use");
        return LocalWeiyangCompassBoxRules.ValidateDefinition(id,new(source.Path,source.Hash,definition),allowExtended);
    }
}

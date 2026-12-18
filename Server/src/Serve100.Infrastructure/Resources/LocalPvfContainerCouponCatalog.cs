using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfContainerCouponCatalog:ILocalContainerCouponCatalog
{
    // Matched registered stackable index: 41 inventory and 22 personal-cargo actions.
    public static ImmutableArray<uint> SourceIds {get;}=
    [10149709,10152156,10152158,10157925,10159825,10164965,2660237,2660417,10007903,10008055,
     490704516,490705127,490705128,490705695,490705696,490706543,490706544,490707055,490707056,
     490707383,490707491,490707734,490707737,490708957,490708960,490709106,490709307,490709309,
     490709471,490709474,490709683,10092474,10093791,490001934,490002122,490002123,10302218,
     490006980,490013842,490014422,490016592,490016927,490017198,10313712,490017739,490018087,
     10314763,490018853,490019000,490019490,490020053,490020182,490020582,490020816,490021480,
     490021862,490022521,490022589,10318918,490022725,490023078,490023311,10320798];
    private readonly CommerceResourceTexts _resources;
    private readonly bool _isClient110;
    private ImmutableDictionary<uint,LocalContainerCouponSource> _sources=ImmutableDictionary<uint,LocalContainerCouponSource>.Empty;
    private readonly ConcurrentDictionary<uint,LocalContainerCouponSource?> _dynamic110=new();
    public ImmutableDictionary<uint,string> Unsupported {get;private set;}=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfContainerCouponCatalog(PvfResourceProvider provider)
    {
        _resources=new(provider);
        _isClient110=provider.BudgetPolicy.IsClient110;
    }
    public IEnumerable<LocalItemTemplate> Templates=>_sources.Values.Select(x=>x.Template);
    public LocalContainerCouponSource? Source(uint id)
    {
        if(_sources.TryGetValue(id,out var found))return found;
        if(!_isClient110)return null;
        return _dynamic110.GetOrAdd(id,TryResolveClient110Source);
    }
    public void Prepare()
    {
        var sources=ImmutableDictionary.CreateBuilder<uint,LocalContainerCouponSource>();
        var rejected=ImmutableDictionary.CreateBuilder<uint,string>();
        foreach(uint id in SourceIds)
        {
            try
            {
                string path=_resources.Resolve("stackable",id);
                sources.Add(id,Parse(id,_resources.Text(path),_resources.Hash(path),_isClient110));
            }
            catch(Exception ex) when (ex is InvalidDataException or FileNotFoundException or KeyNotFoundException)
            {
                rejected.Add(id,ex.Message);
            }
        }
        _sources=sources.ToImmutable();Unsupported=rejected.ToImmutable();
        _dynamic110.Clear();
    }
    private LocalContainerCouponSource? TryResolveClient110Source(uint id)
    {
        try
        {
            string path=_resources.Resolve("stackable",id);
            return Parse(id,_resources.Text(path),_resources.Hash(path),isClient110:true);
        }
        catch(Exception ex) when (ex is InvalidDataException or FileNotFoundException or KeyNotFoundException)
        {
            return null;
        }
    }
    public static LocalContainerCouponSource Parse(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","icon","icon mark","icon marks","/icon marks","stackable type","move wav","stack limit","action type","/action type",
            "action usable place","/action usable place","expiration date","usable period","impossible contents","/impossible contents",
            "item category","/item category"];
        if((!isClient110 && script.Fields.Any(x=>!fields.Contains(x.Name,StringComparer.Ordinal)))
            ||script.Section("stackable type")!="`[etc]` 0"
            ||!script.Fields.Any(x=>x.Name=="/action type"))
            throw new InvalidDataException("Container coupon has unsupported complete source metadata");
        string action=script.Section("action type");
        bool cargo=action=="`[upgrade cargo]`";
        if(!cargo&&action!="`[upgrade inventory]`")throw new InvalidDataException("Container coupon action parameters are unsupported");
        var places=Regex.Matches(script.Section("action usable place"),@"`(\[[^`]+\])`",RegexOptions.CultureInvariant)
            .Select(m=>m.Groups[1].Value).ToArray();
        if(places.Length==0||places.Distinct().Count()!=places.Length
            ||(!isClient110 && (places.Any(p=>p is not ("[village]" or "[seria room]" or "[dont use assult]"))
                ||Regex.Replace(script.Section("action usable place"),@"`[^`]*`","").Trim().Length!=0)))
            throw new InvalidDataException("Container coupon has unsupported or missing use-place qualification");
        var template=isClient110
            ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,text,hash,isClient110:true)
            :LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120)
            throw new InvalidDataException("Container coupon requires a complete ordinary consumable instance");
        return new(template,cargo,places.Contains("[village]"),places.Contains("[seria room]"),places.Contains("[dont use assult]"));
    }
}

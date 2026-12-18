using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalBackgroundResources:ILocalBackgroundCatalog
{
    private readonly CommerceResourceTexts? _resources;
    private ImmutableHashSet<(byte Group,ushort Id)> _entries=[];
    private ImmutableDictionary<uint,LocalBackgroundSource> _sources=ImmutableDictionary<uint,LocalBackgroundSource>.Empty;
    public LocalBackgroundResources(PvfResourceProvider provider)=>_resources=new(provider);
    private LocalBackgroundResources(){}
    private ImmutableDictionary<uint,string> _unsupportedSources=ImmutableDictionary<uint,string>.Empty;
    public IReadOnlyDictionary<uint,string> UnsupportedSources=>_unsupportedSources;
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_sources.Values.Select(source=>source.Template);
    private readonly object _lazyGate=new();
    public bool Contains(byte group,ushort id)
    {
        EnsureEntriesLoaded();
        return _entries.Contains((group,id));
    }
    public LocalBackgroundSource? GetSource(uint id)
    {
        if(_sources.TryGetValue(id,out var found))return found;
        if(_resources is null||!_resources.BudgetPolicy.IsClient110)return null;
        lock(_lazyGate)
        {
            if(_sources.TryGetValue(id,out found))return found;
            EnsureEntriesLoaded();
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            try
            {
                string text=_resources.Text(path);
                if(!text.Contains("`[change bg select character]`",StringComparison.Ordinal))return null;
                var parsed=ParseSource(id,text,_resources.Hash(path),_entries,isClient110:true);
                _sources=_sources.SetItem(id,parsed);
                return parsed;
            }
            catch(InvalidDataException){return null;}
            catch(IOException){return null;}
        }
    }
    private void EnsureEntriesLoaded()
    {
        if(_entries.Count>0||_resources is null)return;
        lock(_lazyGate)
        {
            if(_entries.Count==0)
                _entries=ParseEntries(_resources.Text("etc/selectcharacterver2/selectcharacterver2_cn.etc"),_resources.BudgetPolicy.IsClient110);
        }
    }
    public int Prepare(IEnumerable<uint> roots)
    {
        if(_resources is null)throw new InvalidDataException("Synthetic background catalog is already frozen");
        if(_entries.Count==0)_entries=ParseEntries(_resources.Text("etc/selectcharacterver2/selectcharacterver2_cn.etc"),_resources.BudgetPolicy.IsClient110);
        uint[] ids=roots.Distinct().ToArray();if(ids.Length>32768)throw new InvalidDataException("Background root set exceeds its resource budget");
        var next=_sources.ToBuilder();
        var unsupported=ImmutableDictionary.CreateBuilder<uint,string>();
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        foreach(uint id in ids)
        {
            if(next.ContainsKey(id)||_resources.TryResolve("stackable",id) is not {} path)continue;
            string text=_resources.Text(path);if(!text.Contains("`[change bg select character]`",StringComparison.Ordinal))continue;
            string hash=_resources.Hash(path);
            try{next[id]=ParseSource(id,text,hash,_entries,isClient110);}
            catch(InvalidDataException error) when(isClient110){unsupported[id]=error.Message;}
        }
        _sources=next.ToImmutable();
        _unsupportedSources=_unsupportedSources.SetItems(unsupported);
        return _sources.Count;
    }
    public static LocalBackgroundResources Parse(string catalog,IReadOnlyDictionary<uint,(string Text,string Hash)> sources,bool isClient110=false)
    {
        var result=new LocalBackgroundResources{_entries=ParseEntries(catalog,isClient110)};
        result._sources=sources.ToImmutableDictionary(row=>row.Key,row=>ParseSource(row.Key,row.Value.Text,row.Value.Hash,result._entries,isClient110));return result;
    }
    private static ImmutableHashSet<(byte,ushort)> ParseEntries(string text,bool isClient110)
    {
        var entries=ImmutableHashSet.CreateBuilder<(byte,ushort)>();var fields=new GiftResourceScript(text).Fields;
        bool outer=false,groupOpen=false,imageOpen=false;byte group=255;ushort id=ushort.MaxValue;bool name=false,audio=false;
        bool justClosedImage=false;
        for(int i=0;i<fields.Count;i++)
        {
            var field=fields[i];
            // The CN table repeats an empty image terminator between two complete image entries.
            if(isClient110&&justClosedImage&&field.Name=="/image"&&field.Value.Length==0
                &&i+1<fields.Count&&fields[i+1].Name=="image")
            {
                justClosedImage=false;
                continue;
            }
            justClosedImage=false;
            switch(field.Name)
            {
                case "background image" when !outer&&entries.Count==0&&field.Value.Length==0:outer=true;break;
                case "group" when outer&&!groupOpen&&!imageOpen:
                    if(!byte.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out group)||group>1)throw new InvalidDataException("Background group is unsupported");groupOpen=true;break;
                case "image" when groupOpen&&!imageOpen:
                    if(!ushort.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out id)||id>short.MaxValue)throw new InvalidDataException("Background ID is unsupported");imageOpen=true;name=audio=false;break;
                case "name" when imageOpen&&!name:
                    if(!Regex.IsMatch(field.Value,@"^`[^`]+`$"))throw new InvalidDataException("Background name is invalid");name=true;break;
                case "audio tag" when imageOpen&&!audio:
                    if(!Regex.IsMatch(field.Value,@"^`[^`]+`$"))throw new InvalidDataException("Background audio is invalid");audio=true;break;
                case "/image" when imageOpen&&name&&audio&&field.Value.Length==0:
                    if(!entries.Add((group,id)))throw new InvalidDataException("Background catalog repeats an entry");imageOpen=false;justClosedImage=true;break;
                case "/group" when groupOpen&&!imageOpen&&field.Value.Length==0:groupOpen=false;break;
                case "/background image" when outer&&!groupOpen&&!imageOpen&&field.Value.Length==0:outer=false;break;
                default:throw new InvalidDataException("Background catalog has unsupported or unclosed metadata");
            }
        }
        var defaults=entries.Where(row=>row.Item1==0).Select(row=>row.Item2).Order().ToArray();
        if(outer||groupOpen||imageOpen||entries.Count>128||defaults.Length==0||!defaults.SequenceEqual(Enumerable.Range(0,defaults.Length).Select(i=>(ushort)i)))
            throw new InvalidDataException("Background default IDs must be a complete native zero-based catalog");
        return entries.ToImmutable();
    }
    private static LocalBackgroundSource ParseSource(uint id,string text,string hash,IReadOnlySet<(byte,ushort)> entries,bool isClient110)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["name","name2","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level","weight","icon","icon mark","icon marks","/icon marks","field image","stackable type","move wav","stack limit","expiration date","action type","/action type","action expiration info","action usable place","/action usable place","item category","/item category","need material","/need material","purchase limit","/purchase limit"];
        if(script.Fields.Any(field=>!allowed.Contains(field.Name,StringComparer.Ordinal))||script.Fields.GroupBy(field=>field.Name).Any(rows=>rows.Count()!=1))
            throw new InvalidDataException("Background token has unknown or repeated source metadata");
        var action=Regex.Match(script.Section("action type"),@"^`\[change bg select character\]`\s+1\s+(\d+)$");
        if(!action.Success||!ushort.TryParse(action.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort background)||!entries.Contains((1,background))
            ||script.Section("action expiration info")!="`[unlimit]`"||script.Section("stackable type")!="`[waste]` 0"
            ||script.Section("attach type")!="`[account]`"||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1")
            throw new InvalidDataException("Background token requires its complete permanent account action242 source");
        foreach(string tag in new[]{"action type","action usable place","usable job"})
        {
            var field=script.Fields.SingleOrDefault(field=>field.Name==tag);
            if(field is null||!script.Fields.Any(end=>end.Name=="/"+tag&&end.Start==field.End&&end.Value.Length==0))throw new InvalidDataException("Background source block is not closed");
        }
        string places=script.Section("action usable place");
        string placePattern=isClient110
            ?@"^`\[(?:village|seria room|dont use assult)\]`(?:\s+`\[(?:village|seria room|dont use assult)\]`)*$"
            :@"^`\[(?:village|seria room)\]`(?:\s+`\[(?:village|seria room)\]`)*$";
        if(!Regex.IsMatch(places,placePattern))throw new InvalidDataException("Background usable place is unsupported");
        var rows=Regex.Matches(places,@"`\[([^\]]+)\]`").Select(match=>match.Groups[1].Value).ToImmutableArray();
        if(rows.Distinct().Count()!=rows.Length)throw new InvalidDataException("Background usable place is repeated");
        var template=isClient110?LocalPvfGiftItemTemplates.ParseClient110Background(id,text,hash)
            :LocalPvfGiftItemTemplates.Parse(id,false,text,hash,shopProductSource:true);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.CashPackage)
            throw new InvalidDataException("Background source has no complete ordinary inventory template");
        return new(template,1,background,rows);
    }
}

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private LocalOculusBossEquipmentCatalog? _transformMythology;
    private ImmutableDictionary<uint,LocalMythologyTransformDefinition> _mythologyTransforms=ImmutableDictionary<uint,LocalMythologyTransformDefinition>.Empty;
    public void ConfigureMythologyTransform(LocalOculusBossEquipmentCatalog mythology)=>_transformMythology=mythology;
    public LocalMythologyTransformDefinition? FindMythologyTransform(uint source)=>_mythologyTransforms.GetValueOrDefault(source);
    private void PrepareMythologyTransforms(IEnumerable<uint> sources)
    {
        if(_transformMythology is null)return;
        foreach(uint id in sources)
        {
            if(_mythologyTransforms.ContainsKey(id)||_resources.TryResolve("stackable",id) is not {} path)continue;
            string text=_resources.Text(path);
            if(!text.Contains("`[transformation mythology]`",StringComparison.Ordinal))continue;
            var (source,groups)=ParseMythologyTransformSource(id,text,_resources.Hash(path));
            var products=ImmutableDictionary.CreateBuilder<uint,LocalMythologyTransformProduct>();
            foreach(uint target in groups.Keys.Concat(groups.Values.SelectMany(rows=>rows.Select(row=>row.TemplateId))).Distinct())
            {
                string targetPath=_resources.Resolve("equipment",target);
                var template=LocalPvfGiftItemTemplates.Parse(target,true,_resources.Text(targetPath),_resources.Hash(targetPath));
                var product=_transformMythology.MythologyTransformProduct(template)
                    ??throw new InvalidDataException("Mythology conversion dependency lacks its complete options");
                if(product.Template.Kind!=LocalItemKind.Equipment||product.Template.MinimumLevel!=100
                    ||product.Template.ResourceExpiration is not null||product.Template.RelativeLifetimeSeconds!=0
                    ||product.Template.DailyDeletion||product.Template.WeeklyDeletionDay is not null
                    ||product.Template.FatigueTimeMonthlyDeletion||product.Template.RentalWeapon)
                    throw new InvalidDataException("Mythology conversion dependency is not permanent ordinary mythic equipment");
                products.Add(target,product);
            }
            _mythologyTransforms=_mythologyTransforms.Add(id,new(source,groups,products.ToImmutable()));
        }
    }
    public static (LocalItemTemplate Source,ImmutableDictionary<uint,ImmutableArray<LocalMythologyTransformRow>> Groups)
        ParseMythologyTransformSource(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["name","explain","explain detail","flavor text","grade","rarity","usable job","attach type",
            "minimum level","price","icon","icon mark","field image","stackable type","action type","move wav",
            "transformation mythology info","transformation input","transformation output","additional effect ani",
            "expiration date","usable period","stack limit","except input item","action usable place"];
        if(script.Fields.Any(field=>!allowed.Contains(field.Name.TrimStart('/')))
            ||script.Fields.Count(field=>field.Name=="action type")!=1||script.Section("action type")!="`[transformation mythology]` 283"
            ||script.Section("stackable type")!="`[waste]` 0"
            ||script.Fields.Count(field=>field.Name=="except input item")!=1||script.Section("except input item").Length!=0
            ||!Regex.IsMatch(script.Section("action usable place"),@"^`\[(?:seria room|village|dont use assult)\]`(?:\s+`\[(?:seria room|village|dont use assult)\]`)*$"))
            throw new InvalidDataException("Unsupported mythology voucher metadata or exclusions");
        if(script.Fields.Count(field=>field.Name=="transformation mythology info")!=1
            ||script.Fields.Count(field=>field.Name=="/transformation mythology info")!=1)
            throw new InvalidDataException("Mythology transformation groups are incomplete");
        var fields=script.Fields.ToArray();int start=Array.FindIndex(fields,field=>field.Name=="transformation mythology info");
        int end=Array.FindIndex(fields,field=>field.Name=="/transformation mythology info");
        int count=end-start-1;
        if(count<=0||count>128||count%4!=0||fields[start].Value.Length!=0||fields[end].Value.Length!=0
            ||fields.Take(start).Concat(fields.Skip(end+1)).Any(field=>field.Name.Contains("transformation input",StringComparison.Ordinal)
                ||field.Name.Contains("transformation output",StringComparison.Ordinal)))
            throw new InvalidDataException("Mythology transformation nesting is malformed");
        var groups=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalMythologyTransformRow>>();
        for(int i=start+1;i<end;i+=4)
        {
            if(fields[i].Name!="transformation input"||fields[i+1].Name!="/transformation input"
                ||fields[i+2].Name!="transformation output"||fields[i+3].Name!="/transformation output"
                ||fields[i+1].Value.Length!=0||fields[i+3].Value.Length!=0)
                throw new InvalidDataException("Mythology transformation requires ordered complete input/output groups");
            var inputs=GiftResourceScript.Integers(fields[i].Value);
            var values=GiftResourceScript.Integers(fields[i+2].Value);
            if(inputs.Length==0||inputs.Length>4096||inputs.Any(value=>value==0)||values.Length==0||values.Length>8192||values.Length%2!=0)
                throw new InvalidDataException("Mythology transformation vector is malformed");
            var rows=values.Chunk(2).Select(pair=>new LocalMythologyTransformRow(pair[0],checked((int)pair[1]))).ToImmutableArray();
            if(rows.Any(row=>row.TemplateId==0||row.Weight<=0)||rows.Select(row=>row.TemplateId).Distinct().Count()!=rows.Length
                ||rows.Sum(row=>(long)row.Weight)>int.MaxValue)
                throw new InvalidDataException("Mythology transformation weights are invalid");
            foreach(uint target in inputs)
                if(!groups.TryAdd(target,rows)||!rows.Any(row=>row.TemplateId!=target))
                    throw new InvalidDataException("Mythology transformation input is duplicated or has no alternate output");
        }
        return (LocalPvfGiftItemTemplates.Parse(id,false,text,hash),groups.ToImmutable());
    }
}

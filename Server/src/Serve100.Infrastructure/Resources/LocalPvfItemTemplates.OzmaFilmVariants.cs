using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    private ImmutableDictionary<uint,(string Hash,LocalOzmaFilmVariants Variants)> _ozmaFilmVariants=
        ImmutableDictionary<uint,(string,LocalOzmaFilmVariants)>.Empty;

    public void RegisterOzmaFilmVariants(ILocalAmalgamationCatalog catalog,IEnumerable<uint> ids)
    {
        lock(_gate)
        {
            var registry=_ozmaFilmVariants.ToBuilder();
            foreach(uint id in ids.Distinct())
            {
                if(LocalOzmaFilmVariants.From(catalog.OzmaFilmOptions(id)) is not {} variants)continue;
                var template=_templates.GetValueOrDefault(id)??_gmItems.GetValueOrDefault(id);
                if(template is null)continue; // Registration cannot manufacture a missing source template.
                if(!LocalItemRules.ValidTemplate(template with {OzmaFilmVariants=variants}))
                    throw new InvalidDataException("Ozma film variants require a complete native level100 equipment source");
                registry[id]=(template.ResourceHash,variants);
            }
            var prepared=registry.ToImmutable();
            LocalItemTemplate Decorate(LocalItemTemplate template)=>prepared.TryGetValue(template.TemplateId,out var source)
                &&source.Hash==template.ResourceHash?template with {OzmaFilmVariants=source.Variants}:template;
            var next=_templates.ToDictionary(row=>row.Key,row=>Decorate(row.Value));
            var gm=_gmItems.ToImmutableDictionary(row=>row.Key,row=>Decorate(row.Value));
            long gmBytes=gm.Values.Sum(template=>(long)JsonSerializer.SerializeToUtf8Bytes(template).Length);
            if(gmBytes>16*1024*1024)throw new InvalidDataException("GM acquisition catalog exceeds its prepared item budget");
            _ozmaFilmVariants=prepared;_templates=next;_gmItems=gm;_gmItemBytes=gmBytes;
        }
    }

    private LocalItemTemplate WithOzmaFilmVariants(LocalItemTemplate template)
    {
        if(!_ozmaFilmVariants.TryGetValue(template.TemplateId,out var source)||source.Hash!=template.ResourceHash)return template;
        if(template.OzmaFilmVariants is {} supplied&&supplied!=source.Variants)
            throw new InvalidDataException("Ozma film variants differ from their prepared resource definition");
        var prepared=template with {OzmaFilmVariants=source.Variants};
        return LocalItemRules.ValidTemplate(prepared)?prepared:throw new InvalidDataException("Ozma film source qualifiers changed");
    }
}

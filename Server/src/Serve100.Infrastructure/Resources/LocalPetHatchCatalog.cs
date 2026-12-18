using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetHatchCatalog : ILocalPetHatchCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalPetHatchDefinition> _definitions=ImmutableDictionary<uint,LocalPetHatchDefinition>.Empty;
    private readonly HashSet<uint> _attempted=[];
    public LocalPetHatchCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalPetHatchCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalPetHatchDefinition? Get(uint egg)
    {
        if(_definitions.TryGetValue(egg,out var found))return found;
        lock(_gate){if(_attempted.Contains(egg))return _definitions.GetValueOrDefault(egg);}
        Prepare([egg]);
        return _definitions.GetValueOrDefault(egg);
    }
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var next=_definitions.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(_attempted.Contains(id))continue;
                if(_attempted.Count>=32768)throw new InvalidDataException("Pet hatch roots exceed the explicit catalog budget");
                _attempted.Add(id);string? path=_resources.OptionalIndex("equipment").GetValueOrDefault((long)id);if(path is null)continue;
                try
                {
                    string source=_resources.Text(path);
                    // Existing owned roots include ordinary equipment with nested sub-type fields.
                    // Only creature resources belong to this catalog; malformed transformations
                    // remain unavailable without preventing unrelated characters from logging in.
                    if(!CommerceResourceTexts.Section(source,"equipment type").Contains("`[creature]`",StringComparison.Ordinal)
                        ||CommerceResourceTexts.Section(source,"sub type").Trim()!="1")continue;
                    if(!uint.TryParse(CommerceResourceTexts.Section(source,"output index").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint output)||output==id)
                        throw new InvalidDataException("Pet egg has no single output index");
                    string targetPath=_resources.Resolve("equipment",output);
                    next[id]=Parse(id,source,_resources.Hash(path),output,_resources.Text(targetPath),_resources.Hash(targetPath));
                }
                catch(InvalidDataException){ /* Unsupported transformations remain unavailable without consuming the egg. */ }
            }
            _definitions=next.ToImmutable();return _definitions.Count;
        }
    }
    public static LocalPetHatchDefinition Parse(uint id,string source,string sourceHash,uint output,string target,string targetHash)
    {
        var egg=LocalPvfGiftSpecialResources.Parse(id,source,sourceHash);var pet=LocalPvfGiftSpecialResources.Parse(output,target,targetHash);
        if(egg.Template.Kind!=LocalSpecialItemKind.Pet||pet.Template.Kind!=LocalSpecialItemKind.Pet
            ||CommerceResourceTexts.Section(source,"sub type").Trim()!="1"||CommerceResourceTexts.Section(target,"sub type").Trim()!="0"
            ||CommerceResourceTexts.Section(source,"output index").Trim()!=output.ToString(CultureInfo.InvariantCulture)||id==output
            ||egg.ResourcePeriod!=0||pet.ResourcePeriod!=0||egg.Template.ResourceExpiration is not null||pet.Template.ResourceExpiration is not null
            ||egg.Template.DailyDeletion||pet.Template.DailyDeletion||egg.Template.WeeklyDeletionDay is not null||pet.Template.WeeklyDeletionDay is not null
            ||pet.InitialPetName.Length==0||pet.Template.InitialSealed)
            throw new InvalidDataException("Pet hatch requires a permanent egg and its explicit active creature output");
        return new(egg.Template,pet.Template,pet.InitialPetName);
    }
}

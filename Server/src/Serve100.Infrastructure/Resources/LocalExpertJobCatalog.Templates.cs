using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalExpertJobCatalog
{
    public ImmutableArray<LocalItemTemplate> PreparedTemplates {get;private set;}=[];
    public ImmutableDictionary<uint,string> UnsupportedTemplates {get;private set;}=ImmutableDictionary<uint,string>.Empty;
    public int PrepareTemplates()
    {
        lock(_gate)
        {
            Prepare();var index=_index();var templates=PreparedTemplates.ToDictionary(t=>t.TemplateId);var rejected=UnsupportedTemplates.ToBuilder();
            foreach(uint id in TemplateIds)
            {
                if(templates.ContainsKey(id)||rejected.ContainsKey(id))continue;
                if(!index.TryGetValue(id,out string? path)){rejected.Add(id,"Missing stackable acquisition template");continue;}
                try{templates.Add(id,LocalPvfGiftItemTemplates.Parse(id,false,_read(path),_hash(path),monsterTemplateSource:true));}
                catch(InvalidDataException error){rejected.Add(id,error.Message);}
            }
            PreparedTemplates=templates.Values.ToImmutableArray();UnsupportedTemplates=rejected.ToImmutable();return templates.Count;
        }
    }
}

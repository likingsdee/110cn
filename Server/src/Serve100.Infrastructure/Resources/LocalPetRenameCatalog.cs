using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetRenameCatalog : ILocalPetRenameCatalog
{
    private readonly CommerceResourceTexts _resources;
    private LocalPetRenameDefinition? _card;
    private ImmutableDictionary<uint,LocalPetRenameTarget> _pets=ImmutableDictionary<uint,LocalPetRenameTarget>.Empty;
    public LocalPetRenameCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalPetRenameCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalPetRenameDefinition? GetCard(uint template)=>template==25?_card:null;
    public LocalPetRenameTarget? GetPet(uint template)=>_pets.GetValueOrDefault(template);
    // Called during existing resource preparation, before sessions can use the catalog.
    public int Prepare(IEnumerable<uint> roots)
    {
        if(_resources.TryResolve("stackable",25) is {} cardPath)
            try{_card=ParseCard(25,_resources.Text(cardPath),_resources.Hash(cardPath));}
            catch(InvalidDataException){_card=null;}
        var pets=_pets.ToBuilder();var pending=new Queue<uint>(roots.Distinct());var seen=new HashSet<uint>();
        while(pending.TryDequeue(out uint id))
        {
            if(!seen.Add(id))continue;
            if(seen.Count>32768)throw new InvalidDataException("Pet rename roots exceed the preparation budget");
            if(_resources.TryResolve("equipment",id) is not {} path)continue;
            try
            {
                string text=_resources.Text(path);
                if(CommerceResourceTexts.Section(text,"equipment type").Trim()!="`[creature]` 0")continue;
                string subtype=CommerceResourceTexts.Section(text,"sub type").Trim();
                if(subtype=="1")
                {
                    if(uint.TryParse(CommerceResourceTexts.Section(text,"output index").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint output))pending.Enqueue(output);
                    continue;
                }
                if(subtype!="0")continue;
                var pet=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path));
                LocalPetRenameRules.RequireName(pet.InitialPetName);
                if(pet.Template.Kind==LocalSpecialItemKind.Pet&&!pet.Template.InitialSealed)
                    pets[id]=new(id,pet.Template.ResourceHash,pet.InitialPetName);
            }
            catch(InvalidDataException){ /* Unknown pet definitions remain unavailable without consuming a card. */ }
        }
        _pets=pets.ToImmutable();return _pets.Count;
    }
    public static LocalPetRenameDefinition ParseCard(uint id,string text,string hash)
    {
        // Native rename UI and captured C100 are confirmed for card25. A similar
        // creature tag alone is not permission to reinterpret another item.
        var script=new GiftResourceScript(text);
        string[] fields=["name","explain","grade","attach type","creation rate","rarity","weight","usable job","/usable job",
            "creature minimum level","icon","field image","stackable type","cool time","move wav"];
        foreach(var field in script.Fields)
            if(!fields.Contains(field.Name))throw new InvalidDataException("Unverified rename card field: "+field.Name);
        foreach(string field in script.Fields.Select(f=>f.Name).Distinct())_=script.Section(field);
        if(id!=25||script.Section("stackable type")!="`[creature]` 1"||script.Section("usable job")!="`[all]`"
            ||script.Section("attach type")!="`[trade]`"||script.Section("creature minimum level")!="1"
            ||script.Section("cool time")!="10000")throw new InvalidDataException("Rename card differs from the verified resource contract");
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(source.Kind!=LocalItemKind.Stackable||!source.PetConsumable||!LocalItemRules.ValidTemplate(source))
            throw new InvalidDataException("Rename card has no intact ordinary acquisition template");
        return new(source,1,10000);
    }
}

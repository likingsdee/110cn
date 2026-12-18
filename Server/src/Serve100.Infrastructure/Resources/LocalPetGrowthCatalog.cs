using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetGrowthCatalog : ILocalPetGrowthCatalog
{
    private const string TablePath="creature/exptable.tbl";
    private readonly CommerceResourceTexts _resources;
    private readonly LocalPetCareCatalog _care;
    private readonly ConcurrentDictionary<uint, LocalPetGrowthDefinition?> _definitions110 = new();
    private LocalPetGrowthDefinition? _definition;
    private (ImmutableArray<uint> Thresholds, string Hash)? _table110;
    public LocalPetGrowthCatalog(PvfResourceProvider provider,LocalPetCareCatalog care){_resources=new(provider);_care=care;}
    internal LocalPetGrowthCatalog(CommerceResourceTexts resources,LocalPetCareCatalog care){_resources=resources;_care=care;}
    public bool IsClient110 => _care.IsClient110;
    public LocalPetGrowthDefinition? Get(uint template)=>IsClient110 ? Resolve110(template) : (template==_definition?.Pet.TemplateId?_definition:null);
    public void Prepare()
    {
        if (IsClient110)
        {
            _table110 = ParseTable(_resources.Text(TablePath), _resources.Hash(TablePath));
            return;
        }
        if(_care.GetPet(100330838) is not {} pet)return;
        _definition=Parse(pet,_resources.Text(TablePath),_resources.Hash(TablePath));
    }
    private LocalPetGrowthDefinition? Resolve110(uint template)
    {
        if (template == 0) return null;
        return _definitions110.GetOrAdd(template, id =>
        {
            if (_care.GetPet(id) is not {} pet) return null;
            var table = _table110 ??= ParseTable(_resources.Text(TablePath), _resources.Hash(TablePath));
            var definition = new LocalPetGrowthDefinition(pet, table.Thresholds, table.Hash);
            LocalPetGrowthRules.ValidateDefinition(definition, isClient110: true);
            return definition;
        });
    }
    private static (ImmutableArray<uint> Thresholds, string Hash) ParseTable(string text, string hash)
    {
        var values=ImmutableArray.CreateBuilder<uint>();
        foreach(string word in text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
        {
            if(!uint.TryParse(word,NumberStyles.None,CultureInfo.InvariantCulture,out uint value))
                throw new InvalidDataException("Creature experience table contains a non-integer token");
            values.Add(value);
        }
        return (values.ToImmutable(), hash);
    }
    public static LocalPetGrowthDefinition Parse(LocalPetCareDefinition pet,string text,string hash,bool isClient110=false)
    {
        var table=ParseTable(text,hash);
        var definition=new LocalPetGrowthDefinition(pet,table.Thresholds,table.Hash);
        LocalPetGrowthRules.ValidateDefinition(definition,isClient110);return definition;
    }
}

public sealed partial class LocalCommerceCatalog
{
    private LocalPetGrowthCatalog? _petGrowth;
    public LocalPetGrowthCatalog PetGrowth=>_petGrowth??=new(_resources,PetCare);
}

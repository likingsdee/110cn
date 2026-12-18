using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private const string OzmaOptionsRoot="etc/customability/randomoptions/";
    private const string OzmaOptionsList="etc/customability/randomoptions.lst";
    private ImmutableDictionary<uint,ImmutableArray<byte>> _ozmaFilmOptions=ImmutableDictionary<uint,ImmutableArray<byte>>.Empty;
    private sealed record OzmaFilmDefinition(ImmutableArray<byte> Options,string SourceHash,string ResourceHash);
    private sealed record OzmaFilmPreparation(OzmaFilmDefinition? Definition);
    private sealed record OzmaFilmPool(ImmutableArray<byte> Options,string ResourceHash);

    // Gift rewards freeze their own templates before the main item registry is
    // published. Prepare only this source's registered film capability, without
    // requiring unrelated reinforcement or scent recipes.
    internal LocalItemTemplate PrepareGiftOzmaFilm(LocalItemTemplate template)
    {
        if(template.Kind!=LocalItemKind.Equipment||!template.WornSlotIsNative||template.MinimumLevel!=100
            ||!LocalOzmaFilmVariants.SupportsSlot(template.WornSlot))return template;
        var ids=_resources.Cached("gift-ozma-film-registrations-v1",AmalgamationRulesPath,ReadGiftOzmaFilmIds);
        if(!ids.Contains(template.TemplateId)||PrepareOzmaFilm(template.TemplateId) is not {} definition
            ||template.ResourceHash!=definition.SourceHash||LocalOzmaFilmVariants.From(definition.Options) is not {} variants)
            return template;
        var prepared=template with {OzmaFilmVariants=variants};
        return LocalItemRules.ValidTemplate(prepared)?prepared:template;
    }

    private ImmutableHashSet<uint> ReadGiftOzmaFilmIds()
    {
        try
        {
            if(_resources.OptionalText(AmalgamationRulesPath) is not {} text)return [];
            return ReadAmalgamationRegistrations(CraftScript(text)).Where(row=>row.Group==4)
                .Select(row=>row.Id).ToImmutableHashSet();
        }
        catch(Exception error) when(error is InvalidDataException or IOException)
        {return [];} // Optional ability metadata cannot disable an existing ordinary gift.
    }

    // Startup owns all reads. The slot0 pool number is never an ability byte;
    // gameplay sees only actual positive keys from that pool's leaf list.
    public ImmutableArray<byte> OzmaFilmOptions(uint sourceTemplate)
        =>_ozmaFilmOptions.TryGetValue(sourceTemplate,out var options)?options:[];

    private OzmaFilmDefinition? PrepareOzmaFilm(uint id)
    {
        try
        {
            string path=OzmaEquipmentPath(id);
            return _resources.Cached("craft-ozma-film-v3",id.ToString(CultureInfo.InvariantCulture)+"|"+path,
                ()=>new OzmaFilmPreparation(ReadOzmaFilm(id,path))).Definition;
        }
        catch(Exception error) when(error is InvalidDataException or IOException)
        {return null;} // Unsupported/missing source facts cannot disable unrelated crafting.
    }

    private OzmaFilmDefinition ReadOzmaFilm(uint id,string path)
    {
        var equipment=OzmaEquipment(id,path);
        if(equipment.MinimumLevel!=100||equipment.Rarity!=4
            ||!LocalOzmaFilmVariants.SupportsSlot(equipment.TargetEquipmentSlot)
            ||(equipment.TargetEquipmentSlot is 15 or 17 or 18)&&equipment.ArmorMaterial is null)
            throw new InvalidDataException("Ozma film source equipment metadata is unsupported");
        var hashes=new List<string>();var seenIds=new HashSet<uint>();
        var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        GiftResourceScript script;
        for(int depth=0;;depth++)
        {
            if(!seenIds.Add(id)||!seenPaths.Add(path))throw new InvalidDataException("Ozma film ability imports contain a cycle");
            var current=OzmaEquipment(id,path);
            if(current.EquipmentType!=equipment.EquipmentType||current.TargetEquipmentSlot!=equipment.TargetEquipmentSlot
                ||current.MinimumLevel!=equipment.MinimumLevel||current.Rarity!=equipment.Rarity
                ||(current.TargetEquipmentSlot is 15 or 17 or 18)&&current.ArmorMaterial is null)
                throw new InvalidDataException("Ozma film imported equipment slot or type differs from the source");
            hashes.Add(_resources.Hash(path));script=CraftScript(_resources.Text(path));
            var imports=script.Fields.Where(field=>field.Name=="import ability script").ToArray();
            if(imports.Length==0)break;
            if(imports.Length!=1||depth>=8||script.Fields.Any(field=>field.Name is
                "custom ability type" or "custom ability count" or "fix custom ability" or "custom ability info list"))
                throw new InvalidDataException("Ozma film ability import is ambiguous or exceeds its depth budget");
            string[] tokens=CraftTokens(imports[0].Value);
            if(tokens.Length!=2)throw new InvalidDataException("Ozma film import needs exactly one equipment ID and path");
            uint imported=(uint)CraftInt(tokens[0],int.MaxValue);
            string relative=SelectionLiteral(tokens[1]).Replace('\\','/');
            string declared=relative.StartsWith("equipment/",StringComparison.OrdinalIgnoreCase)?relative:"equipment/"+relative;
            string indexed=OzmaEquipmentPath(imported);
            if(!indexed.Equals(declared,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ozma film import ID and indexed path disagree");
            id=imported;path=indexed;
        }
        if(CraftField(script,"custom ability type")!="`random enchant`"||CraftScalar(script,"custom ability count",5)!=1
            ||script.Fields.Any(field=>field.Name=="custom ability info list"))
            throw new InvalidDataException("Ozma film needs exactly one fixed random-enchant lane");
        string[] fixedAbility=CraftTokens(CraftField(script,"fix custom ability"));
        if(fixedAbility.Length!=2||CraftInt(fixedAbility[0],4)!=0)
            throw new InvalidDataException("Ozma film fixed pool must belong to slot0");
        int pool=CraftInt(fixedAbility[1],byte.MaxValue);
        if(pool==0)throw new InvalidDataException("Ozma film pool is absent");
        var options=_resources.Cached("craft-ozma-film-pool-v3",pool.ToString(CultureInfo.InvariantCulture),
            ()=>ReadOzmaFilmPool(pool));
        hashes.Add(options.ResourceHash);
        return new(options.Options,equipment.ResourceHash,CraftHash(hashes.ToArray()));
    }

    private LocalEquipmentCraftEquipmentDefinition OzmaEquipment(uint id,string path)
        =>_resources.Cached("craft-equipment",id.ToString(CultureInfo.InvariantCulture)+"|"+path,
            ()=>new EquipmentPreparation(ReadEquipment(id,path))).Definition
            ??throw new InvalidDataException("Ozma film equipment definition is absent");

    private string OzmaEquipmentPath(uint id)
    {
        string path=(_resources.TryResolve("equipment",id)??throw new InvalidDataException("Ozma film is not indexed equipment"))
            .Replace('\\','/');
        if(id==0||id>int.MaxValue||path.Length>512||!path.StartsWith("equipment/",StringComparison.OrdinalIgnoreCase)
            ||!path.EndsWith(".equ",StringComparison.OrdinalIgnoreCase)||path.Contains(':')
            ||path.Split('/').Any(part=>part is "" or "." or ".."))
            throw new InvalidDataException("Ozma film equipment path or identity is invalid");
        return path;
    }

    private OzmaFilmPool ReadOzmaFilmPool(int pool)
    {
        var lists=SelectionReadList(_resources.Text(OzmaOptionsList),"etc/customability/",byte.MaxValue);
        if(!lists.TryGetValue(pool,out var path)||!path.StartsWith(OzmaOptionsRoot,StringComparison.OrdinalIgnoreCase)
            ||!path.EndsWith(".lst",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ozma film option pool is not registered");
        var leaves=SelectionReadList(_resources.Text(path),OzmaOptionsRoot,byte.MaxValue);
        if(leaves.Count!=3)throw new InvalidDataException("Ozma film option list must register exactly three variants");
        var hashes=new List<string>{_resources.Hash(OzmaOptionsList),_resources.Hash(path)};
        var options=ImmutableArray.CreateBuilder<byte>();
        foreach(var (option,leaf) in leaves.OrderBy(row=>row.Key))
        {
            if(!leaf.EndsWith(".etc",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ozma film option leaf has an unsupported type");
            var script=CraftScript(_resources.Text(leaf));
            if(script.Fields.Count<3||script.Fields[0].Name!="parameter"||script.Fields[0].Value.Length!=0
                ||script.Fields[^1].Name!="/parameter"||script.Fields[^1].Value.Length!=0
                ||script.Fields.Count(field=>field.Name=="parameter")!=1||script.Fields.Count(field=>field.Name=="/parameter")!=1)
                throw new InvalidDataException("Ozma film option parameter container is empty or incomplete");
            // Grade and explanatory text belong to the native effect/display
            // engine. This server only freezes the registered option IDs.
            options.Add(checked((byte)option));hashes.Add(_resources.Hash(leaf));
        }
        var values=options.ToImmutable();
        if(LocalOzmaFilmVariants.From(values) is null)
            throw new InvalidDataException("Ozma film needs exactly three distinct nonzero variants");
        return new(values,CraftHash(hashes.ToArray()));
    }
}

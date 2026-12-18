using System.Collections.Concurrent;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPetCareCatalog : ILocalPetCareCatalog
{
    private const string CommonPath = "creature/common/creaturecommon.cre";
    private readonly CommerceResourceTexts _resources;
    private readonly ConcurrentDictionary<uint, LocalPetCareDefinition?> _pets110 = new();
    private readonly ConcurrentDictionary<uint, LocalPetFeedDefinition?> _feeds110 = new();
    private LocalPetCareDefinition? _pet;
    private LocalPetFeedDefinition? _feed;
    private (uint Spend, uint Recover, byte Limit, byte Automatic, string Hash)? _common110;
    public LocalPetCareCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPetCareCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public bool IsClient110 => _resources.BudgetPolicy.IsClient110;
    public LocalPetCareDefinition? GetPet(uint id)=>IsClient110 ? ResolvePet110(id) : (id==_pet?.TemplateId?_pet:null);
    public LocalPetFeedDefinition? GetFeed(uint id)=>IsClient110 ? ResolveFeed110(id) : (id==_feed?.Source.TemplateId?_feed:null);
    public void Prepare()
    {
        if (IsClient110)
        {
            _common110 = ParseCommon(_resources.Text(CommonPath), _resources.Hash(CommonPath));
            if (_resources.TryResolve("stackable", 24) is {} feed24)
            {
                try { _feeds110[24] = ParseFeed(24, _resources.Text(feed24), _resources.Hash(feed24), isClient110: true); }
                catch (InvalidDataException) { }
            }
            return;
        }
        // This change is scoped to the user's golden Bobi. A species tag alone
        // does not qualify every other pet's evolution or conditional behavior.
        if(_resources.TryResolve("equipment",100330838) is not {} equipment)return;
        string text=_resources.Text(equipment);var script=new GiftResourceScript(text);
        uint species=Number(script,"creature species");
        if(species!=258||script.Section("equipment type")!="`[creature]` 0"||script.Section("sub type")!="0")
            throw new InvalidDataException("Golden Bobi no longer matches the verified species contract");
        string speciesPath=_resources.Resolve("creature",species);
        _pet=ParsePet(100330838,_resources.Hash(equipment),species,_resources.Text(speciesPath),_resources.Hash(speciesPath),
            _resources.Text(CommonPath),_resources.Hash(CommonPath));
        if(_resources.TryResolve("stackable",24) is {} source)_feed=ParseFeed(24,_resources.Text(source),_resources.Hash(source));
    }
    private LocalPetCareDefinition? ResolvePet110(uint id)
    {
        if (id == 0) return null;
        return _pets110.GetOrAdd(id, templateId =>
        {
            var common = _common110 ??= ParseCommon(_resources.Text(CommonPath), _resources.Hash(CommonPath));
            if (_resources.TryResolve("equipment", templateId) is not {} equipment) return null;
            try
            {
                var script = new GiftResourceScript(_resources.Text(equipment));
                if (!script.Section("equipment type").StartsWith("`[creature]`", StringComparison.Ordinal))
                    return null;
                uint species = Number(script, "creature species");
                if (_resources.TryResolve("creature", species) is not {} speciesPath) return null;
                return ParsePet110(templateId, _resources.Hash(equipment), species,
                    _resources.Text(speciesPath), _resources.Hash(speciesPath), common);
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
        });
    }
    private LocalPetFeedDefinition? ResolveFeed110(uint id)
    {
        if (id == 0) return null;
        return _feeds110.GetOrAdd(id, templateId =>
        {
            if (_resources.TryResolve("stackable", templateId) is not {} source) return null;
            try
            {
                string text = _resources.Text(source);
                if (!text.Contains("`[feed]`", StringComparison.Ordinal)) return null;
                return ParseFeed(templateId, text, _resources.Hash(source), isClient110: true);
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
        });
    }
    private static (uint Spend, uint Recover, byte Limit, byte Automatic, string Hash) ParseCommon(string commonText, string commonHash)
    {
        var common = new GiftResourceScript(commonText);
        uint spend = Number(common, "second per fill point spend"), recover = Number(common, "second per fill point charge");
        byte limit = Byte(common, "MAX fill point"), automatic = Byte(common, "fill point to eat feed");
        if (spend is 0 or > 2147483 || recover is 0 or > 2147483 || limit is 0 or > 100 || automatic > limit)
            throw new InvalidDataException("Native creature clock resource is out of bounds");
        return (spend, recover, limit, automatic, commonHash);
    }
    public static LocalPetCareDefinition ParsePet110(uint id, string equipmentHash, uint species, string speciesText, string speciesHash,
        (uint Spend, uint Recover, byte Limit, byte Automatic, string Hash) common)
    {
        var pet = new GiftResourceScript(speciesText);
        byte start = OptionalByte(pet, "start level", 1);
        if (start == 0) start = 1;
        byte maximum = OptionalByte(pet, "max level", 50);
        if (maximum < start) maximum = Math.Max(start, (byte)50);
        if (maximum > 55) maximum = 55;
        byte permission = OptionalByte(pet, "permission level", 1);
        if (permission == 0) permission = 1;
        byte over = OptionalByte(pet, "learn overskill level", 100);
        return new(id, equipmentHash, species, speciesHash, start, maximum, permission, over,
            common.Spend, common.Recover, common.Limit, common.Automatic, common.Hash);
    }
    public static LocalPetCareDefinition ParsePet(uint id,string equipmentHash,uint species,string speciesText,string speciesHash,string commonText,string commonHash)
    {
        var pet=new GiftResourceScript(speciesText);var common=ParseCommon(commonText,commonHash);
        byte start=Byte(pet,"start level"),maximum=Byte(pet,"max level"),permission=Byte(pet,"permission level"),over=Byte(pet,"learn overskill level");
        if(id!=100330838||species!=258||start!=1||maximum!=20||permission!=1||over!=20
            ||Number(pet,"evolution quest")!=0||Number(pet,"evolution creature id")!=0||Number(pet,"evolution level")!=0)
            throw new InvalidDataException("Pet growth/evolution differs from the verified Bobi resource");
        return new(id,equipmentHash,species,speciesHash,start,maximum,permission,over,common.Spend,common.Recover,common.Limit,common.Automatic,common.Hash);
    }
    public static LocalPetFeedDefinition ParseFeed(uint id,string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        if(!isClient110)
        {
            string[] fields=["name","explain","grade","rarity","usable job","/usable job","attach type","weight","creation rate","cool time",
                "icon","field image","stackable type","move wav","creature minimum level","int data","/int data"];
            foreach(var field in script.Fields)
                if(!fields.Contains(field.Name))throw new InvalidDataException("Unverified feed field: "+field.Name);
            foreach(string field in script.Fields.Select(f=>f.Name).Distinct())_=script.Section(field);
            if(id!=24||script.Section("stackable type")!="`[feed]` 1"||script.Section("usable job")!="`[all]`"
                ||script.Section("attach type")!="`[trade]`")throw new InvalidDataException("Feed native callback is not qualified");
        }
        else if(!script.Section("stackable type").StartsWith("`[feed]`",StringComparison.Ordinal))
        {
            throw new InvalidDataException("110CN feed resource is not a [feed] stackable");
        }
        var data=script.Section("int data").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>int.Parse(x,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture)).ToArray();
        if(data.Length<3||data[0] is <0 or >2147483||data[1] is < -100 or >100||data[2] is <=0 or >100)
            throw new InvalidDataException("Feed effect vector is invalid");
        if(!isClient110&&(data.Length!=3||data[0]<=0||data[1]>0))
            throw new InvalidDataException("Feed effect vector is invalid");
        uint cooldown=isClient110?OptionalNumber(script,"cool time",0):Number(script,"cool time");
        byte minimum=isClient110?OptionalByte(script,"creature minimum level",1):Byte(script,"creature minimum level");
        if(minimum==0&&isClient110)minimum=1;
        var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(minimum==0||cooldown>int.MaxValue||!source.PetConsumable||!LocalItemRules.ValidTemplate(source))
            throw new InvalidDataException("Feed creation metadata is invalid");
        return new(source,minimum,cooldown,(byte)data[2],(uint)data[0],data[1]);
    }
    private static byte OptionalByte(GiftResourceScript script,string key,byte fallback)
    {
        if(!script.Fields.Any(f=>f.Name==key))return fallback;
        string raw=script.Section(key);
        return uint.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=byte.MaxValue?(byte)n:fallback;
    }
    private static uint OptionalNumber(GiftResourceScript script,string key,uint fallback)
    {
        if(!script.Fields.Any(f=>f.Name==key))return fallback;
        string raw=script.Section(key);
        return uint.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:fallback;
    }
    private static byte Byte(GiftResourceScript script,string key)=>checked((byte)Number(script,key));
    private static uint Number(GiftResourceScript script,string key)=>uint.TryParse(script.Section(key),NumberStyles.None,CultureInfo.InvariantCulture,out uint number)
        ?number:throw new InvalidDataException("Missing or malformed pet field: "+key);
}

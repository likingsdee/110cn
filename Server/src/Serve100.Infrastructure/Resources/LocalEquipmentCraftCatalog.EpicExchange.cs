using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private bool _epicExchangePrepared;
    private LocalEpicExchangeDefinition? _epicExchange;
    private LocalEpicExchangeDefinition? _goldenEpicExchange;
    public LocalEpicExchangeDefinition? FindEpicExchange()=>_epicExchange;
    public LocalEpicExchangeDefinition? FindEpicExchange(uint mode)=>mode switch
        {3=>_epicExchange,5=>_goldenEpicExchange,_=>null};
    private IEnumerable<uint> EpicExchangeTemplateIds=>new[]{_epicExchange,_goldenEpicExchange}
        .OfType<LocalEpicExchangeDefinition>().SelectMany(definition=>definition.Equipment.Concat(definition.Materials.Keys)).Distinct();
    private void PrepareEpicExchangeRules()
    {
        if(_epicExchangePrepared)return;
        const string costs="etc/epicitemexchange.etc",groups="etc/equipmentgrouping.etc";
        string? costText=_resources.OptionalText(costs),groupText=_resources.OptionalText(groups);
        if(costText is null&&groupText is null){_epicExchangePrepared=true;return;}
        if(costText is null||groupText is null)throw new InvalidDataException("Soul exchange resource pair is incomplete");
        string costHash=_resources.Hash(costs),groupHash=_resources.Hash(groups);
        _epicExchange=ParseEpicExchange(costText,groupText,costHash,groupHash);
        try{_goldenEpicExchange=ParseEpicExchangeGroup(costText,groupText,costHash,groupHash,5);}
        catch(InvalidDataException){_goldenEpicExchange=null;} // Bad/absent extension cannot disable the published mode3.
        _epicExchangePrepared=true;
    }
    public static LocalEpicExchangeDefinition ParseEpicExchange(string costs,string groups,string costHash,string groupHash)
        =>ParseEpicExchangeGroup(costs,groups,costHash,groupHash,3);

    private static LocalEpicExchangeDefinition ParseEpicExchangeGroup(string costs,string groups,string costHash,string groupHash,uint mode)
    {
        if(mode is not (3 or 5))throw new InvalidDataException("Unsupported epic exchange mode");
        if(costHash.Length!=64||groupHash.Length!=64||!costHash.All(Uri.IsHexDigit)||!groupHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Soul exchange resource hashes are invalid");
        static uint[] Numbers(string value)
        {
            var tokens=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length==0||tokens.Any(token=>!uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
                throw new InvalidDataException("Soul exchange resource contains an invalid integer");
            return tokens.Select(token=>uint.Parse(token,CultureInfo.InvariantCulture)).ToArray();
        }
        string key=mode.ToString(CultureInfo.InvariantCulture);
        var costRows=Regex.Matches(CommerceResourceTexts.Block(costs,"regular exchange"),@"(?ims)^\[ability group\]\s*"+key+@"(?=\s|$)\s*(.*?)^\[/ability group\][ \t]*$");
        var groupRows=Regex.Matches(groups,@"(?ims)^\[ability group\]\s*\[index\]\s*"+key+@"(?=\s|$)\s*(.*?)^\[/ability group\][ \t]*$");
        if(costRows.Count!=1||groupRows.Count!=1)throw new InvalidDataException("Epic exchange requires exactly one ability group"+key);
        string cost=costRows[0].Groups[1].Value,group=groupRows[0].Groups[1].Value;
        if(!new GiftResourceScript(cost).Fields.Select(field=>field.Name.ToLowerInvariant()).SequenceEqual(new[]{
            "required item","/required item","require default gold","exchanged item feature","/exchanged item feature"})
            ||!new GiftResourceScript(group).Fields.Select(field=>field.Name.ToLowerInvariant()).SequenceEqual(new[]{"list","/list"}))
            throw new InvalidDataException("Epic exchange group"+key+" has unsupported fields");
        var ids=Numbers(CommerceResourceTexts.Block(group,"list"));
        var materials=Numbers(CommerceResourceTexts.Block(cost,"required item"));
        var gold=Numbers(CommerceResourceTexts.Section(cost,"require default gold"));
        string features=CommerceResourceTexts.Block(cost,"exchanged item feature");
        var featureNames=Regex.Matches(features,"`([^`]+)`").Select(match=>match.Groups[1].Value).ToArray();
        if(ids.Length<2||ids.Any(id=>id==0)||ids.Distinct().Count()!=ids.Length||gold.Length!=1
            ||materials.Length<2||materials.Length%2!=0||materials.Any(value=>value==0)
            ||!featureNames.Order().SequenceEqual(new[]{"ban transport stone","set disjoint instance type"})
            ||Regex.Replace(features,"`[^`]+`","").Trim().Length!=0)
            throw new InvalidDataException("Soul exchange equipment costs or output features are incomplete");
        var payments=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<materials.Length;i+=2)
            if(!payments.TryAdd(materials[i],materials[i+1]))throw new InvalidDataException("Soul exchange material is duplicated");
        // Keep the published mode3 hash byte-for-byte compatible. New modes
        // additionally bind their selection key to their frozen definition.
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(costHash+":"+groupHash+(mode==3?"":":"+key))));
        return new(ids.ToImmutableHashSet(),gold[0],payments.ToImmutable(),hash);
    }
}

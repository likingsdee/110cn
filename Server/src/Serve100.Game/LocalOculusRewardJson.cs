using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Serve100.Game;

internal static class LocalOculusRewardJson
{
    // Existing reward receipts predate the false MonsterCard/PetConsumable flags.
    // Accept only their exact prior serializer shapes without
    // rewriting permanent facts or accepting missing/unknown reward fields.
    private static readonly JsonSerializerOptions[] LegacyOptions=
        [CreateLegacyRewardOptions(true,false),CreateLegacyRewardOptions(false,true),CreateLegacyRewardOptions(true,true)];
    internal static readonly JsonSerializerOptions BeforeRentalWeapon=CreateLegacyRewardOptions(false,false,true);
    private static JsonSerializerOptions CreateLegacyRewardOptions(bool monsterCard,bool petConsumable,bool rentalWeapon=false)
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>
        {
            if(info.Type==typeof(LocalItemTemplate))
            {
                if(rentalWeapon)info.Properties.Single(property=>property.Name==nameof(LocalItemTemplate.RentalWeapon))
                    .ShouldSerialize=(_,value)=>value is true;
                if(monsterCard)info.Properties.Single(property=>property.Name==nameof(LocalItemTemplate.MonsterCard))
                    .ShouldSerialize=(_,value)=>value is true;
                if(petConsumable)info.Properties.Single(property=>property.Name==nameof(LocalItemTemplate.PetConsumable))
                    .ShouldSerialize=(_,value)=>value is true;
            }
        });
        return new JsonSerializerOptions {TypeInfoResolver=resolver};
    }
    internal static bool Matches<T>(T value,string stored)
        =>JsonSerializer.Serialize(value)==stored||LegacyOptions.Any(options=>JsonSerializer.Serialize(value,options)==stored);
}

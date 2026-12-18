using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalGiftSpecialProduct(LocalSpecialTemplate Template,ImmutableDictionary<byte,ushort> Abilities,
    uint Model,long ResourcePeriod,byte AttachType)
{
    public string InitialPetName {get;init;}="";
    public bool AllowsUnselectedAbility {get;init;}
}
// Pending complete instances only. The shared prepared transaction owns GUIDs, detail IDs and pet serials.
public static class LocalGiftSpecialRewards
{
    public static LocalSpecialAssetGrant Create(LocalGiftSpecialProduct product,byte ability,DateTimeOffset now,uint? qualitySeed=null,
        LocalGiftBoxRuneSelection? runeSelection=null,Func<ulong,ulong>? random=null)
        =>product.ResourcePeriod!=0 && product.Template.RelativeLifetimeSeconds==0
        ?throw new InvalidDataException("Gift resource period requires its verified lifetime unit")
        :product.Template.Kind switch
        {
            LocalSpecialItemKind.Avatar=>Avatar(new(product.Template,product.Abilities){Model=product.Model,ResourcePeriod=product.ResourcePeriod,AllowsUnselectedAbility=product.AllowsUnselectedAbility},ability,now,qualitySeed),
            LocalSpecialItemKind.Pet when ability==0=>Pet(product.Template,now,product.InitialPetName),
            LocalSpecialItemKind.PetArtifact when ability==0=>Artifact(product.Template,now,qualitySeed),
            LocalSpecialItemKind.RuneTotem when ability==0=>Rune(product.Template,now,qualitySeed,runeSelection,random),
            LocalSpecialItemKind.RuneStone when ability==0&&runeSelection is null=>RuneStone(product.Template,now),
            _=>throw new InvalidDataException("Gift special reward option does not match its complete detail owner")
        };
    private static LocalSpecialAssetGrant Rune(LocalSpecialTemplate template,DateTimeOffset now,uint? qualitySeed,
        LocalGiftBoxRuneSelection? selection,Func<ulong,ulong>? random)
    {
        var (attributes,core)=Core(template,0,qualitySeed,now);
        return LocalRuneAssetsRules.Create(template,attributes,core,selection,random,qualitySeed is not null);
    }
    private static LocalSpecialAssetGrant RuneStone(LocalSpecialTemplate template,DateTimeOffset now)
    {
        var (attributes,core)=Core(template,0,1,now);
        return LocalRuneStoneRules.Create(template,attributes,core);
    }
    public static byte NormalizeAvatarAbility(LocalAvatarBoxProduct product,byte ability)
        // C160 emits FF for a weapon or aura whose resource has no selectable ability table.
        // Only the frozen no-table proof and its sole neutral option permit normalization.
        =>ability==255 && product.AllowsUnselectedAbility && product.Template.Kind==LocalSpecialItemKind.Avatar
            && product.Template.WornSlot is 9 or 10 && product.Abilities.Count==1 && product.Abilities.ContainsKey(0)?(byte)0:ability;
    public static LocalSpecialAssetGrant Avatar(LocalAvatarBoxProduct product,byte ability,DateTimeOffset now,uint? qualitySeed=null)
    {
        ability=NormalizeAvatarAbility(product,ability);
        if(product.Template.Kind!=LocalSpecialItemKind.Avatar || ability==255
            || product.ResourcePeriod!=0 && product.Template.RelativeLifetimeSeconds==0
            || !product.Abilities.TryGetValue(ability,out ushort jobs) || (jobs&product.Template.UsableJobs)==0)
            throw new InvalidDataException("Gift avatar requires an explicit legal ability");
        var (attributes,core)=Core(product.Template,ability,qualitySeed,now);
        return new(product.Template,attributes,core,new(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(product.Template),[],0));
    }
    public static LocalSpecialAssetGrant Pet(LocalSpecialTemplate template,DateTimeOffset now,string name="")
    {
        if(template.Kind!=LocalSpecialItemKind.Pet || !LocalSpecialAssetsRules.ValidTemplate(template))
            throw new InvalidDataException("Gift pet template is invalid");
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template.TemplateId);
        byte binding=template.InitialSealed?(byte)1:(byte)0;core[13]=binding;
        long? expiry=Expiration(template,now);if(expiry is {} end)BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)end));
        var result=new LocalSpecialAssetGrant(template,new(0,0,Binding:binding,ExpiresAt:expiry),core.ToImmutableArray(),
            Pet:new(Guid.Empty,0,name,1,0,100,0,0,0,0,0));
        LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[result]);return result;
    }
    public static LocalSpecialAssetGrant Artifact(LocalSpecialTemplate template,DateTimeOffset now,uint? qualitySeed=null)
    {
        if(template.Kind!=LocalSpecialItemKind.PetArtifact)throw new InvalidDataException("Gift artifact template is invalid");
        var (attributes,core)=Core(template,template.MaximumDurability,qualitySeed,now);
        return new(template,attributes,core,Artifact:new(Guid.Empty,checked((byte)template.WornSlot)));
    }
    private static long? Expiration(LocalSpecialTemplate template,DateTimeOffset now)
    {
        long? expiry=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template);
        if(template.RelativeLifetimeSeconds>0)
        {
            long relative=checked(now.ToUnixTimeSeconds()+template.RelativeLifetimeSeconds);
            expiry=expiry is {} absolute?Math.Min(absolute,relative):relative;
        }
        if(template.DailyDeletion || template.WeeklyDeletionDay is not null)
        {
            var local=now.ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
            if(template.DailyDeletion){if(reset<=local)reset=reset.AddDays(1);}
            else
            {
                reset=reset.AddDays((7+template.WeeklyDeletionDay!.Value-(int)reset.DayOfWeek)%7);
                if(reset<=local)reset=reset.AddDays(7);
            }
            expiry=Math.Min(expiry??int.MaxValue,reset.ToUnixTimeSeconds());
        }
        if(expiry is {} end && (end<=0 || end<=now.ToUnixTimeSeconds() || end>int.MaxValue))
            throw new InvalidDataException("Gift special reward has expired or exceeds the native expiration range");
        return expiry;
    }
    private static (LocalItemAttributes Attributes,ImmutableArray<byte> Core) Core(LocalSpecialTemplate template,ushort durability,uint? qualitySeed,DateTimeOffset now)
    {
        if(!LocalSpecialAssetsRules.ValidTemplate(template))throw new InvalidDataException("Gift special template is invalid");
        uint seed=qualitySeed??(uint)RandomNumberGenerator.GetInt32(1,999999999);
        if(seed is 0 or >=999999999)throw new InvalidDataException("Gift special quality seed is invalid");
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template.TemplateId);
        byte binding=template.InitialSealed?(byte)1:(byte)0;core[13]=binding;
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),seed);BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),durability);
        long? expiry=Expiration(template,now);if(expiry is {} end)BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)end));
        return(new(seed,durability,Binding:binding,ExpiresAt:expiry),core.ToImmutableArray());
    }
}

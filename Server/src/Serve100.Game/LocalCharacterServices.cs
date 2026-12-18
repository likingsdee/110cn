namespace Serve100.Game;

// Value records keep structural equality stable across SQLite rehydration. These
// eight slots are native character services, not the N66 premium-type namespace.
public sealed record LocalServiceDeadlines(long Slot0=0,long Slot1=0,long Slot2=0,long Slot3=0,long Slot4=0,long Slot5=0,long Slot6=0,long Slot7=0)
{
    public static LocalServiceDeadlines Empty {get;}=new();
    public long Get(byte slot)=>slot switch {0=>Slot0,1=>Slot1,2=>Slot2,3=>Slot3,4=>Slot4,5=>Slot5,6=>Slot6,7=>Slot7,_=>throw new InvalidDataException("Service slot exceeds native eight-slot snapshot")};
    public LocalServiceDeadlines With(byte slot,long value)=>slot switch
    {0=>this with {Slot0=value},1=>this with {Slot1=value},2=>this with {Slot2=value},3=>this with {Slot3=value},4=>this with {Slot4=value},5=>this with {Slot5=value},6=>this with {Slot6=value},7=>this with {Slot7=value},_=>throw new InvalidDataException("Service slot exceeds native eight-slot snapshot")};
}
public sealed record LocalServiceUsage(long Day=0,byte Slot0=0,byte Slot1=0,byte Slot2=0,byte Slot3=0,byte Slot4=0,byte Slot5=0,byte Slot6=0,byte Slot7=0)
{
    public static LocalServiceUsage Empty {get;}=new();
    public byte Get(byte slot)=>slot switch {0=>Slot0,1=>Slot1,2=>Slot2,3=>Slot3,4=>Slot4,5=>Slot5,6=>Slot6,7=>Slot7,_=>throw new InvalidDataException("Service slot exceeds native eight-slot snapshot")};
    public LocalServiceUsage With(byte slot,byte value)=>slot switch
    {0=>this with {Slot0=value},1=>this with {Slot1=value},2=>this with {Slot2=value},3=>this with {Slot3=value},4=>this with {Slot4=value},5=>this with {Slot5=value},6=>this with {Slot6=value},7=>this with {Slot7=value},_=>throw new InvalidDataException("Service slot exceeds native eight-slot snapshot")};
}
public sealed partial record LocalGameplayProfile
{
    public LocalServiceUsage CharacterServices {get;init;}=LocalServiceUsage.Empty;
}
public static class LocalCharacterServiceRules
{
    public const byte AutoRepairSlot=6;
    // Internal shopping-cart discriminator only: never emitted as N66/PVF type.
    public const byte AutoRepairPurchaseType=106;
    public const uint AutoRepairCommodity=100817,AutoRepairTemplate=2682205,AutoRepairPrice=200;
    public const byte AutoRepairDailyLimit=6;
    public const string AutoRepairHash="6786AD5DFE4D7FB5CA8062BC7E64F6233615443D5E793654AA1199B8D05C28B8";
    public static void Validate(LocalServiceDeadlines deadlines,LocalServiceUsage usage)
    {
        if(deadlines is null||usage is null||usage.Day<0)throw new InvalidDataException("Character service state is invalid");
        for(byte slot=0;slot<8;slot++)if(deadlines.Get(slot)<0||deadlines.Get(slot)>uint.MaxValue)
            throw new InvalidDataException("Service deadline exceeds native absolute timestamp range");
    }
    public static byte Used(LocalServiceUsage usage,byte slot,DateTimeOffset now)
        =>LocalProgressionRules.DayKey(now)>usage.Day?(byte)0:usage.Get(slot);
    public static LocalServiceUsage Consume(LocalAccountSnapshot account,LocalCharacter character,byte slot,byte dailyLimit,DateTimeOffset now)
    {
        Validate(account.Premium.Services,character.Gameplay.CharacterServices);
        if(character.Id!=account.Selected?.Id||dailyLimit==0||account.Premium.Services.Get(slot)<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Character service is inactive or belongs to another selected character");
        var before=character.Gameplay.CharacterServices;long day=LocalProgressionRules.DayKey(now);
        var current=day>before.Day?new LocalServiceUsage(day):before;
        if(current.Get(slot)>=dailyLimit)throw new InvalidDataException("Character service daily uses are exhausted");
        return current.With(slot,checked((byte)(current.Get(slot)+1)));
    }
    public static LocalCharacter RestoreUsage(LocalCharacter next,LocalCharacter before)
        =>next with {Gameplay=next.Gameplay with {CharacterServices=before.Gameplay.CharacterServices}};
    public static LocalAccountPremium Extend(LocalAccountPremium before,LocalPremiumOffer offer,DateTimeOffset now)
    {
        if(offer.Type!=AutoRepairPurchaseType||offer.Seconds!=LocalPremiumRules.Duration||offer.ResourceHash!=AutoRepairHash||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Character service purchase differs from its verified source");
        long expiry=checked(Math.Max(now.ToUnixTimeSeconds(),before.Services.Get(AutoRepairSlot))+offer.Seconds);
        var next=before with {Services=before.Services.With(AutoRepairSlot,expiry)};
        Validate(next.Services,LocalServiceUsage.Empty);return next;
    }
}

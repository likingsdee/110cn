using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalPrionPotionState(byte Remaining,long ResetAt);
public sealed record LocalPrionPotionDebit(byte Before,byte After,long ResetAt);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalPrionPotionState? PrionPotion {get;init;}
}

public static class LocalPrionPotionRules
{
    public const byte Entries=5;
    public const uint CooldownGroup=490709559;
    public static bool IsItem(uint id)=>id is 490709559 or 490709690 or 490709751;
    public static byte Remaining(LocalGameplayProfile profile,long now)
    {
        if(now<=0)throw new InvalidDataException("Prion potion requires a valid time");
        if(profile.PrionPotion is not {} state)return 0;
        if(state.Remaining>Entries||state.ResetAt is <=0 or >253402271999)
            throw new InvalidDataException("Saved Prion potion state is invalid");
        var reset=DateTimeOffset.FromUnixTimeSeconds(state.ResetAt).ToOffset(TimeSpan.FromHours(8));
        if(reset.Hour!=6||reset.Minute!=0||reset.Second!=0)
            throw new InvalidDataException("Saved Prion potion state is invalid");
        return now<state.ResetAt?state.Remaining:(byte)0;
    }
    public static LocalCharacter Activate(LocalCharacter character,long now)
    {
        // Do not silently replace a still-active five-entry effect or waste a source.
        if(Remaining(character.Gameplay,now)!=0)throw new InvalidDataException("Prion potion still has unused entries");
        var local=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        if(local>=reset)reset=reset.AddDays(1);
        return character with {Gameplay=character.Gameplay with {PrionPotion=new(Entries,reset.ToUnixTimeSeconds())}};
    }
    public static (LocalCharacter Character,LocalPrionPotionDebit? Debit) Admit(LocalCharacter character,
        uint dungeon,bool solo,long now,bool boosted)
    {
        byte remaining=Remaining(character.Gameplay,now);
        bool expected=dungeon==LocalWatcherRules.Dungeon&&solo&&remaining!=0;
        if(boosted!=expected)throw new InvalidDataException("Prion potion admission differs from its frozen reward");
        if(!expected)return(character,null);
        var state=character.Gameplay.PrionPotion!;
        var proof=new LocalPrionPotionDebit(remaining,checked((byte)(remaining-1)),state.ResetAt);
        return(character with {Gameplay=character.Gameplay with {PrionPotion=state with {Remaining=proof.After}}},proof);
    }
}

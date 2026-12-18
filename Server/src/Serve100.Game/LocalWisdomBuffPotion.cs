using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalWisdomBuffPotionState(byte Remaining,long ResetAt)
{
    // Legacy 490708540 saves omit the source and retain their daily reset.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint SourceTemplate {get;init;}
}
public sealed record LocalWisdomBuffPotionDebit(byte Before,byte After,long ResetAt)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint SourceTemplate {get;init;}
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWisdomBuffPotionState? WisdomBuffPotion {get;init;}
}

public static class LocalWisdomBuffPotionRules
{
    public const uint Item=490708540,TrackingItem=10320043,TrackingCooldownGroup=800,TrackingCooldownMilliseconds=10000;
    public const uint TrackingDurationSeconds=1800;
    public const byte Entries=5;
    public static bool IsItem(uint id)=>id is Item or TrackingItem;

    public static void ValidateDefinition(LocalPotionDefinition definition)
    {
        bool tracking=definition.TemplateId==TrackingItem;
        if(!IsItem(definition.TemplateId)||definition.WisdomEntries!=Entries
            ||definition.MinimumLevel!=(tracking?1:96)||definition.MaximumLevel!=255||definition.UsableJobs!=ushort.MaxValue
            ||definition.CooldownMilliseconds!=(tracking?TrackingCooldownMilliseconds:60000u)
            ||definition.CooldownGroup!=(tracking?TrackingCooldownGroup:(uint?)null)||definition.AcquisitionTemplate is null
            ||definition.Hp is not null||definition.Mp is not null||definition.NativeAnyStatusRecoveryLevel is not null
            ||definition.NativeSelfStatusRecovery is not null||definition.NativeSelfStatChanges is not null
            ||definition.NativeSelfStats is not null||definition.NativeApcSummon is not null||definition.WatcherGaugeAward!=0
            ||definition.PrionEntries!=0||definition.AlchemistEffect is not null||definition.WeeklyDeletionDay is not null
            ||definition.Dungeons is null||!definition.Dungeons.IsEmpty)
            throw new InvalidDataException("Wisdom buff potion requires its complete town resource");
    }

    public static void RequireTrackingPlace(LocalAccountSnapshot account,ILocalTownRoutes? towns,LocalChannelTownScene? scene)
    {
        var character=scene?.TownCharacter(account)??account.Selected!;
        if(towns is null||!LocalChannelTownScene.ReadyTown(account,scene)
            ||(scene is null?towns.IsRoom(character.Town,character.Area):scene.IsSeriaRoom)
            ||!towns.AllowsPosition(character,LocalTownRules.Point(character)))
            throw new InvalidDataException("Wisdom tracking potion requires a public town area");
    }

    internal static bool ValidDeadline(uint source,long resetAt)
    {
        if(resetAt is <=0 or >253402271999)return false;
        if(source==TrackingItem)return true;
        var local=DateTimeOffset.FromUnixTimeSeconds(resetAt).ToOffset(TimeSpan.FromHours(8));
        return source==0&&local.Hour==6&&local.Minute==0&&local.Second==0;
    }
    public static byte Remaining(LocalGameplayProfile profile,long now)
    {
        if(now<=0)throw new InvalidDataException("Wisdom buff requires a valid time");
        if(profile.WisdomBuffPotion is not {} state)return 0;
        if(state.Remaining>Entries||!ValidDeadline(state.SourceTemplate,state.ResetAt))
            throw new InvalidDataException("Saved Wisdom buff state is invalid");
        return now<state.ResetAt?state.Remaining:(byte)0;
    }
    public static LocalCharacter Activate(LocalCharacter character,long now,uint source=Item)
    {
        if(Remaining(character.Gameplay,now)!=0)throw new InvalidDataException("Wisdom buff still has unused entries");
        if(!IsItem(source))throw new InvalidDataException("Wisdom buff source is unavailable");
        LocalWisdomBuffPotionState state;
        if(source==TrackingItem)
            state=new(Entries,checked(now+TrackingDurationSeconds)){SourceTemplate=source};
        else
        {
            var local=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8));
            var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
            if(local>=reset)reset=reset.AddDays(1);
            state=new(Entries,reset.ToUnixTimeSeconds());
        }
        if(!ValidDeadline(state.SourceTemplate,state.ResetAt))throw new InvalidDataException("Wisdom buff deadline is unsupported");
        return character with {Gameplay=character.Gameplay with {WisdomBuffPotion=state}};
    }
    public static (LocalCharacter Character,LocalWisdomBuffPotionDebit? Debit) Admit(LocalCharacter character,
        uint dungeon,bool solo,long now,bool boosted)
    {
        byte remaining=Remaining(character.Gameplay,now);
        bool expected=dungeon==LocalWisdomRules.Dungeon&&solo&&remaining!=0;
        if(boosted!=expected)throw new InvalidDataException("Wisdom buff admission differs from its frozen reward");
        if(!expected)return(character,null);
        var state=character.Gameplay.WisdomBuffPotion!;
        var debit=new LocalWisdomBuffPotionDebit(remaining,checked((byte)(remaining-1)),state.ResetAt){SourceTemplate=state.SourceTemplate};
        return(character with {Gameplay=character.Gameplay with {WisdomBuffPotion=state with {Remaining=debit.After}}},debit);
    }
}

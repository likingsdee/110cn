using System.Collections.Frozen;

namespace Serve100.Game;

/// <summary>Verified C1B772AC native option ids and 058B5B10 sealing grades; no generation or wear policy.</summary>
public static class LocalWeiyangOddNativeTypes
{
    private static readonly string[] Keys =
    [
        "all add absolute damage amplify","dark add absolute damage amplify","light add absolute damage amplify",
        "fire add absolute damage amplify","water add absolute damage amplify","skill attack bonus amplify",
        "increase critical damage amplify","increase damage amplify","all attack bonus amplify",
        "physical_magical attack amplify","equipment attack amplify","all elemental attack amplify",
        "buffer buff status","buffer buff status rate","buffer buff equipment damage",
        "buffer buff equipment damage rate","buffer awaken status","buffer awaken status rate",
        "hp max","mp max","physical defence",
        "magical defence","physical critical","magical critical",
        "dark element defence","light element defence","fire element defence",
        "water element defence","speed","avoid",
        "stuck","jump","hp regen",
        "mp regen","dark element","light element",
        "fire element","water element","10_15 skill level up",
        "20_25 skill level up","30_35 skill level up","40_45 skill level up",
        "55_60 skill level up","65_70 skill level up","75_80 skill level up",
        "awaken skill 1 level skill up","awaken skill 2 level skill up","awaken skill 3 level skill up",
        "inventory max weight","add damage by bleeding","add damage by blind",
        "add damage by burn","add damage by confuse","add damage by curse",
        "add damage by freeze","add damage by hold","add damage by lightning",
        "add damage by poison","add damage by sleep","add damage by slow",
        "add damage by stone","add damage by stun","add bleeding",
        "add blind","add burn","add confuse",
        "add curse","add freeze","add hold",
        "add lightning","add poison","add sleep",
        "add slow","add stone","add stun",
        "add bleeding resist","add blind resist","add burn resist",
        "add confuse resist","add curse resist","add freeze resist",
        "add hold resist","add lightning resist","add poison resist",
        "add sleep resist","add slow resist","add stone resist",
        "add stun resist","add critical resist","decrease bleeding",
        "decrease blind","decrease burn","decrease confuse",
        "decrease curse","decrease freeze","decrease hold",
        "decrease lightning","decrease poison","decrease sleep",
        "decrease slow","decrease stone","decrease stun",
        "decrease fire resist","decrease water resist","decrease light resist",
        "decrease dark resist","decrease physical damage reduce","decrease magical damage reduce",
        "add damage by counter","super armor","hold immune",
        "add damage by beast","add damage by devil","add damage by human",
        "add damage by organic","add damage by spirit","add damage by undead",
        "add damage by back attack","aura add all attack bonus rate","aura physical defence",
        "aura magical defence","add damage by oddpower","dochel power",
        "dool power","gunggi power","hondon power",
        "dual hpmax physicaldefence","dual hpmax magicaldefence","skill attack bonus",
        "increase critical damage","increase damage","all attack bonus",
        "physical_magical attack","equipment attack",
    ];
    private static readonly FrozenDictionary<string,byte> TypeIds=Keys.Select((key,index)=>(key,index))
        .ToFrozenDictionary(row=>row.key,row=>checked((byte)(row.index+1)),StringComparer.Ordinal);

    public static bool TryGetTypeId(string key,out byte type)=>TypeIds.TryGetValue(key,out type);
    public static bool TryGetKey(byte type,out string key)
    {
        if(type>0&&type<=Keys.Length){key=Keys[type-1];return true;}
        key=string.Empty;return false;
    }
    public static bool TryGetMounting(string slot,out byte mounting)
    {
        mounting=slot switch {"[real]"=>0,"[virtual_red]"=>1,"[virtual_blue]"=>2,"[virtual_green]"=>3,_=>4};
        return mounting!=4;
    }

    /// <summary>058B9940: derive one virtual option's power from the prepared value/power endpoints.</summary>
    public static int GetVirtualOddPower(LocalWeiyangOddOptionDefinition definition,int value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if(definition.NativeColumns.Length!=7||!TryGetMounting(definition.MountingSlot,out byte mounting)||mounting==0)
            throw new ArgumentException("A complete virtual OddData definition is required.",nameof(definition));
        var columns=definition.NativeColumns;
        int bound=value>0?columns[1]:Math.Abs(columns[0]);
        int target=value>0?columns[3]:columns[2];
        int magnitude=Math.Abs(value);
        float scaled=magnitude>=bound?target:magnitude<=0?0:(float)target*magnitude/bound;
        int power=(int)scaled;
        return power==0?1:power;
    }

    /// <summary>Return the highest inclusive matching grade, or zero. Parameters come from prepared OddData facts.</summary>
    public static int GetSealGrade(int minimum,int maximum,int separation,int value)
    {
        if(maximum<minimum)throw new ArgumentOutOfRangeException(nameof(maximum));
        if(separation<=0)throw new ArgumentOutOfRangeException(nameof(separation));
        long step=minimum<0?((long)maximum-minimum)/separation:0;
        if(minimum<0&&step==0)throw new ArgumentOutOfRangeException(nameof(separation));
        int found=0;long current=minimum;
        for(long grade=1;grade<=separation;grade++)
        {
            long lower,upper;
            if(minimum<0)
            {
                if(current>maximum)break;
                if(current==0)current=1;
                lower=current;upper=current+step-1;current+=step;
            }
            else if(minimum==maximum){lower=minimum;upper=maximum;}
            else
            {
                lower=minimum+(long)(grade-1)*maximum/separation;
                upper=(long)grade*maximum/separation;
            }
            if(lower<=value&&value<=upper)found=(int)grade;
        }
        return found;
    }
}

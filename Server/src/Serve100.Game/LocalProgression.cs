namespace Serve100.Game;

public interface ILocalProgressionCatalog
{
    LocalExperiencePresentationPolicy? ExperiencePresentation=>null;
    LocalClassReplacementPolicy? ClassReplacementPolicy=>null;
    byte EffectiveMaxLevel=>LocalProgressionRules.MaximumLevel;
    byte EffectiveMaxJob=>15;
    long ThresholdForNext(byte level);
    ushort SkillPointsAtLevel(byte level);
    ushort TraitPointsAtLevel(byte level)=>0;
    LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved);
}
public sealed record LocalProgressionChange(byte Level,LocalCharacterStats Stats,LocalProgressionState Progression);
public static class LocalProgressionRules
{
    public const byte MaximumLevel=100;
    // Confirmed daily boundary: UTC+8 06:00.
    public static long DayKey(DateTimeOffset now)
    {
        var date=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return date.Year*10000L+date.Month*100+date.Day;
    }
    public static TimeSpan TimeUntilNextDailyReset(DateTimeOffset now)
    {
        var china=now.ToOffset(TimeSpan.FromHours(8));
        var nextDate=china.Hour>=6?china.Date.AddDays(1):china.Date;
        var nextReset=new DateTimeOffset(nextDate.Year,nextDate.Month,nextDate.Day,6,0,0,TimeSpan.FromHours(8));
        var remaining=nextReset-now;
        return remaining>TimeSpan.Zero?remaining:TimeSpan.FromMilliseconds(1);
    }
    public static LocalProgressionState RefreshFatigue(LocalProgressionState before,DateTimeOffset now)
    {
        if(before.Fatigue>before.FatigueLimit || before.FatigueDay<0)throw new InvalidDataException("Invalid saved fatigue");
        long day=DayKey(now);ushort value=before.FatigueDay!=0 && day>before.FatigueDay ? before.FatigueLimit : before.Fatigue;
        return before with {FatigueDay=Math.Max(day,before.FatigueDay),Fatigue=value};
    }
    public static LocalProgressionState SyncFatigue(LocalProgressionState before,LocalAccountPremium premium,DateTimeOffset now)
    {
        if(before.Fatigue>before.FatigueLimit || before.FatigueDay<0)throw new InvalidDataException("Invalid saved fatigue");
        ushort targetLimit=LocalPremiumRules.EffectiveFatigueLimit(premium,now);
        long day=DayKey(now);
        if(before.FatigueDay!=0 && day>before.FatigueDay)
            return before with {FatigueDay=day,FatigueLimit=targetLimit,Fatigue=targetLimit};
        ushort value=before.Fatigue;
        if(targetLimit>before.FatigueLimit)
            value=checked((ushort)Math.Min(targetLimit,(int)before.Fatigue+(targetLimit-before.FatigueLimit)));
        else if(targetLimit<before.FatigueLimit)
            value=Math.Min(targetLimit,before.Fatigue);
        return before with {FatigueDay=Math.Max(day,before.FatigueDay),FatigueLimit=targetLimit,Fatigue=value};
    }
    public static LocalProgressionState ChargeFatigue(LocalProgressionState before,DateTimeOffset now,bool entry,bool exempt=false,ushort cost=1,
        ILocalDungeonLuckPolicy? luck=null)
    {
        if(exempt)return before;
        var next=RefreshFatigue(before,now);
        if(entry && cost!=0 && next.Fatigue==0)throw new InvalidDataException("No fatigue available for a new dungeon");
        ushort charged=checked((ushort)Math.Min(next.Fatigue,cost));
        LocalDungeonLuckRules.Validate(next);
        return next with {Fatigue=checked((ushort)(next.Fatigue-charged)),LuckPoints=luck is null||charged==0?next.LuckPoints
            :LocalDungeonLuckRules.Add(next.LuckPoints,(long)charged*luck.PointsPerFatigue)};
    }
    public static LocalProgressionChange AddExperience(byte job,byte level,LocalCharacterStats stats,
        LocalProgressionState before,uint amount,ILocalProgressionCatalog catalog)
    {
        byte maxLevel=catalog.EffectiveMaxLevel;
        if(job>catalog.EffectiveMaxJob || level==0 || level>maxLevel || before.GrowType>0x3f || (before.GrowType&15)>5)
            throw new InvalidDataException("Unsupported character progression inputs");
        ulong experience=before.Experience>ulong.MaxValue-amount?ulong.MaxValue:before.Experience+amount;
        byte nextLevel=level;long sp=before.Sp,tp=before.Tp;
        while(nextLevel<maxLevel)
        {
            long threshold=catalog.ThresholdForNext(nextLevel);
            if(threshold<0)throw new InvalidDataException("Invalid experience threshold");
            if(experience<(ulong)threshold)break;
            nextLevel++;
            sp=checked(sp+catalog.SkillPointsAtLevel(nextLevel));
            tp=checked(tp+catalog.TraitPointsAtLevel(nextLevel));
        }
        if(sp>ushort.MaxValue || tp>ushort.MaxValue)throw new InvalidDataException("Level-up SP/TP exceeds native U16");
        var nextStats=nextLevel==level ? stats : catalog.Growth(job,nextLevel,before.GrowType,stats);
        return new(nextLevel,nextStats,before with {Experience=experience,Sp=(ushort)sp,Tp=(ushort)tp,
            ExperiencePresentation=catalog.ExperiencePresentation??before.ExperiencePresentation});
    }
    public static LocalGameplayProfile BindExperiencePresentation(LocalGameplayProfile profile,ILocalProgressionCatalog catalog)
        =>ReferenceEquals(profile.Progression.ExperiencePresentation,catalog.ExperiencePresentation)?profile
            :profile with {Progression=profile.Progression with {ExperiencePresentation=catalog.ExperiencePresentation}};
}

using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalBattlePassMissionGroup : byte { Daily=0,Weekly=1,Season=2 }
public sealed record LocalBattlePassMissionDefinition(int Id,int Target,int Experience,int EventType,string Title,int Parameter);
public sealed record LocalBattlePassMissionProgress(int Id,int Progress=0,bool Claimed=false);
// Gameplay counters require verified facts. The specifically authorized native
// shop-visit report uses its own fixed-count plan, never this arbitrary counter.
public sealed record LocalBattlePassMissionEvent(int EventType,int Count=1,int Parameter=-1);
public enum LocalBattlePassMissionOperation { Refresh=0,Claim=1,ShopVisit=2,ClaimAll=3 }
public sealed record LocalBattlePassMissionPlan(LocalAssetsSnapshot Assets,LocalBattlePassDefinition Definition,DateTimeOffset At,
    LocalBattlePassMissionOperation Operation,bool CountLogin=false,LocalBattlePassMissionGroup Group=LocalBattlePassMissionGroup.Daily,
    int MissionId=0,LocalBattlePassState? FrozenSelection=null)
{public LocalChannelTownScene? TownScene {get;init;}}
public sealed record LocalBattlePassMissionState
{
    public long DailyPeriod {get;init;}
    public long WeeklyPeriod {get;init;}
    public ImmutableArray<LocalBattlePassMissionProgress> Daily {get;init;}=[];
    public ImmutableArray<LocalBattlePassMissionProgress> Weekly {get;init;}=[];
    public ImmutableArray<LocalBattlePassMissionProgress> Season {get;init;}=[];
    public long LastLoginDay {get;init;}
    public int DailyClaims {get;init;}
    public int WeeklyClaims {get;init;}
    public int SeasonDailyClaims {get;init;}
    public int SeasonWeeklyClaims {get;init;}
    public int WeeklyGainedExp {get;init;}
    public long SeasonStartedWeekPeriod {get;init;}
    public bool Equals(LocalBattlePassMissionState? other)=>other is not null&&DailyPeriod==other.DailyPeriod&&WeeklyPeriod==other.WeeklyPeriod
        &&LastLoginDay==other.LastLoginDay&&DailyClaims==other.DailyClaims&&WeeklyClaims==other.WeeklyClaims
        &&SeasonDailyClaims==other.SeasonDailyClaims&&SeasonWeeklyClaims==other.SeasonWeeklyClaims
        &&WeeklyGainedExp==other.WeeklyGainedExp&&SeasonStartedWeekPeriod==other.SeasonStartedWeekPeriod
        &&Equal(Daily,other.Daily)&&Equal(Weekly,other.Weekly)&&Equal(Season,other.Season);
    private static bool Equal(ImmutableArray<LocalBattlePassMissionProgress> a,ImmutableArray<LocalBattlePassMissionProgress> b)
        =>a.IsDefault?b.IsDefault:!b.IsDefault&&a.SequenceEqual(b);
    public override int GetHashCode()
    {
        var hash=new HashCode();hash.Add(DailyPeriod);hash.Add(WeeklyPeriod);hash.Add(LastLoginDay);hash.Add(DailyClaims);hash.Add(WeeklyClaims);
        hash.Add(SeasonDailyClaims);hash.Add(SeasonWeeklyClaims);hash.Add(WeeklyGainedExp);hash.Add(SeasonStartedWeekPeriod);
        foreach(var rows in new[]{Daily,Weekly,Season})if(!rows.IsDefault)foreach(var row in rows)hash.Add(row);
        return hash.ToHashCode();
    }
}

/// <summary>User-approved local test v1. Sampling is frozen in the account transaction, never repeated during commit validation.</summary>
public static class LocalBattlePassMissionRules
{
    public static LocalBattlePassMissionPlan PlanRefresh(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,DateTimeOffset now,bool countLogin=false,Random? random=null)
    {
        LocalAssetsRules.Validate(before,account);
        RequireRefreshPhase(account,countLogin);
        var selected=Refresh(before.Premium.BattlePass,definition,now,random);
        var next=countLogin?Apply(selected,definition,new(30),now):selected;
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.Refresh,
            CountLogin:countLogin,FrozenSelection:selected);
    }
    public static LocalBattlePassMissionPlan PlanClaim(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,int id,DateTimeOffset now,
        LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var next=Claim(before.Premium.BattlePass,definition,group,id,now);
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.Claim,Group:group,MissionId:id)
            {TownScene=townScene};
    }
    public static LocalBattlePassMissionPlan PlanClaimAll(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var next=ClaimAll(before.Premium.BattlePass,definition,now);
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.ClaimAll)
            {TownScene=townScene};
    }
    public static LocalBattlePassMissionPlan PlanShopVisit(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var next=ShopVisit(account,before.Premium.BattlePass,definition,now,townScene);
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.ShopVisit)
            {TownScene=townScene};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassMissionPlan plan)
    {
        LocalAssetsRules.Validate(before,account);LocalBattlePassState expected;
        if(plan.Operation==LocalBattlePassMissionOperation.Refresh)
        {
            RequireRefreshPhase(account,plan.CountLogin);
            if(plan.FrozenSelection is null||plan.MissionId!=0||plan.Group!=LocalBattlePassMissionGroup.Daily||plan.TownScene is not null)
                throw new InvalidDataException("Battle Pass mission refresh proof is incomplete");
            ValidateRefresh(before.Premium.BattlePass,plan.FrozenSelection,plan.Definition,plan.At);
            expected=plan.CountLogin?Apply(plan.FrozenSelection,plan.Definition,new(30),plan.At):plan.FrozenSelection;
        }
        else if(plan.Operation==LocalBattlePassMissionOperation.Claim)
        {
            if(plan.FrozenSelection is not null||plan.CountLogin)throw new InvalidDataException("Battle Pass mission claim contains unrelated progress");
            plan.TownScene?.RequireTown(account);
            expected=Claim(before.Premium.BattlePass,plan.Definition,plan.Group,plan.MissionId,plan.At);
        }
        else if(plan.Operation==LocalBattlePassMissionOperation.ClaimAll)
        {
            if(plan.FrozenSelection is not null||plan.CountLogin||plan.MissionId!=0||plan.Group!=LocalBattlePassMissionGroup.Daily)
                throw new InvalidDataException("Battle Pass batch mission claim contains unrelated progress");
            plan.TownScene?.RequireTown(account);
            expected=ClaimAll(before.Premium.BattlePass,plan.Definition,plan.At);
        }
        else if(plan.Operation==LocalBattlePassMissionOperation.ShopVisit)
        {
            if(plan.FrozenSelection is not null||plan.CountLogin||plan.MissionId!=0||plan.Group!=LocalBattlePassMissionGroup.Daily)
                throw new InvalidDataException("Battle Pass shop visit contains unrelated mission input");
            expected=ShopVisit(account,before.Premium.BattlePass,plan.Definition,plan.At,plan.TownScene);
        }
        else throw new InvalidDataException("Unknown Battle Pass mission transaction operation");
        if(!LocalItemRules.SameAssets(before with {Premium=before.Premium with {BattlePass=expected}},plan.Assets))
            throw new InvalidDataException("Battle Pass mission transaction differs from its complete account proof");
    }
    private static void RequireRefreshPhase(LocalAccountSnapshot account,bool countLogin)
    {
        if(!LocalEntryRules.CanTownSync(account))
            throw new InvalidDataException("Battle Pass login progress requires a successfully selected character");
    }
    public static int CurrentWeekIndex(LocalBattlePassMissionState state,LocalBattlePassDefinition definition)
    {
        if(!definition.UsesRepeatMissions||state.WeeklyPeriod<=0)return 0;
        long startWeek=state.SeasonStartedWeekPeriod>0?state.SeasonStartedWeekPeriod:state.WeeklyPeriod;
        if(state.WeeklyPeriod<=startWeek)return 0;
        long diffWeeks=(state.WeeklyPeriod-startWeek)/(7L*86400L);
        int maxIndex=definition.WeeklyGainableExp.IsDefaultOrEmpty?10:definition.WeeklyGainableExp.Length-1;
        return (int)Math.Clamp(diffWeeks,0L,Math.Max(0,maxIndex));
    }
    public static int WeeklyExpCap(LocalBattlePassMissionState state,LocalBattlePassDefinition definition)
        =>definition.WeeklyExpCap(CurrentWeekIndex(state,definition));
    public static long DailyPeriod(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    }
    public static long WeeklyPeriod(DateTimeOffset now)
    {
        var daily=DateTimeOffset.FromUnixTimeSeconds(DailyPeriod(now)).ToOffset(TimeSpan.FromHours(8));
        return daily.AddDays(-(((int)daily.DayOfWeek+6)%7)).ToUnixTimeSeconds();
    }
    public static ImmutableArray<LocalBattlePassMissionProgress> Rows(LocalBattlePassMissionState state,LocalBattlePassMissionGroup group)=>group switch
    {LocalBattlePassMissionGroup.Daily=>state.Daily,LocalBattlePassMissionGroup.Weekly=>state.Weekly,LocalBattlePassMissionGroup.Season=>state.Season,_=>throw new InvalidDataException("Invalid Battle Pass mission group")};
    public static void Validate(LocalBattlePassMissionState state)
    {
        // These persisted Int64 period keys are not sent in the 505-byte mission
        // packet. The signed N108 deadline limit must not expire permanent seasons.
        long maximumPeriod=new DateTimeOffset(9999,12,31,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(state is null||state.DailyPeriod<0||state.DailyPeriod>maximumPeriod||state.WeeklyPeriod<0||state.WeeklyPeriod>maximumPeriod||state.LastLoginDay<0||state.DailyClaims<0||state.WeeklyClaims<0
            ||state.SeasonDailyClaims<0||state.SeasonWeeklyClaims<0||state.WeeklyGainedExp<0||state.SeasonStartedWeekPeriod<0||state.SeasonStartedWeekPeriod>maximumPeriod
            ||state.Daily.IsDefault||state.Weekly.IsDefault||state.Season.IsDefault)
            throw new InvalidDataException("Invalid saved Battle Pass mission state");
        bool empty=state.DailyPeriod==0&&state.WeeklyPeriod==0;
        if(empty)
        {
            ValidateRows(state.Daily,0);ValidateRows(state.Weekly,0);ValidateRows(state.Season,0);
        }
        else
        {
            if(state.Daily.Length is not (3 or 6)||state.Weekly.Length is not (6 or 13)||state.Season.Length is not (10 or 30))
                throw new InvalidDataException("Invalid saved Battle Pass mission selection");
            ValidateRows(state.Daily,state.Daily.Length);ValidateRows(state.Weekly,state.Weekly.Length);ValidateRows(state.Season,state.Season.Length);
        }
        if(empty&&(state.LastLoginDay!=0||state.DailyClaims!=0||state.WeeklyClaims!=0||state.SeasonDailyClaims!=0||state.SeasonWeeklyClaims!=0||state.WeeklyGainedExp!=0||state.SeasonStartedWeekPeriod!=0)
            ||!empty&&(state.DailyPeriod==0||state.WeeklyPeriod==0||state.DailyPeriod<state.WeeklyPeriod||state.DailyPeriod-state.WeeklyPeriod>=7*86400
                ||DailyPeriod(DateTimeOffset.FromUnixTimeSeconds(state.DailyPeriod))!=state.DailyPeriod
                ||WeeklyPeriod(DateTimeOffset.FromUnixTimeSeconds(state.WeeklyPeriod))!=state.WeeklyPeriod)
            ||state.DailyClaims!=state.Daily.Count(r=>r.Claimed)||state.WeeklyClaims!=state.Weekly.Count(r=>r.Claimed)
            ||state.SeasonDailyClaims<state.DailyClaims||state.SeasonWeeklyClaims<state.WeeklyClaims
            ||state.LastLoginDay>state.DailyPeriod)
            throw new InvalidDataException("Inconsistent Battle Pass mission period or claim count");
    }
    private static void ValidateRows(ImmutableArray<LocalBattlePassMissionProgress> rows,int count)
    {
        if(rows.Length!=count||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length
            ||rows.Any(r=>r.Id is <1 or >ushort.MaxValue||r.Progress<0))throw new InvalidDataException("Invalid saved Battle Pass mission selection");
    }
    private static void ValidateDefinition(LocalBattlePassDefinition definition)
    {
        int dailyCount=definition.DailyMissionCount,weeklyCount=definition.WeeklyMissionCount,seasonCount=definition.SeasonMissionCount;
        if(dailyCount is not (3 or 6)||weeklyCount is not (6 or 13)||seasonCount is not (10 or 30)
            ||definition.GoldenMissionExpRatio<1||definition.WeeklyMissionRewardLimit<1||definition.WeeklyMissionRewardLimit>weeklyCount
            ||definition.Missions.IsEmpty||definition.Missions.Any(pair=>pair.Key is <1 or >ushort.MaxValue||pair.Value.Id!=pair.Key
                ||pair.Value.Target<=0||pair.Value.Experience<=0||pair.Value.EventType<0||pair.Value.Parameter< -1||string.IsNullOrWhiteSpace(pair.Value.Title)))
            throw new InvalidDataException("Battle Pass local mission policy has incomplete PVF definitions");
        if(!ValidRows(definition.DailyMissionRows,definition,dailyCount).Any()||!ValidRows(definition.WeeklyMissionRows,definition,weeklyCount).Any()
                ||definition.SeasonMissionIds.IsDefault||definition.SeasonMissionIds.Length!=seasonCount||definition.SeasonMissionIds.Distinct().Count()!=seasonCount
                ||definition.SeasonMissionIds.Any(id=>!definition.Missions.ContainsKey(id)))
            throw new InvalidDataException("Battle Pass PVF has no complete unambiguous mission combinations");
    }
    private static IEnumerable<ImmutableArray<int>> ValidRows(ImmutableArray<ImmutableArray<int>> rows,LocalBattlePassDefinition definition,int width)
        =>rows.IsDefault?[]:rows.Where(row=>!row.IsDefault&&row.Length==width&&row.Distinct().Count()==width&&row.All(id=>definition.Missions.ContainsKey(id)));
    private static void ValidateResources(LocalBattlePassMissionState state,LocalBattlePassDefinition definition)
    {
        Validate(state);ValidateDefinition(definition);
        if(state.DailyPeriod!=0&&(!ValidRows(definition.DailyMissionRows,definition,definition.DailyMissionCount).Any(row=>row.SequenceEqual(state.Daily.Select(r=>r.Id)))
            ||!ValidRows(definition.WeeklyMissionRows,definition,definition.WeeklyMissionCount).Any(row=>row.SequenceEqual(state.Weekly.Select(r=>r.Id)))
            ||!definition.SeasonMissionIds.SequenceEqual(state.Season.Select(r=>r.Id))))
            throw new InvalidDataException("Saved Battle Pass missions differ from their complete PVF combination");
        if(state.WeeklyClaims>definition.WeeklyMissionRewardLimit
            ||state.Daily.Concat(state.Season).Any(r=>r.Progress>definition.Missions[r.Id].Target||r.Claimed&&r.Progress!=definition.Missions[r.Id].Target)
            ||(!definition.UsesRepeatMissions
                ?state.Weekly.Any(r=>r.Progress>definition.Missions[r.Id].Target||r.Claimed&&r.Progress!=definition.Missions[r.Id].Target)
                :state.Weekly.Any(r=>r.Progress>(long)definition.Missions[r.Id].Target*1000L||r.Claimed&&r.Progress!=definition.Missions[r.Id].Target)))
            throw new InvalidDataException("Saved Battle Pass mission progress exceeds its PVF target");
    }
    public static LocalBattlePassState Refresh(LocalBattlePassState state,LocalBattlePassDefinition definition,DateTimeOffset now,Random? random=null)
    {
        definition.Schedule.RequireActive(now);var bound=LocalBattlePassRules.Bind(state,definition);var current=bound.MissionState;
        ValidateResources(current,definition);long day=DailyPeriod(now),week=WeeklyPeriod(now);
        if(day<current.DailyPeriod||week<current.WeeklyPeriod)throw new InvalidDataException("Battle Pass clock moved before saved mission period");
        if(day==current.DailyPeriod&&week==current.WeeklyPeriod)return bound;
        random??=Random.Shared;
        long seasonStart=current.SeasonStartedWeekPeriod>0?current.SeasonStartedWeekPeriod:week;
        var next=current with
        {
            DailyPeriod=day,WeeklyPeriod=week,
            SeasonStartedWeekPeriod=seasonStart,
            Daily=day==current.DailyPeriod?current.Daily:Select(definition,LocalBattlePassMissionGroup.Daily,random),
            Weekly=week==current.WeeklyPeriod?current.Weekly:Select(definition,LocalBattlePassMissionGroup.Weekly,random),
            Season=current.Season.IsEmpty?Select(definition,LocalBattlePassMissionGroup.Season,random):current.Season,
            DailyClaims=day==current.DailyPeriod?current.DailyClaims:0,
            WeeklyClaims=week==current.WeeklyPeriod?current.WeeklyClaims:0,
            WeeklyGainedExp=week==current.WeeklyPeriod?current.WeeklyGainedExp:0
        };
        return bound with {MissionState=next};
    }
    private static ImmutableArray<LocalBattlePassMissionProgress> Select(LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,Random random)
    {
        if(group==LocalBattlePassMissionGroup.Season)return definition.SeasonMissionIds.Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray();
        var candidates=ValidRows(group==LocalBattlePassMissionGroup.Daily?definition.DailyMissionRows:definition.WeeklyMissionRows,
            definition,group==LocalBattlePassMissionGroup.Daily?definition.DailyMissionCount:definition.WeeklyMissionCount).ToArray();
        return candidates[random.Next(candidates.Length)].Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray();
    }
    public static void ValidateRefresh(LocalBattlePassState before,LocalBattlePassState after,LocalBattlePassDefinition definition,DateTimeOffset now)
    {
        definition.Schedule.RequireActive(now);var bound=LocalBattlePassRules.Bind(before,definition);
        ValidateResources(bound.MissionState,definition);ValidateResources(after.MissionState,definition);
        var old=bound.MissionState;var next=after.MissionState;long day=DailyPeriod(now),week=WeeklyPeriod(now);
        bool unchangedPeriod=day==old.DailyPeriod&&week==old.WeeklyPeriod;
        long expectedStart=unchangedPeriod?old.SeasonStartedWeekPeriod:(old.SeasonStartedWeekPeriod>0?old.SeasonStartedWeekPeriod:week);
        int expectedWeeklyExp=week==old.WeeklyPeriod?old.WeeklyGainedExp:0;
        if(day<old.DailyPeriod||week<old.WeeklyPeriod||next.DailyPeriod!=day||next.WeeklyPeriod!=week
            ||next.SeasonStartedWeekPeriod!=expectedStart||next.WeeklyGainedExp!=expectedWeeklyExp
            ||(bound with {MissionState=next})!=after||old.LastLoginDay!=next.LastLoginDay
            ||old.SeasonDailyClaims!=next.SeasonDailyClaims||old.SeasonWeeklyClaims!=next.SeasonWeeklyClaims)
            throw new InvalidDataException("Battle Pass refresh changed unrelated account state");
        bool SameOrFresh(ImmutableArray<LocalBattlePassMissionProgress> a,ImmutableArray<LocalBattlePassMissionProgress> b,bool same)
            =>same?a.SequenceEqual(b):b.All(r=>r.Progress==0&&!r.Claimed);
        if(!SameOrFresh(old.Daily,next.Daily,day==old.DailyPeriod)||!SameOrFresh(old.Weekly,next.Weekly,week==old.WeeklyPeriod)
            ||!SameOrFresh(old.Season,next.Season,!old.Season.IsEmpty))throw new InvalidDataException("Battle Pass refresh rerolled or forged progress");
    }
    private static LocalBattlePassState RequireCurrent(LocalBattlePassState state,LocalBattlePassDefinition definition,DateTimeOffset now)
    {
        definition.Schedule.RequireActive(now);state=LocalBattlePassRules.Bind(state,definition);ValidateResources(state.MissionState,definition);
        if(state.MissionState.DailyPeriod!=DailyPeriod(now)||state.MissionState.WeeklyPeriod!=WeeklyPeriod(now))
            throw new InvalidDataException("Battle Pass mission period requires an explicit persisted refresh");
        return state;
    }
    private static LocalBattlePassState ShopVisit(LocalAccountSnapshot account,LocalBattlePassState state,
        LocalBattlePassDefinition definition,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        townScene?.RequireTown(account);
        if(!LocalChannelTownScene.ReadyTown(account,townScene)||account.Selected is null)
            throw new InvalidDataException("Battle Pass shop visit requires a ready town");
        state=RequireCurrent(state,definition,now);
        // D10960 reports only mission ID 2, and searches the daily/weekly lists.
        // Its client-side accumulated argument is not a quantity to add or set.
        if(!definition.Missions.TryGetValue(2,out var mission)||mission.EventType!=11||mission.Parameter!=-1
            ||!state.MissionState.Daily.Concat(state.MissionState.Weekly).Any(row=>row.Id==2))
            throw new InvalidDataException("Battle Pass shop-visit mission is absent from the current period");
        ImmutableArray<LocalBattlePassMissionProgress> Update(ImmutableArray<LocalBattlePassMissionProgress> rows)=>rows.Select(row=>
            row.Id==2&&!row.Claimed?row with {Progress=(int)Math.Min(mission.Target,(long)row.Progress+1)}:row).ToImmutableArray();
        return state with {MissionState=state.MissionState with
            {Daily=Update(state.MissionState.Daily),Weekly=Update(state.MissionState.Weekly)}};
    }
    public static LocalBattlePassState Apply(LocalBattlePassState state,LocalBattlePassDefinition definition,LocalBattlePassMissionEvent fact,DateTimeOffset now)
    {
        state=RequireCurrent(state,definition,now);
        if(fact.Count<=0||fact.Parameter< -1||fact.EventType<0||fact.EventType==36)
            throw new InvalidDataException("Invalid authoritative Battle Pass mission event");
        var progress=state.MissionState;
        if(fact.EventType==30)
        {
            if(fact.Count!=1||fact.Parameter!=-1)throw new InvalidDataException("Login event must represent one authoritative login date");
            if(progress.LastLoginDay==progress.DailyPeriod)return state;
            progress=progress with {LastLoginDay=progress.DailyPeriod};
        }
        return state with {MissionState=Advance(progress,definition,fact)};
    }
    private static LocalBattlePassMissionState Advance(LocalBattlePassMissionState state,LocalBattlePassDefinition definition,LocalBattlePassMissionEvent fact)
    {
        ImmutableArray<LocalBattlePassMissionProgress> Update(ImmutableArray<LocalBattlePassMissionProgress> rows,bool repeatable)=>rows.Select(row=>
        {
            var m=definition.Missions[row.Id];
            if(row.Claimed||m.EventType!=fact.EventType||m.Parameter!=fact.Parameter)return row;
            long cap=repeatable?Math.Min((long)int.MaxValue,(long)m.Target*1000L):m.Target;
            return row with {Progress=(int)Math.Min(cap,(long)row.Progress+fact.Count)};
        }).ToImmutableArray();
        var next=state with {Daily=Update(state.Daily,false),Weekly=Update(state.Weekly,definition.UsesRepeatMissions),Season=Update(state.Season,false)};
        return next==state?state:next;
    }
    public static LocalBattlePassState Claim(LocalBattlePassState state,LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,int id,DateTimeOffset now)
    {
        state=RequireCurrent(state,definition,now);var current=state.MissionState;var rows=Rows(current,group);
        int index=-1;for(int i=0;i<rows.Length;i++)if(rows[i].Id==id){index=i;break;}
        if(index<0||rows[index].Claimed)
            throw new InvalidDataException("Battle Pass mission is absent, incomplete, already claimed or capped");
        var mission=definition.Missions[id];
        if(definition.UsesRepeatMissions&&group==LocalBattlePassMissionGroup.Weekly)
        {
            int cap=WeeklyExpCap(current,definition);
            if(rows[index].Progress<mission.Target||current.WeeklyGainedExp>=cap)
                throw new InvalidDataException("Battle Pass mission is absent, incomplete, already claimed or capped");
            int granted=Math.Min(mission.Experience,cap-current.WeeklyGainedExp);
            rows=rows.SetItem(index,rows[index] with {Progress=rows[index].Progress-mission.Target,Claimed=false});
            current=current with
            {
                Weekly=rows,
                SeasonWeeklyClaims=checked(current.SeasonWeeklyClaims+1),
                WeeklyGainedExp=checked(current.WeeklyGainedExp+granted)
            };
            current=Advance(current,definition,new(36,1,(int)group));
            return AddExperience(state with {MissionState=current},definition,granted);
        }
        if(rows[index].Progress!=mission.Target
            ||group==LocalBattlePassMissionGroup.Weekly&&current.WeeklyClaims>=definition.WeeklyMissionRewardLimit)
            throw new InvalidDataException("Battle Pass mission is absent, incomplete, already claimed or capped");
        rows=rows.SetItem(index,rows[index] with {Claimed=true});
        current=group switch
        {
            LocalBattlePassMissionGroup.Daily=>current with {Daily=rows,DailyClaims=current.DailyClaims+1,SeasonDailyClaims=checked(current.SeasonDailyClaims+1)},
            LocalBattlePassMissionGroup.Weekly=>current with {Weekly=rows,WeeklyClaims=current.WeeklyClaims+1,SeasonWeeklyClaims=checked(current.SeasonWeeklyClaims+1)},
            _=>current with {Season=rows}
        };
        if(group is LocalBattlePassMissionGroup.Daily or LocalBattlePassMissionGroup.Weekly)
            current=Advance(current,definition,new(36,1,(int)group));
        int experience=checked(mission.Experience*(group==LocalBattlePassMissionGroup.Daily&&state.Advanced?definition.GoldenMissionExpRatio:1));
        if(definition.UsesRepeatMissions&&group==LocalBattlePassMissionGroup.Daily)
        {
            int cap=WeeklyExpCap(current,definition);
            int remaining=Math.Max(0,cap-current.WeeklyGainedExp);
            experience=Math.Min(experience,remaining);
            current=current with {WeeklyGainedExp=checked(current.WeeklyGainedExp+experience)};
        }
        return AddExperience(state with {MissionState=current},definition,experience);
    }
    public static LocalBattlePassState ClaimAll(LocalBattlePassState state,LocalBattlePassDefinition definition,DateTimeOffset now)
    {
        state=RequireCurrent(state,definition,now);
        var current=state.MissionState;
        int totalExperience=0;
        bool claimedAny=false;
        int weeklyCap=definition.UsesRepeatMissions?WeeklyExpCap(current,definition):int.MaxValue;

        var dailyRows=current.Daily;
        for(int i=0;i<dailyRows.Length;i++)
        {
            var row=dailyRows[i];
            var mission=definition.Missions[row.Id];
            if(row.Claimed||row.Progress<mission.Target)continue;
            int rawExp=checked(mission.Experience*(state.Advanced?definition.GoldenMissionExpRatio:1));
            int gained=rawExp;
            if(definition.UsesRepeatMissions)
            {
                if(current.WeeklyGainedExp>=weeklyCap)continue;
                gained=Math.Min(rawExp,weeklyCap-current.WeeklyGainedExp);
                current=current with {WeeklyGainedExp=checked(current.WeeklyGainedExp+gained)};
            }
            dailyRows=dailyRows.SetItem(i,row with {Claimed=true});
            current=current with {Daily=dailyRows,DailyClaims=current.DailyClaims+1,SeasonDailyClaims=checked(current.SeasonDailyClaims+1)};
            current=Advance(current,definition,new(36,1,(int)LocalBattlePassMissionGroup.Daily));
            dailyRows=current.Daily;
            totalExperience=checked(totalExperience+gained);
            claimedAny=true;
        }

        var weeklyRows=current.Weekly;
        for(int i=0;i<weeklyRows.Length;i++)
        {
            var row=weeklyRows[i];
            var mission=definition.Missions[row.Id];
            if(definition.UsesRepeatMissions)
            {
                while(row.Progress>=mission.Target&&current.WeeklyGainedExp<weeklyCap)
                {
                    int gained=Math.Min(mission.Experience,weeklyCap-current.WeeklyGainedExp);
                    row=row with {Progress=row.Progress-mission.Target,Claimed=false};
                    weeklyRows=weeklyRows.SetItem(i,row);
                    current=current with
                    {
                        Weekly=weeklyRows,
                        SeasonWeeklyClaims=checked(current.SeasonWeeklyClaims+1),
                        WeeklyGainedExp=checked(current.WeeklyGainedExp+gained)
                    };
                    current=Advance(current,definition,new(36,1,(int)LocalBattlePassMissionGroup.Weekly));
                    weeklyRows=current.Weekly;
                    row=weeklyRows[i];
                    totalExperience=checked(totalExperience+gained);
                    claimedAny=true;
                }
            }
            else
            {
                if(row.Claimed||row.Progress<mission.Target||current.WeeklyClaims>=definition.WeeklyMissionRewardLimit)continue;
                weeklyRows=weeklyRows.SetItem(i,row with {Claimed=true});
                current=current with {Weekly=weeklyRows,WeeklyClaims=current.WeeklyClaims+1,SeasonWeeklyClaims=checked(current.SeasonWeeklyClaims+1)};
                current=Advance(current,definition,new(36,1,(int)LocalBattlePassMissionGroup.Weekly));
                weeklyRows=current.Weekly;
                totalExperience=checked(totalExperience+mission.Experience);
                claimedAny=true;
            }
        }

        var seasonRows=current.Season;
        for(int i=0;i<seasonRows.Length;i++)
        {
            var row=seasonRows[i];
            var mission=definition.Missions[row.Id];
            if(row.Claimed||row.Progress<mission.Target)continue;
            seasonRows=seasonRows.SetItem(i,row with {Claimed=true});
            current=current with {Season=seasonRows};
            totalExperience=checked(totalExperience+mission.Experience);
            claimedAny=true;
        }

        if(!claimedAny)
            throw new InvalidDataException("No completed Battle Pass mission is claimable");
        return AddExperience(state with {MissionState=current},definition,totalExperience);
    }
    public static LocalBattlePassState AddExperience(LocalBattlePassState state,LocalBattlePassDefinition definition,int amount)
    {
        state=LocalBattlePassRules.Bind(state,definition);
        if(amount<0)throw new InvalidDataException("Negative Battle Pass experience");
        long experience=(long)state.Experience+amount;int level=state.Level;
        while(level<definition.MaxLevel)
        {
            int required=definition.Experience[level-1];if(required<=0)throw new InvalidDataException("Battle Pass experience table is invalid");
            if(experience<required)break;experience-=required;level++;
        }
        if(experience>int.MaxValue)throw new InvalidDataException("Battle Pass experience exceeds persisted range");
        return state with {Level=level,Experience=(int)experience};
    }
}

using System.Globalization;

namespace Serve100.Game;

// Character-owned daily collection cycle. UTC+8 06:00 is a confirmed game rule
// and uses the existing game-day calculation. Legacy-save migration is separate.
public static class LocalDailyQuestRules
{
    // Only the 110 Dusky Island proof changes cadence. Leave the PVF objective,
    // prerequisites, reward rows and every other proof / legion quest alone.
    private const ushort DuskyProof=22544;
    private static bool IsDuskyProof(LocalQuestDefinition q)=>q.Id==DuskyProof&&q.Client110Verified
        &&q.Kind==LocalQuestKind.LegionContentClear&&q.ObjectiveType=="legion operation clear"
        &&q.Data is [103,17,1]&&!q.AccountShared&&q.UnsupportedReason is null&&!q.HasUnsupportedEligibility;

    public static bool DuskyRefreshDue(LocalQuestState state,ILocalQuestCatalog quests,DateTimeOffset now)=>
        state.Cleared.ContainsKey(DuskyProof)&&state.DuskyProofWeek<Client110WeeklyLimits.Week(now)
        &&quests.Get(DuskyProof) is {} quest&&IsDuskyProof(quest);

    private static LocalGameplayProfile RefreshDuskyProof(LocalGameplayProfile profile,ILocalQuestCatalog quests,DateTimeOffset now)
    {
        var state=profile.Quests;
        if(!state.Cleared.ContainsKey(DuskyProof)&&!state.Active.ContainsKey(DuskyProof))return profile;
        if(quests.Get(DuskyProof) is not {} quest||!IsDuskyProof(quest))return profile;
        long week=Client110WeeklyLimits.Week(now),prior=state.DuskyProofWeek;
        if(prior!=0&&(prior<0||prior>DateTime.MaxValue.Ticks||prior%TimeSpan.TicksPerDay!=0
            ||new DateTime(prior).DayOfWeek!=DayOfWeek.Thursday))
            throw new InvalidDataException("Saved Dusky Island quest week is invalid");
        if(prior>=week)return profile;
        // Undated claims remain spent for their first observed week. Keep any
        // unclaimed proof across reset and charge it to the week of turn-in.
        return profile with {Quests=state with {DuskyProofWeek=week,
            Cleared=prior==0?state.Cleared:state.Cleared.Remove(DuskyProof)}};
    }

    // These quests already had dated receipts before the cycle was expanded.
    private static bool WasDaily(ushort id)=>id is 2683 or 2901 or 2902 or 4099 or 4100 or 8714 or 10019;
    public static bool Supported(LocalQuestDefinition q)=>q.UnsupportedReason is null&&!q.HasUnsupportedEligibility
        &&(q.Grade=="daily mission"||LocalDailyHuntQuestRules.Regional(q))&&q.Kind is LocalQuestKind.MeetNpc or LocalQuestKind.Seeking or LocalQuestKind.HuntEnemy
            or LocalQuestKind.HuntMonster or LocalQuestKind.ClearMap or LocalQuestKind.ClearCondition or LocalQuestKind.RaidPhaseClear
        &&q.Parent==0&&q.Children.IsEmpty&&q.AwakeningAward is null&&q.AdvancementChain==0&&q.CascadeClear.IsEmpty
        &&q.SkillEffects.IsEmpty&&q.TpAward==0&&q.SelectionRewardRows.IsEmpty&&q.AcceptItems.IsEmpty;

    public static LocalGameplayProfile Refresh(LocalGameplayProfile profile,ILocalQuestCatalog quests,DateTimeOffset now,bool force=false)
    {
        profile=RefreshDuskyProof(profile,quests,now);
        var state=profile.Quests;long prior=state.DailyDay;
        long expandedSince=state.DailyCycleExpandedSince;
        if(prior!=0&&!ValidDay(prior)||expandedSince!=0&&(!ValidDay(expandedSince)||expandedSince>prior))
            throw new InvalidDataException("Saved daily quest period is invalid");
        bool Relevant(ushort id)=>quests.Get(id) is {} q&&Supported(q);
        if(prior==0&&!force&&!state.Cleared.Keys.Any(Relevant)&&!state.Active.Keys.Any(Relevant))return profile;
        long day=Math.Max(prior,LocalProgressionRules.DayKey(now));
        if(day==prior&&expandedSince!=0)return profile;
        // Old undated claims keep their flags through the first observed day.
        // The seven original timed quests may advance from an existing day.
        var cleared=prior==0||day==prior?state.Cleared:state.Cleared.RemoveRange(
            state.Cleared.Keys.Where(id=>Relevant(id)&&(expandedSince!=0||WasDaily(id))));
        return profile with {Quests=state with
            {DailyDay=day,DailyCycleExpandedSince=expandedSince==0?day:expandedSince,Cleared=cleared}};
    }

    private static bool ValidDay(long day)=>DateOnly.TryParseExact(day.ToString(CultureInfo.InvariantCulture),
        "yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _);

    public static bool CanReplayUndatedClaim(LocalQuestState state,LocalQuestDefinition quest)
        =>state.Cleared.GetValueOrDefault(quest.Id)!=0&&(IsDuskyProof(quest)&&state.DuskyProofWeek!=0
            ||Supported(quest)&&!WasDaily(quest.Id)&&state.DailyDay!=0&&state.DailyDay==state.DailyCycleExpandedSince);

    internal static string StandardCompletionKey(LocalQuestState state,ushort id)
        =>id==DuskyProof&&state.DuskyProofWeek!=0
            ?FormattableString.Invariant($"quest:{id}:week:{state.DuskyProofWeek}")
            :FormattableString.Invariant($"quest:{id}");

    public static string CompletionKey(LocalGameplayProfile profile,LocalQuestDefinition q)
    {
        if(!Supported(q))return LocalExpertJobRules.QuestCompletionKey(profile,q.Id);
        if(profile.Quests.DailyDay==0)throw new InvalidDataException("Daily quest cycle was not prepared");
        return DatedCompletionKey(q.Id,profile.Quests.DailyDay);
    }
    internal static string DatedCompletionKey(ushort quest,long day)=>FormattableString.Invariant($"quest-daily:{quest}:{day}");
}

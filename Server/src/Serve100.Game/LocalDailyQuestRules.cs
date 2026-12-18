using System.Globalization;

namespace Serve100.Game;

// Character-owned daily collection cycle. UTC+8 06:00 is a confirmed game rule
// and uses the existing game-day calculation. Legacy-save migration is separate.
public static class LocalDailyQuestRules
{
    // These quests already had dated receipts before the cycle was expanded.
    private static bool WasDaily(ushort id)=>id is 2683 or 2901 or 2902 or 4099 or 4100 or 8714 or 10019;
    public static bool Supported(LocalQuestDefinition q)=>q.UnsupportedReason is null&&!q.HasUnsupportedEligibility
        &&(q.Grade=="daily mission"||LocalDailyHuntQuestRules.Regional(q))&&q.Kind is LocalQuestKind.MeetNpc or LocalQuestKind.Seeking or LocalQuestKind.HuntEnemy
            or LocalQuestKind.HuntMonster or LocalQuestKind.ClearMap or LocalQuestKind.ClearCondition or LocalQuestKind.RaidPhaseClear
        &&q.Parent==0&&q.Children.IsEmpty&&q.AwakeningAward is null&&q.AdvancementChain==0&&q.CascadeClear.IsEmpty
        &&q.SkillEffects.IsEmpty&&q.TpAward==0&&q.SelectionRewardRows.IsEmpty&&q.AcceptItems.IsEmpty;

    public static LocalGameplayProfile Refresh(LocalGameplayProfile profile,ILocalQuestCatalog quests,DateTimeOffset now,bool force=false)
    {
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
        =>Supported(quest)&&!WasDaily(quest.Id)&&state.DailyDay!=0&&state.DailyDay==state.DailyCycleExpandedSince
            &&state.Cleared.GetValueOrDefault(quest.Id)!=0;

    public static string CompletionKey(LocalGameplayProfile profile,LocalQuestDefinition q)
    {
        if(!Supported(q))return LocalExpertJobRules.QuestCompletionKey(profile,q.Id);
        if(profile.Quests.DailyDay==0)throw new InvalidDataException("Daily quest cycle was not prepared");
        return DatedCompletionKey(q.Id,profile.Quests.DailyDay);
    }
    internal static string DatedCompletionKey(ushort quest,long day)=>FormattableString.Invariant($"quest-daily:{quest}:{day}");
}

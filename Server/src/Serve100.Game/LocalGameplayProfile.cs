using System.Collections.Immutable;

namespace Serve100.Game;

// One durable value on LocalCharacter; this is not a second session owner.
public sealed partial record LocalGameplayProfile(ImmutableArray<LocalLearnedSkill> Skills,
    LocalProgressionState Progression, LocalQuestState Quests, bool Initialized=false)
{
    public static LocalGameplayProfile Empty { get; }=new([],LocalProgressionState.Empty,LocalQuestState.Empty);
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalExpertJobState? ExpertJob {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint ExpertJobGiveUpCount {get;init;}
    public byte ClassReplacementCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTutorialProgress? Tutorial {get;init;}
}
public sealed record LocalLearnedSkill(ushort Id,byte Level,ushort Slot);
public sealed record LocalProgressionState(ulong Experience,ushort Sp,ushort Tp,byte GrowType,
    ushort Fatigue,ushort FatigueLimit,long FatigueDay,uint Hp,uint Mp)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalExperiencePresentationPolicy? ExperiencePresentation {get;init;}
    public LocalExperiencePresentation Present(byte level)=>ExperiencePresentation?.Project(level,Experience)??new(Experience,0,0);
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LuckPoints {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LuckPlayMinutes {get;init;}
    public static LocalProgressionState Empty { get; }=new(0,0,0,0,156,156,0,0,0);
}
public sealed record LocalActiveQuest(string ObjectiveHash,ImmutableArray<uint> Remaining,
    ImmutableHashSet<string> Receipts,ushort? Answer=null,bool NpcMet=false,uint UsedItemCount=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RaidAcceptedAt {get;init;}
}
public sealed record LocalQuestState(ImmutableDictionary<ushort,LocalActiveQuest> Active,
    ImmutableDictionary<ushort,byte> Cleared)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyDay {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyCycleExpandedSince {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DuskyProofWeek {get;init;}
    public static LocalQuestState Empty { get; }=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,
        ImmutableDictionary<ushort,byte>.Empty);
}

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<ushort>? SkippedCinematics {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<ushort>? QuestNotifications {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? StoryDigestLevel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<int>? ReadSynopses {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<uint,byte>? DungeonAndLifeTutorials {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? GrowthGuideWeaponSelection {get;init;}
}
public sealed record LocalCinematicSkipCommand(ushort Movie) : SessionCommand;
public sealed record LocalQuestNotificationsCommand(ImmutableArray<ushort> Quests) : SessionCommand;
public sealed record LocalStoryDigestUpdateCommand : SessionCommand;
public sealed record LocalSynopsisReadCommand(int SynopsisId) : SessionCommand;
public sealed record LocalDungeonAndLifeTutorialCommand(uint TutorialId,byte Step) : SessionCommand;
public sealed record LocalGrowthGuideWeaponCommand(byte WeaponSelectionPlus1) : SessionCommand;

public static class LocalClientPreferences
{
    public static LocalGameplayProfile Skip(LocalGameplayProfile profile,ushort movie)
    {
        if(movie>=30000)throw new InvalidDataException("Movie identity exceeds the native flag table");
        var previous=profile.SkippedCinematics??[];
        if(previous.IsDefault || previous.Length>30000 || previous.Any(id=>id>=30000) || previous.Distinct().Count()!=previous.Length)
            throw new InvalidDataException("Saved cinematic flags are invalid");
        return previous.Contains(movie)?profile:profile with {SkippedCinematics=previous.Add(movie).Sort()};
    }
    public static LocalGameplayProfile Track(LocalGameplayProfile profile,ImmutableArray<ushort> quests)
    {
        if(quests.IsDefault || quests.Length>4 || quests.Any(id=>id is 0 or >=30000) || quests.Distinct().Count()!=quests.Length)
            throw new InvalidDataException("Quest reminders exceed native bounds");
        var previous=profile.QuestNotifications??[];
        return previous.AsSpan().SequenceEqual(quests.AsSpan())?profile:profile with {QuestNotifications=quests};
    }
    public static LocalGameplayProfile MarkStoryDigestSeen(LocalGameplayProfile profile,byte characterLevel)
    {
        if(characterLevel==0)return profile;
        if(profile.StoryDigestLevel is <0)throw new InvalidDataException("Saved story digest level is invalid");
        int target=Math.Max(profile.StoryDigestLevel??0,characterLevel);
        return profile.StoryDigestLevel==target?profile:profile with {StoryDigestLevel=target};
    }
    public static LocalGameplayProfile MarkSynopsisRead(LocalGameplayProfile profile,int synopsisId)
    {
        if(synopsisId<0)throw new InvalidDataException("Synopsis identity cannot be negative");
        var previous=profile.ReadSynopses??[];
        if(previous.IsDefault || previous.Length>short.MaxValue || previous.Any(id=>id<0) || previous.Distinct().Count()!=previous.Length)
            throw new InvalidDataException("Saved synopsis flags are invalid");
        if(previous.Contains(synopsisId))return profile;
        if(previous.Length>=short.MaxValue)throw new InvalidDataException("Saved synopsis flags exceed wire limit");
        return profile with {ReadSynopses=previous.Add(synopsisId).Sort()};
    }
    public static LocalGameplayProfile MarkDungeonAndLifeTutorial(LocalGameplayProfile profile,uint tutorialId,byte step)
    {
        if(tutorialId==0)throw new InvalidDataException("Dungeon-and-life tutorial identity cannot be zero");
        byte normalizedStep=step==0?(byte)1:step;
        var previous=profile.DungeonAndLifeTutorials??ImmutableDictionary<uint,byte>.Empty;
        if(previous.Count>byte.MaxValue || previous.ContainsKey(0))
            throw new InvalidDataException("Saved dungeon-and-life tutorial flags are invalid");
        if(previous.TryGetValue(tutorialId,out byte existing) && existing>=normalizedStep)return profile;
        if(!previous.ContainsKey(tutorialId) && previous.Count>=byte.MaxValue)
            throw new InvalidDataException("Saved dungeon-and-life tutorial flags exceed wire limit");
        return profile with {DungeonAndLifeTutorials=previous.SetItem(tutorialId,normalizedStep)};
    }
    public static LocalGameplayProfile SaveGrowthGuideWeapon(LocalGameplayProfile profile,byte weaponSelectionPlus1)
    {
        if(weaponSelectionPlus1>(byte)sbyte.MaxValue)throw new InvalidDataException("Growth guide weapon selection exceeds signed byte bound");
        if((profile.GrowthGuideWeaponSelection??0)==weaponSelectionPlus1)return profile;
        return profile with {GrowthGuideWeaponSelection=weaponSelectionPlus1};
    }
}

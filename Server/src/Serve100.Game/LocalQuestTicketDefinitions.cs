using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalQuestTicketKind { FirstAwakening,SecondAwakening,ThirdAwakening,AnyQuest,Quest,Achievement,All,Assist,Epic,Side,Gm,LevelUp }

// Acquisition and use keep separate level contracts: native ticket resources can
// declare minimum0, while an intact ordinary inventory template starts at1.
public sealed record LocalQuestTicketDefinition(uint TemplateId,LocalQuestTicketKind Kind,string ResourceHash,
    byte MinimumLevel,byte MaximumLevel,ushort UsableJobs,ImmutableArray<string> UsablePlaces,
    uint CooldownMilliseconds,ImmutableArray<uint> Arguments,bool ActionPacket,uint NativeAction)
{
    public ushort ImpossibleJobs {get;init;}
    public ImmutableArray<(byte Job,byte Grow)> UnableUseGrowTypes {get;init;}=[];
    public ImmutableArray<string> ImpossibleContents {get;init;}=[];
    // PVF [need material] is shop purchase metadata, not a demonstrated use fee.
    public ImmutableArray<LocalQuestItemRequirement> PurchaseMaterials {get;init;}=[];
    public string? UnsupportedReason {get;init;}
    public bool VerifiedPerfectAll110 {get;init;}
}

// Completing a quest with a ticket does not require its ordinary combat/event
// objective owner. This independent snapshot never authorizes normal completion.
public sealed record LocalQuestTicketQuestDefinition(ushort Id,string Hash,byte MinimumLevel,byte MaximumLevel,
    int Job,int Grow,int GrowNumber,string Grade,ushort Parent,ImmutableArray<ushort> Children,
    ImmutableArray<ImmutableArray<ushort>> Required,ImmutableArray<(ushort Quest,byte Answer)> Answers,
    ImmutableArray<ushort> Collisions,ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets)
{
    public string Name {get;init;}="";
    public string ObjectiveType {get;init;}="";
    public bool EquipmentSlotQuest {get;init;}
    // Exact old upper-awakening resource; compatibility is confined to its DPL coupon.
    public bool LegacyUpperAwakening {get;init;}
    public string RewardType {get;init;}="";
    public ImmutableArray<int> RewardArguments {get;init;}=[];
    public ImmutableArray<LocalQuestItemRequirement> Rewards {get;init;}=[];
    public ImmutableArray<LocalQuestRewardRow> RewardRows {get;init;}=[];
    public ImmutableArray<uint> TitleRewards {get;init;}=[];
    public uint GoldAward {get;init;}
    public ushort TpAward {get;init;}
    public ImmutableArray<LocalSkillQuestEffect> SkillEffects {get;init;}=[];
    public ImmutableArray<ushort> CascadeClear {get;init;}=[];
    public int AdvancementChain {get;init;}
    public LocalQuestAwakening? AwakeningAward {get;init;}
    public byte QuestionChoices {get;init;}
    public ImmutableArray<ushort> ConditionQuestHide {get;init;}=[];
    public ImmutableArray<string> ProhibitedFlags {get;init;}=[];
    public string? UnsupportedReason {get;init;}
}

public interface ILocalQuestTicketCatalog
{
    ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests {get;}
    ImmutableArray<LocalQuestTicketQuestDefinition> EquipmentSlotQuests=>TicketQuests;
    // A prepared index covers these exact TicketQuests with unique native IDs (1..29999).
    // Other providers keep full validation and lookup construction in the planner.
    IReadOnlyDictionary<ushort,LocalQuestTicketQuestDefinition>? PreparedTicketsById=>null;
    LocalQuestTicketPolicy TicketPolicy=>LocalQuestTicketPolicy.Empty;
}

// This table belongs to native action110; its exclusions must not be reused for
// other ticket actions (notably130, whose resources explicitly target649/650).
public sealed record LocalQuestTicketPolicy(ImmutableArray<int> AvailableQuestGrades,
    ImmutableArray<ushort> ExceptQuestIds,ImmutableArray<uint> CouponItemIds,
    ImmutableArray<int> LevelSectionRewards,string ResourceHash)
{
    public static LocalQuestTicketPolicy Empty {get;}=new([],[],[],[],"");
    public string? UnsupportedReason {get;init;}
}

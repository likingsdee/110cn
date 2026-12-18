using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSkillRequirement(ushort Id,byte Level);
public sealed record LocalSkillQuestDiscount(ushort QuestId,ImmutableArray<int> Amounts);
public sealed record LocalSkillQuestEffect(byte Job,ushort Id,bool SpDiscount,bool MaximumRefund);
public sealed record LocalSkillDefinition(ushort Id,bool Active,int RequiredLevel,int Interval,
    ImmutableArray<int> Maximum,ImmutableArray<int> GrowMaximum,ImmutableArray<int> Fitness,
    ImmutableArray<int> SecondFitness,ImmutableArray<int> SecondMaximum,ImmutableArray<int> Costs,
    ImmutableArray<LocalSkillRequirement> Prerequisites,byte FreeLevel,string SourceHash,bool OrdinarySp=true)
{
    public ImmutableArray<int> TpCosts { get; init; }=[];
    // AF044: [guild skill] resource+1B0 -> runtime+18BC excludes premium27.
    public bool GuildSkill { get; init; }
    public bool UsesTp=>!TpCosts.IsDefaultOrEmpty;
    public bool ExpertSkill { get; init; }
    public bool FixedLevel { get; init; }
    public bool Purchasable=>!ExpertSkill&&(OrdinarySp || UsesTp);
    public int TpCost(int rank)=>rank>0 && UsesTp ? TpCosts[Math.Min(rank-1,TpCosts.Length-1)]
        : throw new InvalidDataException("Skill rank or TP cost is invalid");
    public LocalSkillQuestDiscount? QuestDiscount { get; init; }
    public ImmutableDictionary<int,bool> ThirdAwakeningRequirements { get; init; }=ImmutableDictionary<int,bool>.Empty;
    // Client CCommandChecker::AddCommand (r8b=1 for single-command skills) inserts before
    // the first incompatible single-step command when CompareCommand returns 0. Register
    // plain single-step commands (0) first, hold-key '&' single-step commands (1) second,
    // and multi-step/passive skills (2) last so single-key Z/X/C skills never preempt '&' skills.
    public byte CommandRegistrationOrder { get; init; }=2;
    public int Cap(byte level,byte growType,bool skillMaster=false)
    {
        int grow=growType&15,stage=growType>>4;
        if(grow>5 || stage>3)return 0;
        // Native100 accepts either the ordinary branch cap or the current
        // awakening cap. The catalog normalizes awakening caps to grow*3+stage-1.
        int maximum=Indexed(Maximum,grow);
        // With an explicit awakening table, an omitted ordinary table does
        // not grant every branch the global ceiling (e.g. Ghostblade 303).
        int primary=GrowMaximum.IsEmpty?(SecondMaximum.IsEmpty?maximum:0):Indexed(GrowMaximum,grow);
        int secondary=stage==0 || SecondMaximum.IsEmpty?0:SecondMaximum[grow*3+stage-1];
        int max=Math.Min(maximum,Math.Max(primary,secondary));
        int learningLevel=level+(skillMaster&&!GuildSkill?5:0);
        return learningLevel<RequiredLevel ? 0 : Math.Min(byte.MaxValue,Math.Min(max,Interval==0 ? max : 1+(learningLevel-RequiredLevel)/Interval));
    }
    private static int Indexed(ImmutableArray<int> values,int index)=>values.Length==1 ? values[0] : index<values.Length ? values[index] : 0;
    public int Cost(int rank)=>rank>0 && !Costs.IsDefaultOrEmpty ? Costs[Math.Min(rank-1,Costs.Length-1)]
        : throw new InvalidDataException("Skill rank or cost is invalid");
    public int Cost(int rank,LocalQuestState quests)
    {
        int cost=Cost(rank);
        if(QuestDiscount is {} discount && quests.Cleared.GetValueOrDefault(discount.QuestId)>0)
            cost=Math.Max(0,cost-discount.Amounts[Math.Min(rank-1,discount.Amounts.Length-1)]);
        return cost;
    }
    public bool Available(LocalGameplayProfile profile)
    {
        // Local policy derived from this PVF's three observed requirement shapes:
        // phase 1 is quest 6413 (also cleared by 12313); phase 2 is saved stage 3.
        // The native parser is verified; its consumer-to-phase mapping is not.
        if(ThirdAwakeningRequirements.IsEmpty)return true;
        if(!SupportedThirdAwakeningRequirements())return false;
        return ThirdAwakeningRequirements.All(p=>(p.Key==1
            ?profile.Quests.Cleared.GetValueOrDefault((ushort)6413)>0
            :profile.Progression.GrowType>>4==3)==p.Value);
    }
    public bool SupportedThirdAwakeningRequirements()=>ThirdAwakeningRequirements.Count==0
        || ThirdAwakeningRequirements.Count==1 && ThirdAwakeningRequirements.ContainsKey(2)
        || ThirdAwakeningRequirements.Count==2 && ThirdAwakeningRequirements.GetValueOrDefault(1)
            && ThirdAwakeningRequirements.TryGetValue(2,out bool final) && !final;
}
public interface ILocalSkillCatalog
{
    LocalSkillDefinition? Get(byte job,ushort id);
    ImmutableArray<LocalLearnedSkill> Initial(byte job);
    bool SupportsBranch(byte job,byte grow)=>false;
    ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>[];
    ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>[];
    // Dark knight (job 9) combination defaults from the matching PVF; null for
    // every other profession and for synthetic catalogs used by rule tests.
    LocalComboPreset? ComboPreset(byte job)=>null;
    byte CommandRegistrationOrder(byte job,ushort id)=>Get(job,id)?.CommandRegistrationOrder??2;
    byte MaxJob=>15;
}
public sealed record LocalAdvancementSkillGrant(ushort Id,byte Level,byte RequiredLevel,byte Awakening);
public sealed record LocalSkillTrainingEntry(ushort Id,byte Levels,bool Refund);
public sealed record LocalSkillTrainingRequest(byte Tree,byte Mode,ImmutableArray<LocalSkillTrainingEntry> Entries);
public sealed record LocalSkillTrainingPlan(ImmutableArray<LocalLearnedSkill> Skills,ushort Sp,ushort Tp,
    ImmutableArray<LocalLearnedSkill> Changed,byte Tree,byte Mode);
public sealed class LocalSkillRuleException(string message,ushort code) : InvalidOperationException(message)
{ public ushort Code { get; }=code; }

public static class LocalSkillsRules
{
    // The caller validates profession/quest eligibility and persists this result
    // together with the advancement fact. Existing ranks, slots and points remain
    // authoritative; changing profession never implicitly resets a skill build.
    public static LocalGameplayProfile Advance(byte job,byte level,LocalGameplayProfile profile,byte growType,ILocalSkillCatalog catalog)
    {
        if(!profile.Initialized || job>catalog.MaxJob || level==0 || growType>0x35 || (growType&15)>5)
            throw new LocalSkillRuleException("Invalid skill advancement profile",7);
        Validate(profile.Skills);
        var rows=profile.Skills.ToList();var used=rows.Select(s=>s.Slot).ToHashSet();
        foreach(var grant in catalog.AdvancementGrants(job,level,growType))
        {
            var definition=catalog.Get(job,grant.Id)??throw new LocalSkillRuleException("Advancement skill is absent from character job",21);
            if(grant.Id==0 || grant.Level==0)throw new InvalidDataException("Invalid advancement skill grant");
            int index=rows.FindIndex(s=>s.Id==grant.Id);
            if(index>=0)
            {
                if(rows[index].Level<grant.Level)rows[index]=rows[index] with {Level=grant.Level};
            }
            else
            {
                ushort slot=Allocate(used,definition.Active,job);used.Add(slot);rows.Add(new(grant.Id,grant.Level,slot));
            }
        }
        var learned=rows.OrderBy(s=>s.Id).ToImmutableArray();Validate(learned);
        var duel=profile.DuelSkills is null?null:LocalSkillBuilds.Capture(Advance(job,level,LocalSkillBuilds.ForDuel(profile),growType,catalog));
        var styles=profile.SkillStyles is {} style?style with {Other=LocalSkillStyles.CapturePage(Advance(job,level,LocalSkillStyles.Other(profile),growType,catalog))}:null;
        return LocalAutomaticAwakeningRules.RestorePage(job,level,
            profile with {Skills=learned,Progression=profile.Progression with {GrowType=growType},DuelSkills=duel,SkillStyles=styles},catalog);
    }
    public static LocalGameplayProfile ApplyQuestEffects(byte job,byte level,LocalGameplayProfile before,LocalGameplayProfile after,
        ImmutableArray<LocalSkillQuestEffect> effects,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        if(!before.Initialized || !after.Initialized || effects.IsDefault)throw new InvalidDataException("Uninitialized quest skill effect");
        Validate(before.Skills);Validate(after.Skills);
        if(effects.Any(e=>e.Job>catalog.MaxJob || e.Id==0 || !e.SpDiscount && !e.MaximumRefund)
            || effects.Select(e=>(e.Job,e.Id)).Distinct().Count()!=effects.Length)throw new InvalidDataException("Invalid quest skill effect list");
        long sp=after.Progression.Sp;
        var grants=catalog.AdvancementGrants(job,level,after.Progression.GrowType).ToDictionary(g=>g.Id,g=>g.Level);
        var rows=after.Skills.ToList();
        foreach(var effect in effects.Where(e=>e.Job==job))
        {
            var saved=before.Skills.SingleOrDefault(s=>s.Id==effect.Id);
            if(saved is null)continue;
            var definition=catalog.Get(job,effect.Id)??throw new LocalSkillRuleException("Quest skill is absent from character job",21);
            ValidateDefinition(definition);
            int at=rows.FindIndex(s=>s.Id==effect.Id);
            if(at<0)throw new InvalidDataException("Quest skill disappeared before effect planning");
            int free=Math.Max(definition.FreeLevel,grants.GetValueOrDefault(effect.Id));
            int cap=definition.Available(after)?definition.Cap(level,after.Progression.GrowType,skillMaster):0;
            int retained=effect.MaximumRefund?Math.Min(rows[at].Level,Math.Max(free,cap)):rows[at].Level;
            if(!definition.OrdinarySp && (retained<saved.Level || effect.SpDiscount))
                throw new LocalSkillRuleException("Quest refund requires a supported SP skill",7);
            for(int rank=Math.Min(saved.Level,free)+1;rank<=saved.Level;rank++)
            {
                int paid=definition.Cost(rank,before.Quests);
                if(rank>retained)sp=checked(sp+paid);
                else if(effect.SpDiscount)
                {
                    int nextCost=definition.Cost(rank,after.Quests);
                    if(nextCost>paid)throw new InvalidDataException("Quest discount increased a paid skill cost");
                    sp=checked(sp+paid-nextCost);
                }
            }
            if(retained==0)rows.RemoveAt(at);
            else if(retained<rows[at].Level)rows[at]=rows[at] with {Level=(byte)retained};
        }
        if(sp>ushort.MaxValue)throw new LocalSkillRuleException("Quest refund exceeds SP wire capacity",18);
        var learned=rows.OrderBy(s=>s.Id).ToImmutableArray();Validate(learned);
        var duel=after.DuelSkills is null?null:LocalSkillBuilds.Capture(ApplyQuestEffects(job,level,
            LocalSkillBuilds.ForDuel(before),LocalSkillBuilds.ForDuel(after),effects,catalog));
        var styles=after.SkillStyles is {} style?style with {Other=LocalSkillStyles.CapturePage(ApplyQuestEffects(job,level,
            LocalSkillStyles.Other(before),LocalSkillStyles.Other(after),effects,catalog,skillMaster))}:null;
        // Refund previously paid ranks before granting the now automatic ranks.
        return LocalAutomaticAwakeningRules.RestorePage(job,level,
            after with {Skills=learned,Progression=after.Progression with {Sp=(ushort)sp},DuelSkills=duel,SkillStyles=styles},catalog,skillMaster);
    }
    public static ImmutableArray<LocalLearnedSkill> SwapSlots(byte job,LocalGameplayProfile profile,byte tree,byte source,byte destination,
        ILocalSkillCatalog catalog,int contextIndex=-1,byte mode=0)
    {
        LocalSkillStyles.RequireSelected(profile,tree);
        if(!profile.Initialized || tree is not (0 or 1 or 255) || !OrdinarySlot(source) || !OrdinarySlot(destination)
            || source==destination || contextIndex!=-1 || mode!=0)
            throw new LocalSkillRuleException("Unsupported tree or active slot move",7);
        Validate(profile.Skills);
        var from=profile.Skills.SingleOrDefault(s=>s.Slot==source);var to=profile.Skills.SingleOrDefault(s=>s.Slot==destination);
        if(from is null || catalog.Get(job,from.Id) is not {} fromDefinition
            || destination<14 && !fromDefinition.Active
            || to is not null && (catalog.Get(job,to.Id) is not {} toDefinition || source<14 && !toDefinition.Active)
            || job==LocalSkillCombinations.Job && (source<=5 || destination<=5)
            || job is 9 or 10 && (destination is 6 or 13 || to is not null && source is 6 or 13))
            throw new LocalSkillRuleException("Learned skills must remain compatible with their final shortcut positions",7);
        return profile.Skills.Select(s=>s==from?s with {Slot=destination}:s==to?s with {Slot=source}:s).ToImmutableArray();
    }
    // Native active shortcuts occupy 0..13, including the two final Y/Ctrl
    // positions. Positions 14..254 remain valid unbound learned locations.
    private static bool OrdinarySlot(byte slot)=>slot<=254;
    public static void Validate(ImmutableArray<LocalLearnedSkill> skills)
    {
        if(skills.IsDefault || skills.Length>255)throw new InvalidDataException("Invalid learned skill count");
        var ids=new HashSet<ushort>();var slots=new HashSet<ushort>();
        foreach(var skill in skills)
            if(skill is null || skill.Id==0 || skill.Level==0 || skill.Slot>254 || !ids.Add(skill.Id) || !slots.Add(skill.Slot))
                throw new InvalidDataException("Invalid or duplicate learned skill identity/slot");
    }
    public static LocalSkillTrainingPlan Train(byte job,byte level,LocalGameplayProfile profile,
        LocalSkillTrainingRequest request,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        LocalSkillStyles.RequireSelected(profile,request.Tree);
        if(!profile.Initialized || job>catalog.MaxJob || level==0 || profile.Progression.GrowType>0x3f || (profile.Progression.GrowType&15)>5)
            throw new LocalSkillRuleException("Character gameplay is not initialized",7);
        if(request.Tree is not (0 or 1 or 255) || request.Mode>1 || request.Entries.IsDefaultOrEmpty || request.Entries.Length>255
            || request.Entries.Any(e=>e is null || e.Id==0 || e.Levels==0) || request.Entries.Select(e=>e.Id).Distinct().Count()!=request.Entries.Length)
            throw new LocalSkillRuleException("Alternate trees/modes or invalid training batch are unsupported",7);
        Validate(profile.Skills);
        long sp=profile.Progression.Sp,tp=profile.Progression.Tp;
        var grants=catalog.AdvancementGrants(job,level,profile.Progression.GrowType).ToDictionary(g=>g.Id,g=>g.Level);
        var next=profile.Skills.ToList();var changed=ImmutableArray.CreateBuilder<LocalLearnedSkill>();
        var reserved=profile.Skills.Select(s=>s.Slot).ToHashSet();
        var purchased=new HashSet<ushort>();
        foreach(var entry in request.Entries)
        {
            var definition=catalog.Get(job,entry.Id) ?? throw new LocalSkillRuleException("Skill is absent from character job",21);
            ValidateDefinition(definition);
            if(!definition.Purchasable)throw new LocalSkillRuleException("This skill cannot be purchased",217);
            int index=next.FindIndex(s=>s.Id==entry.Id);var previous=index<0 ? null : next[index];
            int before=previous?.Level ?? 0,rank=entry.Refund ? before-entry.Levels : before+entry.Levels;
            if(entry.Refund)
            {
                int freeLevel=Math.Max(Math.Max(definition.FreeLevel,grants.GetValueOrDefault(entry.Id)),
                    LocalAutomaticAwakeningRules.FreeLevel(definition,level,profile,skillMaster));
                if(previous is null || rank<freeLevel)throw new LocalSkillRuleException("Refund would remove a free grant or unpurchased rank",18);
                for(int i=rank+1;i<=before;i++)
                    if(definition.UsesTp)tp=checked(tp+definition.TpCost(i));
                    else sp=checked(sp+definition.Cost(i,profile.Quests));
            }
            else
            {
                purchased.Add(entry.Id);
                if(!definition.Available(profile))throw new LocalSkillRuleException("Third awakening skill requirement is not met",217);
                if(rank>definition.Cap(level,profile.Progression.GrowType,skillMaster))throw new LocalSkillRuleException("Skill exceeds character level/profession maximum",217);
                for(int i=before+1;i<=rank;i++)
                    if(definition.UsesTp)tp=checked(tp-definition.TpCost(i));
                    else sp=checked(sp-definition.Cost(i,profile.Quests));
            }
            ushort slot=previous?.Slot ?? Allocate(reserved,definition.Active,job);reserved.Add(slot);
            var row=new LocalLearnedSkill(entry.Id,checked((byte)rank),slot);
            if(rank==0)next.RemoveAt(index);else if(index<0)next.Add(row);else next[index]=row;
            changed.Add(row);
        }
        // Final-set validation permits buying a prerequisite and its dependent together,
        // and prevents refunding a prerequisite while keeping its dependent.
        // Native free grants (e.g. Soul Bender job0 branch2 grants skill18 Lv1 without
        // purchase prerequisite41) remain valid at or below their free level unless
        // this request actively purchases ranks in them.
        foreach(var row in next)
        {
            var definition=catalog.Get(job,row.Id) ?? throw new LocalSkillRuleException("Saved skill is absent from character job",7);
            if(!purchased.Contains(row.Id))
            {
                int freeLevel=Math.Max(Math.Max(definition.FreeLevel,grants.GetValueOrDefault(row.Id)),
                    LocalAutomaticAwakeningRules.FreeLevel(definition,level,profile,skillMaster));
                if(row.Level<=freeLevel)continue;
            }
            foreach(var required in definition.Prerequisites)
                if(!next.Any(s=>s.Id==required.Id && s.Level>=required.Level))throw new LocalSkillRuleException("Required skill is not learned",19);
        }
        if(sp<0)throw new LocalSkillRuleException("Insufficient SP",18);
        if(sp>ushort.MaxValue)throw new LocalSkillRuleException("Refund exceeds SP wire capacity",18);
        if(tp<0 || tp>ushort.MaxValue)throw new LocalSkillRuleException("Insufficient TP or refund exceeds TP wire capacity",18);
        var skills=next.OrderBy(s=>s.Id).ToImmutableArray();Validate(skills);
        return new(skills,(ushort)sp,(ushort)tp,changed.ToImmutable(),request.Tree,request.Mode);
    }
    internal static ushort Allocate(HashSet<ushort> used,bool active,byte job)
    {
        if(active)
        {
            for(ushort i=0;i<12;i++)if(!used.Contains(i) && !ReservedShortcut(job,i))return i;
            // Shortcut rows are exhausted: fall into the unbound band before the
            // passive convention band so active and passive skills stay separable.
            for(ushort i=14;i<102;i++)if(!used.Contains(i))return i;
        }
        return AllocatePassive(used);
    }
    internal static ushort AllocatePassive(HashSet<ushort> used)
    {
        for(ushort i=102;i<=254;i++)if(!used.Contains(i))return i;
        throw new LocalSkillRuleException("No learned skill slot is available",7);
    }
    /// <summary>
    /// Slots a learned skill must never be handed on assignment. The dark knight's
    /// first six shortcuts render the combination bar, and SwapSlots already
    /// refuses to move jobs 9/10 into or out of 6 and 13, so a skill that lands
    /// there can neither be used nor moved by the client.
    /// </summary>
    public static bool ReservedShortcut(byte job,ushort slot)=>
        slot is 6 or 13 ? job is 9 or 10 : slot<=5 && job==LocalSkillCombinations.Job;
    public static void ValidateDefinition(LocalSkillDefinition d)
    {
        if(d.Id==0 || d.RequiredLevel<1 || d.Interval<0 || d.Maximum.IsDefaultOrEmpty || d.Costs.IsDefaultOrEmpty
            || d.Maximum.Any(n=>n<0) || d.Costs.Any(n=>n<0) || d.GrowMaximum.IsDefault || d.SecondMaximum.IsDefault
            || d.Fitness.IsDefault || d.SecondFitness.IsDefault || d.Prerequisites.IsDefault
            || d.GrowMaximum.Any(n=>n<0) || d.SecondMaximum.Any(n=>n<0)
            || !d.SecondMaximum.IsEmpty && d.SecondMaximum.Length!=18
            || d.Prerequisites.Any(p=>p.Id==0 || p.Level==0)
            || d.QuestDiscount is {} discount && (discount.QuestId==0 || discount.Amounts.IsDefaultOrEmpty || discount.Amounts.Any(n=>n<0))
            || d.TpCosts.IsDefault || d.TpCosts.Any(n=>n<0)
            || d.UsesTp && (d.OrdinarySp || d.Costs.Any(n=>n!=0) || d.QuestDiscount is not null)
            || !d.SupportedThirdAwakeningRequirements())throw new InvalidDataException("Unsupported PVF skill definition");
    }
}

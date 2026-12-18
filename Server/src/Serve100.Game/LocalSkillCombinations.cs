using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>
/// One dark knight combination slot: the root skill (118..123, i.e. PVF
/// skill/demonicswordman/comboset0..5.skl) and the ordered continuous skills
/// carried by that root. Both come straight from character/swordman/
/// dsswordman.chr [preset combo skill]; nothing here is invented.
/// </summary>
public sealed record LocalComboGroup(ushort RootSkillId,ImmutableArray<ushort> ChildSkillIds);

/// <summary>
/// Combination defaults read from the character template's
/// [preset combo skill] block. Only job 9 declares it.
/// </summary>
public sealed record LocalComboPreset(ImmutableArray<LocalComboGroup> Groups);

public static class LocalSkillCombinations
{
    public const byte Job=9;
    public const int MaximumGroups=6,MaximumChildren=6;
    public const ushort FirstRootSkillId=118,LastRootSkillId=123;

    // Existing characters can have a combination root in an ordinary learned slot.
    // Reserve its native preset slot and displace only the occupying skills.
    public static ImmutableArray<LocalLearnedSkill> RestoreRootSlots(ImmutableArray<LocalLearnedSkill> skills,LocalComboPreset? preset)
    {
        if(preset is null || skills.IsDefaultOrEmpty)return skills;
        var roots=preset.Groups.Select((row,index)=>(row.RootSkillId,Slot:(ushort)index))
            .ToDictionary(row=>row.RootSkillId,row=>row.Slot);
        var used=skills.Where(row=>!roots.ContainsKey(row.Id) && row.Slot>5)
            .Select(row=>row.Slot).ToHashSet();
        var result=skills;
        for(int i=0;i<skills.Length;i++)
        {
            var row=skills[i];
            if(!roots.TryGetValue(row.Id,out ushort slot))
            {
                if(row.Slot>5)continue;
                slot=14;
                while(used.Contains(slot) && slot<=254)slot++;
                if(slot>254)throw new InvalidDataException("No free skill position for combination roots");
                used.Add(slot);
            }
            if(row.Slot!=slot)result=result.SetItem(i,row with {Slot=slot});
        }
        return result;
    }
    public static void Validate(ImmutableArray<LocalComboGroup>? combos)
    {
        if(combos is not {} groups)return;
        if(groups.IsDefault || groups.Length>MaximumGroups || groups.Length==0)
            throw new InvalidDataException("Invalid combination skill group count");
        var roots=new HashSet<ushort>();
        foreach(var group in groups)
        {
            if(group.RootSkillId is <FirstRootSkillId or >LastRootSkillId || !roots.Add(group.RootSkillId))
                throw new InvalidDataException("Invalid combination skill root");
            if(group.ChildSkillIds.IsDefault || group.ChildSkillIds.Length>MaximumChildren
                || group.ChildSkillIds.Any(id=>id==0))
                throw new InvalidDataException("Invalid combination skill sequence");
        }
    }
    /// <summary>
    /// Drops the steps this character cannot actually use. The native combo
    /// editor filters an upload rather than rejecting it: a step has to be a
    /// learned, active skill or it never reaches the chain
    /// ("Combo child is not learned on this page." /
    ///  "Combo child must be an owned non-container active skill.").
    /// Filtering keeps a stale entry from failing the whole arrangement - it
    /// simply drops out of the chain on the next upload. A catalog that cannot
    /// resolve the skill leaves it alone instead of guessing, because the
    /// synthetic catalogs used by the rule tests resolve nothing at all.
    /// </summary>
    public static ImmutableArray<LocalComboGroup> Clean(ImmutableArray<LocalComboGroup> groups,
        ImmutableArray<LocalLearnedSkill> learned,ILocalSkillCatalog? catalog,byte job)
    {
        if(groups.IsDefaultOrEmpty)return groups;
        var owned=learned.Select(row=>row.Id).ToHashSet();
        return groups.Select(group=>new LocalComboGroup(group.RootSkillId,
            group.ChildSkillIds.Where(id=>owned.Contains(id)
                && (catalog?.Get(job,id) is not {} definition || definition.Active)).ToImmutableArray()))
            .ToImmutableArray();
    }
}

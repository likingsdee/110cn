using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalExpertJobSkills
{
    // The four .exj grants are level-one passives in the 100 client skill lists.
    public static ushort SkillId(byte profession)=>profession switch
    {
        1=>191,2=>193,3=>194,4=>192,_=>throw new InvalidDataException("Unknown expert job skill")
    };

    internal static LocalGameplayProfile Restore(LocalGameplayProfile profile,bool required=true)
    {
        if(profile.ExpertJob is not {} state)return profile;
        return Update(profile,SkillId(state.Job),true,required);
    }

    internal static LocalGameplayProfile Remove(LocalGameplayProfile profile,byte profession)
    {
        ushort skill=SkillId(profession);
        var cleared=Update(profile,skill,false,true);
        if(cleared.DuelSkills is not {} duel)return cleared;
        var skills=UpdatePage(duel.Skills,skill,false,true);
        return skills==duel.Skills?cleared:cleared with {DuelSkills=duel with {Skills=skills}};
    }

    private static LocalGameplayProfile Update(LocalGameplayProfile profile,ushort skill,bool grant,bool required)
    {
        var current=UpdatePage(profile.Skills,skill,grant,required);
        var styles=profile.SkillStyles;
        if(styles is {} saved)
        {
            var other=UpdatePage(saved.Other.Skills,skill,grant,required);
            if(other!=saved.Other.Skills)styles=saved with {Other=saved.Other with {Skills=other}};
        }
        return current==profile.Skills&&ReferenceEquals(styles,profile.SkillStyles)
            ?profile:profile with {Skills=current,SkillStyles=styles};
    }

    internal static ImmutableArray<LocalLearnedSkill> UpdatePage(ImmutableArray<LocalLearnedSkill> before,
        ushort skill,bool grant,bool required)
    {
        LocalSkillsRules.Validate(before);
        var existing=before.FirstOrDefault(row=>row.Id==skill);
        if(!grant)return existing is null?before:before.Remove(existing);
        if(existing is not null)return before;
        try
        {
            ushort slot=LocalSkillsRules.AllocatePassive(before.Select(row=>row.Slot).ToHashSet());
            return before.Add(new(skill,1,slot));
        }
        catch(LocalSkillRuleException error)
        {
            if(required)throw new InvalidDataException("No free passive slot for the expert job skill",error);
            // A legacy full page remains playable and can recover on its next login after a slot opens.
            return before;
        }
    }
}

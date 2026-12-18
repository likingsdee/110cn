namespace Serve100.Game;

// Skill-gated ordinary weapon rewards in companion PVF quests3145,3198 and3258.
// Acquisition is independent of learning; only a move into a worn slot checks skills.
public static class LocalQuestRewardWeapons
{
    public static bool IsKnown(uint template)=>template is 101040193 or 102030225 or 106040148 or 109040035
        or 402030091 or 106040494 or 409040106
        // I-0028: 3258 按成长分支发的 35 级技能门槛武器（thief chakraweapon / fighter
        // boxglove / mage broom），带唯一 [required skill] 标签，此前未登记导致整单拒。
        or 102030227 or 106040150 or 109040037;
    public static bool CanEquip(uint template,LocalCharacter character)
    {
        ushort skill=template switch
        {
            101040193=>character.Job switch {0 or 9=>33,11=>95,_=>ushort.MaxValue},
            102030225 or 402030091 or 102030227=>character.Job is 1 or 7?(ushort)34:ushort.MaxValue,
            106040148 or 106040494 or 106040150=>character.Job is 3 or 8 or 10?(ushort)91:ushort.MaxValue,
            109040035 or 409040106 or 109040037=>character.Job==6?(ushort)83:ushort.MaxValue,
            _=>0
        };
        return skill==0||skill!=ushort.MaxValue&&character.Gameplay.Skills.Any(s=>s.Id==skill&&s.Level>0);
    }
}

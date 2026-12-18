namespace Serve100.Game;

public static class LocalOffhandWeaponRules
{
    public const ushort Slot=24;
    // Matched PVF: female sword branch4 grants251 (offhand) and95 (light sword).
    // Light swords already freeze the [at swordman]95 required-job-skill proof.
    public static bool LightSword(LocalItemTemplate template)=>template.Kind==LocalItemKind.Weapon
        &&template.WeaponQualification is {Valid:true,Verified:true} proof
        &&proof.Jobs.Contains(new LocalWeaponJobSkill(11,95));
    public static bool Allows(LocalCharacter character,LocalItemTemplate template)=>character.Job==11
        &&(character.Gameplay.Progression.GrowType&15)==4&&LightSword(template)
        &&character.Gameplay.Skills.Any(skill=>skill.Id==251&&skill.Level>0)
        &&template.WeaponQualification.Allows(character.Job,character.Gameplay.Skills);
}

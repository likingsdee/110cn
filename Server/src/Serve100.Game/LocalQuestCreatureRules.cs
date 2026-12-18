using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestCreatureRequirement(int Species,byte MinimumLevel,ImmutableDictionary<uint,string> Templates);

public static class LocalQuestCreatureRules
{
    public const string UnsupportedEvolution="Quest creature-evolution reward has no prepared mutation owner";

    public static string? Eligibility(LocalCharacter character,LocalQuestDefinition quest)
    {
        // A durable quest flag cannot stand in for changing the complete pet instance.
        if(quest.CreatureEvolutionAward!=0)return UnsupportedEvolution;
        if(quest.CreatureRequirement is not {} requirement)return null;
        if(requirement.Species<0||requirement.MinimumLevel is <1 or >100||requirement.Templates.IsEmpty)
            return "Quest creature qualification resources are unavailable";
        string required=$"Quest requires equipped creature species {requirement.Species} at level {requirement.MinimumLevel} or above";
        var worn=character.Gameplay.SpecialAssets.Items.Where(row=>row.Location==3&&row.Slot==26).ToArray();
        if(worn.Length!=1)return required;
        var row=worn[0];
        if(row.Template.Kind!=LocalSpecialItemKind.Pet||row.Pet is not {} pet
            ||row.InstanceId==Guid.Empty||pet.DetailId==Guid.Empty||pet.NativeSerial==0
            ||pet.Level<requirement.MinimumLevel||!requirement.Templates.TryGetValue(row.Template.TemplateId,out string? hash)
            ||hash!=row.Template.ResourceHash||LocalFixedExpirationPolicy.IsExpired(row,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            return required;
        // These fields describe a separate native form; do not infer its species
        // from the base equipment template until that transition has an owner.
        if(pet.ModeFlag!=0||pet.Evolution!=0||pet.EvolutionProgress!=0)
            return "Quest creature current form is unsupported";
        return null;
    }
}

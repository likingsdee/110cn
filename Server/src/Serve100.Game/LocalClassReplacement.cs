using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalClassReplacementCommand(byte Grow,byte Mode) : SessionCommand;
public sealed record LocalClassReplacementPolicy(byte MinimumLevel,byte MaximumLevel,ImmutableArray<uint> Gold)
{
    public uint Cost(byte level,byte count)
    {
        if(MinimumLevel==0 || MaximumLevel<MinimumLevel || Gold.IsDefaultOrEmpty)
            throw new InvalidDataException("Invalid class replacement resource policy");
        if(level<MinimumLevel || level>MaximumLevel)
            throw new InvalidDataException("Class replacement level is outside the PVF range");
        return Gold[Math.Min(count,Gold.Length-1)];
    }
}
public sealed record LocalClassReplacementPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);
public static class LocalClassReplacementRules
{
    public static LocalClassReplacementPlan Plan(LocalCharacter character,LocalAssetsSnapshot assets,
        LocalClassReplacementCommand request,ILocalSkillCatalog skills,ILocalProgressionCatalog progression)
    {
        var profile=character.Gameplay;
        if(request.Mode>1 || !profile.Initialized || character.Job is >16 or 9 or 10
            || request.Grow is <1 or >5 || profile.Progression.GrowType>5
            || !skills.SupportsBranch(character.Job,request.Grow) || profile.ClassReplacementCount>127)
            throw new InvalidDataException("Class replacement requires a supported ordinary branch and mode");
        if(profile.Progression.GrowType==0)throw new LocalSkillRuleException("Class replacement requires a first advancement",19);
        // A retry after COMMIT reads the selected branch; it cannot charge again.
        if(profile.Progression.GrowType==request.Grow)return new(character,assets);
        var policy=progression.ClassReplacementPolicy??throw new InvalidDataException("Class replacement resources are unavailable");
        uint gold=policy.Cost(character.Level,profile.ClassReplacementCount);
        if(profile.ClassReplacementCount==127)throw new InvalidDataException("Class replacement count exceeds native capacity");
        if(assets.Gold<gold)throw new LocalSkillRuleException("Insufficient class replacement gold",22);
        var next=LocalClassReplacementSkills.Replace(character.Job,character.Level,profile,request.Grow,skills)
            with {ClassReplacementCount=checked((byte)(profile.ClassReplacementCount+1))};
        var stats=progression.Growth(character.Job,character.Level,request.Grow,character.Stats);
        return new(character with {Gameplay=next,Stats=stats},assets with {Gold=assets.Gold-gold});
    }
}

namespace Serve100.Game;

/// <summary>Advancement quests keep their ordinary objective and reward transaction.
/// A stage reward can only advance the saved branch by one awakening stage.</summary>
public static class LocalQuestAdvancement
{
    public static string? AcceptanceIssue(LocalCharacter character,LocalQuestDefinition quest)
    {
        int chain=quest.AdvancementChain;
        var award=quest.AwakeningAward;
        if(chain==0&&award is null)return null;
        if(chain is not (0 or 2 or 3 or 4))return "Unsupported advancement quest chain";
        byte packed=character.Gameplay.Progression.GrowType;
        int branch=packed&15,stage=packed>>4;
        if(character.Job>16||stage>3||branch>5||((character.Job is 9 or 10)?branch!=0:branch==0))
            return "Advancement requires an existing valid character branch";
        int required=chain==0?award!.Stage-1:chain-2;
        if(stage!=required)return "Advancement quest does not match the current awakening stage";
        if(award is not null)
        {
            if(award.Stage is <1 or >3||award.Stage!=required+1||award.Job is <-1 or >16||award.Grow is <-1 or >5)
                return "Advancement reward stage or character branch is invalid";
            if(award.Job>=0&&award.Job!=character.Job||award.Grow>=0&&award.Grow!=branch)
                return "Advancement reward does not match the character branch";
        }
        return null;
    }

    public static byte RewardGrowType(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(AcceptanceIssue(character,quest) is {} issue)throw new InvalidDataException(issue);
        byte packed=character.Gameplay.Progression.GrowType;
        if(quest.AwakeningAward is not {} award)return packed;
        if(quest.Job>=0&&quest.Job!=character.Job||quest.Grow>=0&&quest.Grow!=(packed&15)
            ||!quest.Targets.IsEmpty&&!quest.Targets.Any(target=>target.Matches(character))
            ||quest.NonTargets.Any(target=>target.Matches(character)))
            throw new InvalidDataException("Advancement reward character qualification changed");
        return checked((byte)((packed&15)|(award.Stage<<4)));
    }
}

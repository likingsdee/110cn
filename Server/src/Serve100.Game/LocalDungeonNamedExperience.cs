using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonNamedExperience(uint Code,uint Experience);
public static class LocalDungeonNamedExperienceRules
{
    public static bool IsNamed(LocalDungeonDefinition dungeon,LocalDungeonMonster monster)=>dungeon.UsesOrdinaryRewards
        &&monster.Type<3&&!monster.Dummy&&monster.AiScriptIndex is null
        &&(monster.Code is >=50000 and <=51000 or >=56000 and <=60000
            ||dungeon.NamedMonsterCodes?.Contains(monster.Code)==true);
    public static bool Same(ImmutableArray<LocalDungeonNamedExperience>? first,ImmutableArray<LocalDungeonNamedExperience>? second)
        =>first is null?second is null:second is {} other&&first.Value.SequenceEqual(other);
}

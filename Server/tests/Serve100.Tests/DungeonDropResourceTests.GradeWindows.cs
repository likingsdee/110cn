using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    private static Task NativeGradeWindows()
    {
        string source=NativeGround.Replace("10000 10000 10000 10000 0","0 0 10000 0 0",StringComparison.Ordinal);
        var definition=Definition();
        // Channel2 uses the second rarity profile, which selects rarity1.
        var equipment=Candidate(script:Equipment.Replace("[rarity]\n0","[rarity]\n1",StringComparison.Ordinal));
        foreach(int grade in new[]{4,5,7,8})
        {
            var row=equipment with {Grade=grade};
            var catalog=LocalDungeonDropCatalog.Parse(Common,source,[row],[definition]);
            var rewards=catalog.Roll(Run(definition),402,definition.Start.Monsters[0]);
            Check.Equal(grade is 5 or 7?1:0,rewards.Length);
        }
        var zero=LocalDungeonDropCatalog.Parse(Common,source.Replace("5 0 3","5 0 0",StringComparison.Ordinal),[equipment],[definition]);
        Check.True(zero.Roll(Run(definition),402,definition.Start.Monsters[0]).IsEmpty,
            "A zero down/up span must not become one guaranteed grade");
        var highRoom=definition.Start with {Monsters=[new(1,100,0)]};
        var high=definition with {Start=highRoom,Rooms=[highRoom]};
        string highSource=source.Replace("1 5 0 0 10000 0 0","1 100 0 0 10000 0 0",StringComparison.Ordinal)
            .Replace("5 0 3","100 0 105",StringComparison.Ordinal);
        foreach(int grade in new[]{200,201})
        {
            var catalog=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n100 100 0",highSource,[equipment with {Grade=grade}],[high]);
            Check.Equal(grade==200?1:0,catalog.Roll(Run(high) with {RewardLevel=100},402,highRoom.Monsters[0]).Length);
        }
        return Task.CompletedTask;
    }
}

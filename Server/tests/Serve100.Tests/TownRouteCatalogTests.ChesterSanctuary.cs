using Serve100.Game;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    private static Task ChesterSanctuaryRoadBoundary()
    {
        var f=new CatalogFixture();
        f.Add(80,0,"chester_destroyed",Ordinary("1406 348 100 30 97 0\n"
            +Quests("quest condition",12411)+Quests("close quest condition",12422)
            +"[level acc level condition]\n101 101\n1418 341 100 30 143 1\n"+Quests("quest condition",12881)));
        f.Add(97,0,"unknown_levelacc_target",Ordinary());
        f.Add(143,1,"sanctuary_center",Ordinary("972 69 100 50 80 0"),
            Permission("[need level]\n100\n"+Quests("need quest",12881)));
        var routes=f.Parse();var from=Point(80,0,1457,359);var target=Point(143,1,1022,94);
        foreach(byte level in new byte[]{100,101,108,110})
        {
            var actor=Character(level,12881);
            Check.True(routes.AllowsTransition(actor,from,target),"Unknown prior-road condition must not swallow the Sanctuary row");
            Check.True(routes.AllowsTransition(actor,target,from));
            Check.True(!routes.AllowsTransition(Character(level,12411,12881),from,Point(97,0)),"Unknown level-acc qualification stays closed");
            Check.True(!routes.AllowsTransition(Character(level),from,target));
        }
        Check.True(!routes.AllowsTransition(Character(99,12881),from,target));
        Check.True(routes.CatalogGaps.Any(gap=>gap.Reason.Contains("Unsupported road condition [level acc level condition]",StringComparison.Ordinal)));
        foreach(string malformed in new[]{"101","101 unknown"})
        {
            f.Maps[CatalogFixture.Path("chester_destroyed")]=Ordinary("0 0 1 1 97 0\n[level acc level condition]\n"
                +malformed+"\n[quest condition]\n12411\n[/quest condition]\n0 0 1 1 143 1");
            Check.True(!f.Parse().AllowsTransition(Character(108,12881),from,target));
        }
        return Task.CompletedTask;
    }
}

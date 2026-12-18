using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MainlineQuestResourceTests
{
    private const string Quest="""
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        44 255
        [type]
        `[clear map]`
        [int data]
        92120
        [/int data]
        [dungeon info]
        141 -1
        [/dungeon info]
        [pre required quest]
        3319
        [/pre required quest]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Mainline quest repeated identical job dungeon and parent metadata preserve restrictions and reject conflicting declarations",RepeatedMetadata);
    }

    // Reuse the mainline resource case's already prepared quest catalog.
    public static void ActualResources(ILocalQuestCatalog quests)
    {
        foreach(var (id,dungeon,map,prerequisite) in new (ushort,int,int,ushort)[]{(3320,141,92120,3319),(3465,159,70352,3464)})
        {
            var quest=quests.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap,Job:-1});
            Check.True(quest.DestinationDungeons.SequenceEqual(new[]{dungeon}));
            Check.True(quest.Data.SequenceEqual(new[]{map}));
            Check.True(quest.Required.Length==1 && quest.Required[0].SequenceEqual(new[]{prerequisite}));
        }
    }

    private static Task RepeatedMetadata()
    {
        var original=LocalQuestCatalog.Parse(3320,Quest);
        foreach(string repeated in new[]{"\n[job]\n`[all]`","\n[dungeon info]\n141\t-1\n[/dungeon info]",
            "\n[job]\n`[all]`\n[dungeon info]\n141 -1\n[/dungeon info]"})
        {
            var parsed=LocalQuestCatalog.Parse(3320,Quest+repeated);
            Check.Equal(original.Job,parsed.Job);
            Check.True(original.DestinationDungeons.SequenceEqual(parsed.DestinationDungeons));
            Check.True(original.Data.SequenceEqual(parsed.Data));
            Check.True(original.Required[0].SequenceEqual(parsed.Required[0]));
            Check.True(original.Hash!=parsed.Hash,"Repeated source bytes remain part of the frozen quest identity");
        }
        string restricted=Quest.Replace("`[all]`","`[swordman]`");
        Check.Equal(0,LocalQuestCatalog.Parse(3320,restricted+"\n[job]\n`[swordman]`").Job);
        foreach(string conflict in new[]{"\n[job]\n`[swordman]`","\n[job]\n`[unknown]`",
            "\n[dungeon info]\n159 -1\n[/dungeon info]","\n[dungeon info]\n141 -1 159 -1\n[/dungeon info]",
            "\n[dungeon info]\n141 1\n[/dungeon info]","\n[dungeon info]\n141\n[/dungeon info]",
            "\n[level]\n44 255"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3320,Quest+conflict));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3320,restricted+"\n[job]\n`[all]`"));
        string child=Quest+"\n[main quest]\n3492\n";
        Check.Equal((ushort)3492,LocalQuestCatalog.Parse(3511,child+"[main quest]\n3492\n").Parent);
        foreach(string declaration in new[]{"3494","3492 3494","","-1","30000"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3511,child+"[main quest]\n"+declaration+"\n"));
        string movie=Quest.Replace("`[epic]`","`[sub]`").Replace("`[clear map]`","`[look cinematic]`")
            .Replace("92120","2123").Replace("141 -1","163 -1")+"\n[main quest]\n3494\n";
        Check.Equal(LocalQuestKind.Cinematic,LocalQuestCatalog.Parse(3817,movie).Kind);
        foreach(string invalid in new[]{movie.Replace("3494","3492"),movie.Replace("2123","2124"),
            movie.Replace("163 -1","164 -1"),movie.Replace("`[sub]`","`[normal]`")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3817,invalid));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3819,movie));
        return Task.CompletedTask;
    }
}

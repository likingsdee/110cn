using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class QuestGoldResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest gold source preserves fixed rewards and distinguishes absent rows from dynamic placeholders",Sources);
        yield return("Quest gold uses native indexed rows ordered epic penalties integer percentages and explicit level flags",Calculation);
        yield return("Quest gold rejects malformed policies tables and unsupported32bit multiplication overflow",Boundaries);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual quest gold restores ordinary101 snow2268 slough6768 fixed100 and declared child gold",Actual);}

    private static string Quest(string row="0 0",string extra="")=>LocalGameplayRulesTests.MeetNpc.Replace("1 90","1 10000")
        +"[reward type]\n`[item]`\n[reward int data]\n"+row+"\n[/reward int data]\n"+extra;
    private static string Table(int basic=100,int first=101,string green="7 11 100",string grey="12 200 100")
    {
        int[] values=new int[200];values[0]=72;values[1]=first;values[40]=2268;values[81]=6768;values[100]=11088;values[199]=39600;
        return "[gold reward table]\n"+string.Join(' ',values)+"\n[basic level penalty]\n"+basic+
            "\n[green level penalty]\n7 11 5\n[grey level penalty]\n12 200 3\n[epic green level penalty]\n"+green+
            "\n[epic grey level penalty]\n"+grey+"\n";
    }
    private static Task Sources()
    {
        var table=LocalQuestGoldTable.Parse(Table());var dynamic=LocalQuestCatalog.GoldPolicy(Quest());
        Check.Equal(101u,table.Calculate(dynamic,1));Check.Equal((uint?)0,dynamic.Source);Check.Equal(100,dynamic.Percent);
        var fixedQuest=LocalQuestCatalog.Parse(7000,Quest("0 125"));Check.Equal(125u,fixedQuest.GoldAward);
        var fixedPolicy=LocalQuestCatalog.GoldPolicy(Quest("0 125","[gold multiple]\n0"));
        Check.Equal(125u,table.Calculate(fixedPolicy,100));
        Check.Equal(0u,table.Calculate(LocalQuestCatalog.GoldPolicy(Quest("")),100));
        Check.Equal(0u,table.Calculate(LocalQuestCatalog.GoldPolicy(Quest("12000 1")),100));
        Check.Equal(101u,table.Calculate(LocalQuestCatalog.GoldPolicy(Quest(extra:"[attribute]\n`not give exp quest`\n")),100));
        Check.Equal(2000000u,table.Calculate(LocalQuestCatalog.GoldPolicy(Quest("0 2000000")),1));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(7000,Quest("0 2000001")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.GoldPolicy(Quest("0 0 0 100")));
        return Task.CompletedTask;
    }
    private static Task Calculation()
    {
        var table=LocalQuestGoldTable.Parse(Table());
        Check.Equal(72u,table.Calculate(new(0,false,100,0),1));
        Check.Equal(2268u,table.Calculate(new(40,false,100,0),100));
        Check.Equal(6768u,table.Calculate(new(81,false,100,0),100));
        Check.Equal(39600u,table.Calculate(new(199,false,100,0),100));
        Check.Equal(0u,table.Calculate(new(200,false,100,0),100));
        var ordinary=Quest().Replace("[level]\n1 10000","[level]\n40 10000");
        Check.Equal(2268u,table.Calculate(LocalQuestCatalog.GoldPolicy(ordinary+"\n[ignore quest level 4 exp]\n0"),100));
        Check.Equal(11088u,table.Calculate(LocalQuestCatalog.GoldPolicy(ordinary+"\n[ignore quest level 4 exp]\n1"),100));
        var truncate=LocalQuestGoldTable.Parse(Table(basic:33,first:103));
        Check.Equal(10u,truncate.Calculate(new(1,true,33,0),1)); // Truncate twice; one combined product would yield11.
        var intervals=LocalQuestGoldTable.Parse(Table(green:"0 20 70",grey:"10 30 20"));
        Check.Equal(1587u,intervals.Calculate(new(40,false,100,0),55));
        Check.Equal(0u,table.Calculate(new(40,false,0,0),40));
        return Task.CompletedTask;
    }
    private static Task Boundaries()
    {
        foreach(string extra in new[]{"[gold multiple]\n-1","[gold multiple]\n0.5","[gold multiple]\n100\n[gold multiple]\n200",
            "[ignore quest level 4 exp]\n","[ignore quest level 4 exp]\n2","[ignore quest level 4 exp]\n0\n[ignore quest level 4 exp]\n1"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.GoldPolicy(Quest(extra:extra)));
        string text=Table();
        Check.Throws<InvalidDataException>(()=>LocalQuestGoldTable.Parse(text.Replace("72 101","-1 101")));
        Check.Throws<InvalidDataException>(()=>LocalQuestGoldTable.Parse(text.Replace("[gold reward table]","[missing gold table]")));
        Check.Throws<InvalidDataException>(()=>LocalQuestGoldTable.Parse(text.Replace("[epic grey level penalty]","[missing grey]")));
        Check.Throws<InvalidDataException>(()=>LocalQuestGoldTable.Parse(text+"[gold reward table]\n0\n"));
        Check.Throws<OverflowException>(()=>LocalQuestGoldTable.Parse(Table()).Calculate(new(40,false,int.MaxValue,0),40));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([4873,3286,3698,8885,3613]);
        foreach(var (id,expected)in new(ushort,uint)[]{(4873,101),(3286,2268),(3698,6768),(8885,100),(3613,2268)})
        {
            var quest=catalog.Get(id)!;Check.True(quest.UnsupportedReason is null,$"Actual quest{id}: {quest.UnsupportedReason}");
            Check.Equal(expected,catalog.GoldReward(quest,100));
        }
        Check.Equal(0u,catalog.ExperienceReward(catalog.Get(3613)!,100));
        return Task.CompletedTask;
    }
}

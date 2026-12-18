using System.Text.Json;

namespace Serve100.Tests;

internal static class TestSelectionTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Test selection defaults to smoke and explicit suites retain complete catalog",Defaults);
        yield return("Test selection combines group unions with case intersections",Filters);
        yield return("Test selection rejects invalid options unknown groups and empty matches",Refusals);
        yield return("Failed-case replay supports stable identities and legacy names without expanding coverage",FailedReplay);
        yield return("Failed-case replay rejects stale ambiguous empty and duplicate test identities",FailedRefusals);
    }
    private static TestCase[] Catalog()=>[
        new("ProtocolTests","wire success",()=>Task.CompletedTask,true),
        new("QuestCallbackReplayTests","quest replay",()=>Task.CompletedTask),
        new("TownTransitionTests","town success",()=>Task.CompletedTask)];
    private static TestOptions Options(params string[] args)=>TestOptions.Parse(new[]{"--root",Program.Root}.Concat(args).ToArray());
    private static Task Defaults()
    {
        Check.Equal(1,TestSelection.Select(Catalog(),Options()).Count);
        Check.True(Options().IsFiltered);
        foreach(string suite in new[]{"basic","portable","full"})Check.Equal(3,TestSelection.Select(Catalog(),Options("--suite",suite)).Count);
        Check.Equal(3,TestSelection.Select(Catalog(),Options("--all")).Count);
        Check.Equal(3,TestSelection.Select(Catalog(),Options("--list")).Count);
        Check.True(!Options("--suite","basic").IsFiltered);
        return Task.CompletedTask;
    }
    private static Task Filters()
    {
        Check.Equal(2,TestSelection.Select(Catalog(),Options("--group","quests,town")).Count);
        Check.Equal(2,TestSelection.Select(Catalog(),Options("--group","quests","--group","town")).Count);
        Check.Equal("TownTransitionTests",TestSelection.Select(Catalog(),Options("--group","quests,town","--case","SUCCESS"))[0].Group);
        Check.Equal(1,TestSelection.Select(Catalog(),Options("--group","questcallbackreplaytests")).Count);
        Check.Equal(2,TestSelection.Select(Catalog(),Options("--case","wire","--case","town")).Count);
        Check.Equal(1,TestSelection.Select(Catalog(),Options("--group","smoke")).Count);
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        foreach(string[] args in new[]{new[]{"--suite","wrong"},["--group"],["--case",""],["--group","quests,"],["--suite","basic","--suite","basic"],["--all","--group","quests"],["--all","--case","wire"],["--all","--rerun-failed","anything.json"],["--evidence-root","readonly"],["--unknown"],["--list","--list"]})
            Check.Throws<ArgumentException>(()=>Options(args));
        Check.Throws<ArgumentException>(()=>TestSelection.Select(Catalog(),Options("--group","quests,missing")));
        Check.Throws<ArgumentException>(()=>TestSelection.Select(Catalog(),Options("--case","no such case")));
        return Task.CompletedTask;
    }
    private static string Report(object[] rows)
    {
        string directory=Path.Combine(Program.Work,"selection-reports");Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,Guid.NewGuid().ToString("N")+".json");
        File.WriteAllText(path,JsonSerializer.Serialize(new{Results=rows}));return path;
    }
    private static Task FailedReplay()
    {
        string modern=Report([new{Name="quest replay",Id="QuestCallbackReplayTests::quest replay",Passed=false},new{Name="wire success",Id="ProtocolTests::wire success",Passed=true}]);
        var selected=TestSelection.Select(Catalog(),Options("--rerun-failed",modern));Check.Equal(1,selected.Count);Check.Equal("quest replay",selected[0].Name);
        string legacy=Report([new{Name="town success",Passed=false},new{Name="wire success",Passed=true}]);
        Check.Equal("town success",TestSelection.Select(Catalog(),Options("--rerun-failed",legacy))[0].Name);
        Check.Throws<ArgumentException>(()=>TestSelection.Select(Catalog(),Options("--rerun-failed",modern,"--group","town")));
        Check.True(Options("--rerun-failed",modern).IsFiltered);return Task.CompletedTask;
    }
    private static Task FailedRefusals()
    {
        string none=Report([new{Name="wire success",Passed=true}]);
        Check.Throws<ArgumentException>(()=>TestSelection.Select(Catalog(),Options("--rerun-failed",none)));
        string stale=Report([new{Name="removed case",Passed=false}]);
        Check.Throws<ArgumentException>(()=>TestSelection.Select(Catalog(),Options("--rerun-failed",stale)));
        string ambiguous=Report([new{Name="wire success",Passed=false}]);
        var catalog=Catalog().Append(new TestCase("OtherTests","wire success",()=>Task.CompletedTask)).ToArray();
        Check.Throws<ArgumentException>(()=>TestSelection.Select(catalog,Options("--rerun-failed",ambiguous)));
        Check.Throws<InvalidOperationException>(()=>TestSelection.Select(Catalog().Append(Catalog()[0]).ToArray(),Options("--all")));
        return Task.CompletedTask;
    }
}

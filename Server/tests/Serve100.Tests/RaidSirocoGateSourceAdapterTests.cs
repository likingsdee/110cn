using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RaidSirocoGateSourceAdapterTests
{
    private static readonly string[] Actions=["Action/Etc_0_0.act","Action/Etc_1.act","Action/Etc_2.act","Action/Etc_3.act"];
    private static string Block(string tag,IEnumerable<string> values)=>"["+tag+"]\n"+string.Join(" ",values.Select(v=>"`"+v+"`"))+"\n[/"+tag+"]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("mob quoted etc declaration remains unique beside nested numeric recovery selectors",()=>
        {
            string source=Block("etc action",Actions)+"[emergency state recovery]\n[ignore condition]\n[etc action]\n1 2\n[/etc action]\n[/ignore condition]\n[/emergency state recovery]\n";
            Check.True(SirocoGateSourceAdapter.References(source,"etc action",4).SequenceEqual(Actions));
            return Task.CompletedTask;
        });
        yield return("mob resource declaration refuses malformed mixed missing and duplicate quoted blocks",()=>
        {
            string valid=Block("etc action",Actions);
            foreach(string source in new[]{"",Block("etc action",Actions.Take(3)),Block("etc action",Actions.Append("Action/extra.act")),
                valid+valid,valid+"[etc action]\n`broken` 1\n[/etc action]\n",valid+"[etc action]\nunknown\n[/etc action]\n",
                "[etc action]\n1 2\n[/etc action]\n",valid.Replace("`Action/Etc_1.act`","`Action/Etc_1.act\n")})
                Check.Throws<InvalidDataException>(()=>SirocoGateSourceAdapter.References(source,"etc action",4));
            return Task.CompletedTask;
        });
        yield return("mob proc and last use single complete quoted references without numeric selector fallback",()=>
        {
            foreach(string tag in new[]{"proc action","last action"})
            {
                string source=Block(tag,["Action/Shared.act"]);
                Check.True(SirocoGateSourceAdapter.References(source,tag,1).SequenceEqual(new[]{"Action/Shared.act"}));
                Check.Throws<InvalidDataException>(()=>SirocoGateSourceAdapter.References(source+source,tag,1));
                Check.Throws<InvalidDataException>(()=>SirocoGateSourceAdapter.References("["+tag+"]\n1 2\n",tag,1));
            }
            return Task.CompletedTask;
        });
    }
}

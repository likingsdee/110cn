using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommercePreparationCacheTests
{
    private static IEnumerable<(string,Func<Task>)> StartupCases()
    {
        yield return("Commerce block parser preserves native closed and fallback boundaries",BlockBoundaries);
        yield return("Commerce block invariant case preserves Kelvin aliases without changing content",KelvinBlocks);
        yield return("Commerce repeated unterminated blocks reject without regex timeout",UnterminatedBlocks);
    }
    private static Task BlockBoundaries()
    {
        foreach(var (input,expected) in new (string,string)[]{
            ("\r\n[TaG]\t\r\n \r\n alpha\r\n[/tAg]suffix\r\n","alpha\n"),
            ("[tag]inline\n[/tag]tail","inline\n"),
            ("\t[tag]\nbody\n[/tag]\n",""),
            ("[tag]\n[/tag]",""),
            ("[tag]\nvalue\n[next]\n2","value\n"),
            ("[tag]\none\n[tag]\ntwo\n[/tag]","one\n[tag]\ntwo\n"),
            ("[tag]\none\n[/tag]\n[tag]\ntwo","one\n"),
            ("[tag]\u0085\u00a0\nvalue\n[/tag]","value\n")})
            Check.Equal(expected,CommerceResourceTexts.Block(input,"tag"));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Block("[tag]\na\n[/tag]\n[tag]\nb\n[/tag]","tag"));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Block("[tag]\na\n[tag]\nb","tag"));
        return Task.CompletedTask;
    }
    private static Task KelvinBlocks()
    {
        Check.Equal("K body\n",CommerceResourceTexts.Block("[pacKage]\nK body\n[/pacKage]","package"));
        Check.Equal("body\n",CommerceResourceTexts.Block("[package]\nbody\n[/package]","pacKage"));
        Check.Equal("",CommerceResourceTexts.Block("[pacKage]\nbody","package"));
        return Task.CompletedTask;
    }
    private static Task UnterminatedBlocks()
    {
        string input=string.Concat(Enumerable.Repeat("[independent result]\n123 456\n",30000));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Block(input,"independent result"));
        return Task.CompletedTask;
    }
}

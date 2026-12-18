using System.Text.Json;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommercePreparationCacheTests
{
    private const string DisassemblyItem="[value]\n100\n[rarity]\n0\n[minimum level]\n10\n";
    private const string DisassemblyConfig="[cube creation const]\n100 2 3\n[cube index]\n`[no element]` 10\n[/cube index]\n";
    private static IEnumerable<(string,Func<Task>)> DisassemblyPreparationCases()
    {
        yield return("Commerce prepared disassembly keeps lazy rejection and unselected rarity boundaries",DisassemblyBoundaries);
        yield return("Commerce NPC disassembly selects a single certain independent reward",IndependentRewards);
        yield return("Commerce disassembly configurations isolate owners and share immutable concurrent results",DisassemblyConcurrent);
    }
    private static Task IndependentRewards()
    {
        static string Group(string output)=>"[particular item]\n[input index]\n20 21\n[/input index]\n[output index]\n"
            +output+"\n[/output index]\n[/particular item]\n";
        static string Config(string groups)=>DisassemblyConfig+"[independent result]\n"+groups+"[/independent result]\n";
        string group=Group("11 1000 60");
        var recipe=LocalDisassemblyRecipe.Parse(20,DisassemblyItem,Config(group));
        Check.Equal(new KeyValuePair<uint,uint>(11,60),recipe.Roll(new Random(1)).Single());
        foreach(string unsupported in new[]{Group("11 900 60"),Group("11 1000 0"),Group("11 500 1 12 500 2"),
            Group("11 1000 60 extra"),group+Group("12 1000 60"),group.Replace("[/output index]","[unknown]")})
            Check.Throws<InvalidDataException>(()=>LocalDisassemblyRecipe.Parse(20,DisassemblyItem,Config(unsupported)));
        return Task.CompletedTask;
    }
    private static void DisassemblyRejects(string item,string config,string expected)
    {
        try {LocalDisassemblyRecipe.Parse(20,item,new LocalDisassemblyConfiguration(config));throw new Exception("Expected disassembly rejection");}
        catch(InvalidDataException error){Check.Equal(expected,error.Message);}
    }
    private static Task DisassemblyBoundaries()
    {
        string events="[event result]\n20 10 1\n[/event result]\n";
        string badIndependent="[independent result]\n[particular item]\n[input index]\n1\n[input index]\n2\n[/particular item]\n[/independent result]\n";
        DisassemblyRejects(DisassemblyItem+"[cannot disjoint]\n1\n",DisassemblyConfig+events+badIndependent,"PVF prohibits equipment disassembly");
        DisassemblyRejects(DisassemblyItem,DisassemblyConfig+events+badIndependent,"Event disassembly recipe is unsupported");
        string independent="[independent result]\n[particular item]\n[input index]\n20\n[/particular item]\n"
            +"[particular item]\n[input index]\n1\n[input index]\n2\n[/particular item]\n[/independent result]\n";
        DisassemblyRejects(DisassemblyItem,DisassemblyConfig+independent,"Independent disassembly recipe is unsupported");
        string unusedBad="[additional result]\n0 1 -2\n[additional result const]\n0 -1 1 1 0\n";
        var accepted=LocalDisassemblyRecipe.Parse(20,DisassemblyItem,new LocalDisassemblyConfiguration(DisassemblyConfig+unusedBad));
        Check.Equal(2u,accepted.BaseCount);Check.True(accepted.Ordinary!.Additional.IsEmpty);
        DisassemblyRejects(DisassemblyItem.Replace("[rarity]\n0","[rarity]\n1"),DisassemblyConfig+unusedBad,"Disassembly reward ID invalid");
        DisassemblyRejects(DisassemblyItem,DisassemblyConfig+unusedBad.Replace("0 1 -2","0 2 -2"),"Disassembly output table truncated");
        DisassemblyRejects(DisassemblyItem,DisassemblyConfig+unusedBad.Replace("0 -1 1 1 0","0 -1 1 1 0 5"),"Disassembly coefficient tail mismatch");
        string badExpanded="[additional result expand]\n1 11\n[additional result expand const]\n1\n"
            +"[exclude additional result expand]\n20\n[/exclude additional result expand]\n";
        DisassemblyRejects(DisassemblyItem,DisassemblyConfig+badExpanded,"Disassembly coefficient table truncated");
        Check.True(CommerceResourceTexts.Blocks("[tag]\na\n[/tag]\n[tag]\nb\n[/tag]\n[tag]\nc","tag").SequenceEqual(new[]{"a\n","b\n"}));
        Check.True(!CommerceResourceTexts.Blocks("[tag]\na","tag").Any());
        return Task.CompletedTask;
    }
    private static async Task DisassemblyConcurrent()
    {
        string config=DisassemblyConfig+"[additional result]\n1 11\n[additional result const]\n1 2 50 0\n";
        var first=new LocalDisassemblyConfiguration(config);var second=new LocalDisassemblyConfiguration(config.Replace("[no element]` 10","[no element]` 12"));
        var results=await Task.WhenAll(Enumerable.Range(0,32).Select(i=>Task.Run(()=>LocalDisassemblyRecipe.Parse(20,DisassemblyItem,i%2==0?first:second))));
        for(int i=0;i<results.Length;i++)
        {
            Check.Equal(i%2==0?10u:12u,results[i].BaseItem);Check.Equal(2u,results[i].BaseCount);
            Check.True(results[i].Ordinary!.Additional.SequenceEqual(new uint[]{11}));
            Check.Equal(JsonSerializer.Serialize(results[i%2]),JsonSerializer.Serialize(results[i]));
        }
        var one=CommerceTests.FixtureCatalog(equipment:true,disassemblySuffix:"[event result]\n20 10 1\n[/event result]\n");
        var two=CommerceTests.FixtureCatalog(equipment:true);
        Check.Throws<InvalidDataException>(()=>one.DisassemblyRewards(20));
        Check.Equal(2u,two.DisassemblyRewards(20,new Random(1))[10]);
    }
}

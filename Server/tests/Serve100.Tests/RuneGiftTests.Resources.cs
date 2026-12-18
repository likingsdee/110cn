using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    private const string RuneResourceHash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string RuneEquipment="[name]\n`Test talisman`\n[grade]\n97\n[rarity]\n3\n[usable job]\n`[swordman]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n95\n[price]\n0\n[value]\n0\n[creation rate]\n0\n[weight]\n0\n[equipment type]\n`[talisman]` 16\n[useable growtype]\n1\n[/useable growtype]\n[rune skillIndex]\n9\n";
    private const string RuneSource="[name]\n`Test random talisman box`\n[grade]\n1\n[rarity]\n3\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[stackable type]\n`[legacy]` 0\n[action type]\n`[rune random box]` 1 0\n[/action type]\n[action usable place]\n`[village]`\n[/action usable place]\n";

    public static IEnumerable<(string,Func<Task>)> ResourceCases()
    {
        yield return("Rune gift resources preserve talisman subtype profession rarity and permanent special ownership",RuneProduct);
        yield return("Rune random box resources retain full candidates and exact own-class rarity probabilities",RuneRandomResources);
        yield return("Rune random resource preparation rejects malformed source rules and incomplete candidate dependencies",RuneRandomRefusals);
    }
    public static IEnumerable<(string,Func<Task>)> FullResourceCases()
    {yield return("Rune gift actual PVF prepares all620 Pandemonium candidates including Blade Shadow and declared random probabilities",RuneActualResources);}

    private static Task RuneProduct()
    {
        var product=LocalRuneGiftCatalog.ParseProduct(100400002,RuneEquipment,RuneResourceHash);
        Check.Equal(LocalSpecialItemKind.RuneTotem,product.Template.Kind);Check.Equal((ushort)34,product.Template.WornSlot);
        Check.Equal((ushort)0,product.Template.MaximumDurability);Check.Equal((byte)95,product.Template.MinimumLevel);
        Check.Equal(new LocalRuneTemplate(0,1,3,1,9),product.Template.Rune!);Check.Equal((byte)1,product.AttachType);
        Check.Equal(RuneResourceHash,product.Template.ResourceHash);Check.True(product.Template.ResourceExpiration is null);
        Check.True(product.Abilities.IsEmpty);Check.Equal(0u,product.Model);Check.Equal(0L,product.ResourcePeriod);
        foreach(string bad in new[]{RuneEquipment.Replace("[talisman]` 16","[talisman]` 15"),
            RuneEquipment.Replace("[rarity]\n3","[rarity]\n4"),RuneEquipment.Replace("[useable growtype]\n1","[useable growtype]\n0"),
            RuneEquipment+"[expiration date]\n`2030-01-01 00:00:00`\n",RuneEquipment+"[unknown instance effect]\n1\n",
            RuneEquipment+"[rune skillIndex]\n10\n"})
            Check.Throws<InvalidDataException>(()=>LocalRuneGiftCatalog.ParseProduct(100400002,bad,RuneResourceHash));
        return Task.CompletedTask;
    }
    private static LocalRuneGiftCatalog RuneCatalog(string source=RuneSource,string? rare=null,string? rules=null)
    {
        var texts=new Dictionary<string,string>{{"source",source},{"unique",RuneEquipment},
            {"rare",rare??RuneEquipment.Replace("[rarity]\n3","[rarity]\n2")},
            {"etc/runebook.etc","[talisman skill info]\n`[swordman]` 1 9 100400002 100400307\n[/talisman skill info]\n"},
            {"etc/runesystem.etc",rules??"[random choose info]\n1 0 500 2 9700 3 300\n[/random choose info]\n[random choose info]\n1 30001 10000 2 9000 3 1000\n[/random choose info]\n"}};
        return new(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"stackable",new Dictionary<long,string>{{490708142,"source"}}},
                {"equipment",new Dictionary<long,string>{{100400002,"unique"},{100400307,"rare"}}}}));
    }
    private static Task RuneRandomResources()
    {
        var catalog=RuneCatalog();Check.Equal(1,catalog.Prepare([490708142]));var box=catalog.GetRandomBox(490708142)!;
        Check.Equal((byte)1,box.Group);Check.Equal(0u,box.RuleIndex);Check.Equal(500u,box.OwnClassChance);
        Check.Equal(2,box.Candidates.Length);Check.True(box.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(2,9700),new LocalRuneRarityWeight(3,300)}));
        Check.True(box.Candidates.All(c=>c.Job==0&&c.GrowType==1&&c.Group==1&&c.SkillIndex==9));
        Check.True(catalog.GetProduct(100400002) is not null);Check.True(box.Source.PvfGiftItem);
        var alternate=RuneCatalog(RuneSource.Replace("1 0","1 30001"));Check.Equal(1,alternate.Prepare([490708142]));
        Check.Equal(10000u,alternate.GetRandomBox(490708142)!.OwnClassChance);
        Check.Equal(9000u,alternate.GetRandomBox(490708142)!.Rarities[0].Weight);
        foreach(string places in new[]{"`[seria room]` `[village]`","`[village]` `[seria room]`"})
        {
            var townSource=RuneCatalog(RuneSource.Replace("`[village]`",places));
            Check.Equal(1,townSource.Prepare([490708142]));
        }
        const string characterPurchase="[purchase limit]\n`character` `accumulate` 1\n[/purchase limit]\n[need material]\n490709560 45\n[/need material]\n";
        var characterSource=RuneCatalog(RuneSource+characterPurchase);Check.Equal(1,characterSource.Prepare([490708142]));
        foreach(string badPurchase in new[]{characterPurchase.Replace("accumulate","weekly"),
            characterPurchase.Replace("accumulate` 1","accumulate` 0"),characterPurchase.Replace("490709560 45","490709560 0")})
        {var refused=RuneCatalog(RuneSource+badPurchase);Check.Equal(0,refused.Prepare([490708142]));}
        return Task.CompletedTask;
    }
    private static Task RuneRandomRefusals()
    {
        foreach(var catalog in new[]{RuneCatalog(RuneSource.Replace("1 0","1 999")),
            RuneCatalog(rare:RuneEquipment+"[expiration date]\n`2030-01-01 00:00:00`\n"),
            RuneCatalog(rules:"[random choose info]\n1 0 500 2 9700 3 299\n[/random choose info]\n"),
            RuneCatalog(RuneSource.Replace("`[village]`","`[village]` `[dungeon]`")),
            RuneCatalog(RuneSource.Replace("`[village]`","`[village]` `[village]`")),
            RuneCatalog(RuneSource+"[unknown box effect]\n1\n")})
        {Check.Equal(0,catalog.Prepare([490708142]));Check.True(catalog.Unavailable.ContainsKey(490708142));}
        Check.Throws<InvalidDataException>(()=>LocalRuneGiftCatalog.ParseProduct(100400002,RuneEquipment.Replace("[swordman]","[all]"),RuneResourceHash));
        return Task.CompletedTask;
    }
    private static Task RuneActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalRuneGiftCatalog(provider);uint[] ids=[490708142,490709027,490014161,490708141];
        Check.Equal(4,catalog.Prepare(ids));foreach(uint id in ids)
        {
            var candidates=catalog.GetRandomBox(id)!.Candidates;
            Check.Equal(620,candidates.Length);Check.Equal(62,candidates.Select(c=>(c.Job,c.GrowType)).Distinct().Count());
            Check.Equal(310,candidates.Count(c=>c.Rarity==2));Check.Equal(310,candidates.Count(c=>c.Rarity==3));
        }
        var bladeShadow=catalog.GetRandomBox(490708142)!.Candidates.Where(c=>c.Job==11&&c.GrowType==5).ToArray();
        Check.True(bladeShadow.Select(c=>c.TemplateId).Order().SequenceEqual(Enumerable.Range(0,10).Select(i=>400400000u+(uint)i)));
        Check.True(bladeShadow.Select(c=>c.SkillIndex).Distinct().Order().SequenceEqual(new uint[]{287,288,289,292,293}));
        Check.Equal(500u,catalog.GetRandomBox(490708142)!.OwnClassChance);
        Check.Equal(10000u,catalog.GetRandomBox(490709027)!.OwnClassChance);
        Check.True(catalog.GetRandomBox(490709027)!.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(2,9000),new LocalRuneRarityWeight(3,1000)}));
        Check.True(catalog.GetRandomBox(490014161)!.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(2,10000)}));
        Check.True(catalog.GetRandomBox(490708141)!.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(3,10000)}));
        Check.Equal(new LocalRuneTemplate(0,1,3,1,9),catalog.GetProduct(100400002)!.Template.Rune!);
        return Task.CompletedTask;
    }
}

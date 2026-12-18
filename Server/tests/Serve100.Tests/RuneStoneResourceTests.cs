using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RuneStoneResourceTests
{
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Stone="[name]\n`Synthetic rune`\n[explain]\n`A resource effect`\n[grade]\n1\n[rarity]\n0\n[usable job]\n`[swordman]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n95\n[stackable type]\n`[rune]` 0\n[usable first growtype]\n1\n[/usable first growtype]\n[rune skillIndex]\n9\n[rune option]\n`terracotta` 0\n[equipment parameter]\n[skill data up]\n`[swordman]` 9 `[all]` `[skill attack data]` 0 `%` 1\n[/skill data up]\n[/equipment parameter]\n";
    private const string Source="[name]\n`Synthetic rune random box`\n[grade]\n1\n[rarity]\n2\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[legacy]` 0\n[action type]\n`[rune random box]` 0 0\n[/action type]\n[action usable place]\n`[seria room]` `[village]`\n[/action usable place]\n";
    private static readonly string[] Camps=["terracotta","circlemage","guardians","antiquitylibrary","secondpact"];

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Rune stone resource factory freezes native job grow rarity camp skill and complete permanent product",Product);
        yield return("Rune stone resource factory refuses acquisition flags malformed effects and conflicting creation parameters",Refusals);
        yield return("Rune stone fixed and selection gifts resolve complete special rewards through the shared factory",DirectGifts);
        yield return("Rune stone random resources preserve all camps rarities exact probabilities and row identities",RandomResources);
        yield return("Rune stone random resources refuse incomplete duplicate or mismatched book dependencies without dropping candidates",RandomRefusals);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Rune stone actual PVF prepares all16160 complete rune rewards and native group0 random boxes",Actual);}

    private static string Definition(int camp,int rarity)=>Stone.Replace("[rarity]\n0",$"[rarity]\n{rarity}")
        .Replace("`terracotta` 0",$"`{Camps[camp]}` {rarity}").Replace("[minimum level]\n95",$"[minimum level]\n{(rarity==3?100:95)}");
    private static Task Product()
    {
        for(int camp=0;camp<5;camp++)
        for(int rarity=0;rarity<4;rarity++)
        {
            var product=LocalPvfGiftSpecialResources.Parse(10605201,Definition(camp,rarity),Hash);
            Check.Equal(LocalSpecialItemKind.RuneStone,product.Template.Kind);Check.Equal((ushort)320,product.Template.WornSlot);
            Check.Equal((ushort)0,product.Template.MaximumDurability);Check.Equal((ushort)1,product.Template.UsableJobs);
            Check.Equal((byte)(rarity==3?100:95),product.Template.MinimumLevel);
            Check.Equal(new LocalRuneStoneTemplate(0,2,(byte)rarity,(byte)(camp+1),9),product.Template.RuneStone!);
            Check.True(product.Template.Rune is null);Check.Equal(Hash,product.Template.ResourceHash);Check.Equal((byte)1,product.AttachType);
            Check.True(product.Abilities.IsEmpty);Check.Equal(0u,product.Model);Check.Equal(0L,product.ResourcePeriod);
            Check.True(product.Template.ResourceExpiration is null);Check.Equal(0u,product.Template.RelativeLifetimeSeconds);
        }
        var independent=LocalPvfGiftSpecialResources.Parse(10605201,Stone.Replace("swordman","demonic swordman")
            .Replace("[usable first growtype]\n1","[usable first growtype]\n0"),Hash);
        Check.Equal(new LocalRuneStoneTemplate(9,1,0,1,9),independent.Template.RuneStone!);
        // Native10610670 and10610672 declare fractional static effects.
        var fractional=LocalPvfGiftSpecialResources.Parse(10605201,Stone.Replace("[skill attack data]` 0 `%` 1","[static]` 2 `%` 1.5"),Hash);
        Check.Equal(LocalSpecialItemKind.RuneStone,fractional.Template.Kind);
        return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        foreach(string invalid in new[]{Stone.Replace("[rune]` 0","[rune]` 1"),Stone.Replace("terracotta","unknown"),
            Stone.Replace("`terracotta` 0","`terracotta` 1"),Stone.Replace("[minimum level]\n95","[minimum level]\n100"),
            Stone.Replace("[usable first growtype]\n1","[usable first growtype]\n0"),Stone.Replace("[swordman]","[all]"),
            Stone.Replace("[skill attack data]","[unknown effect]"),Stone.Replace("`%` 1","`%` broken"),
            Stone.Replace("[/equipment parameter]",""),Stone+"[rune skillIndex]\n10\n",
            Stone+"[expiration date]\n`2030-01-01 00:00:00`\n",Stone+"[usable period]\n30\n",
            Stone+"[stack limit]\n100\n",Stone+"[trade limit]\n1 `[account]`\n",Stone+"[price]\n1\n",
            Stone+"[daily delete item]\n",Stone+"[unknown acquisition flag]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(10605201,invalid,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(10605201,Stone,Hash,model:1));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(10605201,Stone,Hash,resourcePeriod:30));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(10605201,Stone,Hash,verifiedLifetimeSeconds:30));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(10605201,Stone,Hash,attachType:5));
        return Task.CompletedTask;
    }
    private static CommerceResourceTexts Resources(string? source=null,string? book=null,string? rules=null,Func<int,string,string>? change=null)
    {
        var texts=new Dictionary<string,string>{{"box",source??Source},{"etc/runebook.etc",book??"[rune skill info]\n`[swordman]` 1 9 "+string.Join(' ',Enumerable.Range(0,20).Select(i=>10605201+i))+"\n[/rune skill info]\n"},
            {"etc/runesystem.etc",rules??"[random choose info]\n0 0 3500 0 7000 1 2000 2 900 3 100\n[/random choose info]\n"}};
        var stackable=new Dictionary<long,string>{{490708157,"box"}};
        for(int i=0;i<20;i++)
        {string path="rune-"+i;string text=Definition(i/4,i%4);texts[path]=change?.Invoke(i,text)??text;stackable[10605201+i]=path;}
        return new(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",new Dictionary<long,string>()},{"stackable",stackable}});
    }
    private static Task DirectGifts()
    {
        const string common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
        foreach(string source in new[]{common+"[stackable type]\n`[usable cera package]` 0\n[package data]\n10605201 1\n[/package data]\n",
            common+"[stackable type]\n`[booster selection]` 0\n[booster selection num]\n1\n[booster select category]\n0 0\n[etc]\n10605201 1\n[/etc]\n[/booster select category]\n"})
        {
            var catalog=new LocalPvfGiftBoxCatalog(Resources(source));catalog.Prepare([490708157]);
            var box=catalog.Get(490708157)??throw new Exception(catalog.UnavailableReasons.GetValueOrDefault(490708157u));
            var reward=box.Categories.Single().Rewards.Single();Check.True(reward.UnavailableReason is null,reward.UnavailableReason??"");
            Check.Equal(LocalSpecialItemKind.RuneStone,reward.SpecialProduct!.Template.Kind);Check.True(reward.Template is null);
        }
        return Task.CompletedTask;
    }
    private static Task RandomResources()
    {
        var catalog=new LocalRuneGiftCatalog(Resources());Check.Equal(1,catalog.Prepare([490708157]));
        var box=catalog.GetRandomBox(490708157)!;Check.Equal((byte)0,box.Group);Check.Equal(3500u,box.OwnClassChance);
        Check.True(box.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(0,7000),new LocalRuneRarityWeight(1,2000),new LocalRuneRarityWeight(2,900),new LocalRuneRarityWeight(3,100)}));
        Check.Equal(20,box.Candidates.Length);Check.Equal(20,box.Candidates.Select(c=>c.TemplateId).Distinct().Count());
        Check.True(box.Candidates.All(c=>c.Job==0&&c.GrowType==1&&c.Group==0&&c.SkillIndex==9));
        foreach(byte rarity in new byte[]{0,1,2,3})Check.Equal(5,box.Candidates.Count(c=>c.Rarity==rarity));
        Check.True(box.Candidates.Select(c=>(c.Product.Template.RuneStone!.Camp,c.Rarity)).ToHashSet().SetEquals(
            from camp in Enumerable.Range(1,5) from rarity in Enumerable.Range(0,4) select ((byte)camp,(byte)rarity)));
        catalog.Prepare([10605201]);Check.Equal(LocalSpecialItemKind.RuneStone,catalog.GetProduct(10605201)!.Template.Kind);
        return Task.CompletedTask;
    }
    private static Task RandomRefusals()
    {
        string row="[rune skill info]\n`[swordman]` 1 9 "+string.Join(' ',Enumerable.Range(0,20).Select(i=>10605201+i))+"\n[/rune skill info]\n";
        foreach(var resources in new[]{Resources(book:row.Replace("10605220","99999999")),Resources(book:row+row),
            Resources(book:row.Replace("10605220","10605201")),Resources(book:row.Replace("`[swordman]` 1 9","`[swordman]` 1 10")),
            Resources(change:(i,text)=>i==19?text.Replace("`secondpact` 3","`terracotta` 3"):text),
            Resources(change:(i,text)=>i==19?text+"[unknown effect]\n1\n":text),
            Resources(rules:"[random choose info]\n0 0 3500 0 7000 1 2000 2 899 3 100\n[/random choose info]\n"),
            Resources(rules:"[random choose info]\n0 0 3500 0 7000 1 2000 2 900 2 100\n[/random choose info]\n")})
        {
            var catalog=new LocalRuneGiftCatalog(resources);Check.Equal(0,catalog.Prepare([490708157]));
            Check.True(catalog.GetRandomBox(490708157) is null);Check.True(catalog.Unavailable.ContainsKey(490708157));
            Check.True(catalog.GetProduct(10605201) is null);
        }
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalRuneGiftCatalog(provider);Check.Equal(1,catalog.Prepare([490708157]));
        var box=catalog.GetRandomBox(490708157)??throw new Exception(catalog.Unavailable.GetValueOrDefault(490708157u));
        Check.Equal((byte)0,box.Group);Check.Equal(4u,box.RuleIndex);Check.Equal(164u,box.OwnClassChance);
        Check.True(box.Rarities.SequenceEqual(new[]{new LocalRuneRarityWeight(2,10000)}));Check.Equal(16160,box.Candidates.Length);
        foreach(byte rarity in new byte[]{0,1,2,3})Check.Equal(4040,box.Candidates.Count(c=>c.Rarity==rarity));
        Check.Equal(16160,box.Candidates.Select(c=>c.TemplateId).Distinct().Count());
        Check.Equal(808,box.Candidates.Select(c=>(c.Job,c.GrowType,c.SkillIndex)).Distinct().Count());
        Check.Equal(new LocalRuneStoneTemplate(0,2,0,1,9),catalog.GetProduct(10605201)!.Template.RuneStone!);
        Check.True(box.Candidates.All(c=>c.Product.Template.Kind==LocalSpecialItemKind.RuneStone&&c.Product.Template.ResourceHash.Length==64));
        return Task.CompletedTask;
    }
}

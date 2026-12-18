using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lucky-box catalog preserves all grade weights duplicate item outcomes limited weights and complete templates",Complete);
        yield return("Lucky-box catalog rejects partial pools unknown labels malformed tuples and unsupported reward metadata",Rejects);
        yield return("Lucky-box monthly reward deadline before at and after first-day reset preserves account common inventory",Monthly);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 lucky-box complete 44 reward templates monthly account-common coin and native pool weights",Actual);}
    private const string Source="[stackable type]\n`[lucky box]` 1\n[action type]\n`[ancient hero lucky box]`\n[/action type]\n[action usable place]\n`[seria room]` `[dont use assult]`\n[/action usable place]\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
    private const string Reward="[stackable type]\n`[material]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
    private static string Configuration()
    {
        string[] types=["rare","unique","epic","mythology"],grades=["grade b","grade a","grade s","grade ss"];
        return "[lucky box type random]\n`rare` 89949 `unique` 10000 `epic` 50 `mythology` 1\n[/lucky box type random]\n"
            +"[lucky box result grade random]\n"+string.Join(' ',types.SelectMany(type=>grades.Select((grade,i)=>$"`{type}` `{grade}` {(i==0?100000:0)}")))
            +"\n[/lucky box result grade random]\n"+string.Concat(grades.Select(grade=>$"[result item group]\n[result grade]\n`{grade}`\n[item list]\n20 2 60000 0 20 3 40000 1\n[/item list]\n[/result item group]\n"))
            +"[treasure gage info]\n`grade b` 10 `grade a` 10 `grade s` 10 `grade ss` 10\n[/treasure gage info]\n[treasure gage max]\n1000\n"
            +"[multi open bonus multiply count]\n2\n[limited item random]\n21 1 250 1 22 1 750 1\n[/limited item random]\n";
    }
    private static LocalPvfAncientHeroLuckyBoxCatalog Catalog(string? configuration=null,string reward=Reward,bool commerceRoots=false)
    {
        var texts=new Dictionary<string,string>{{"source",Source},{"reward",reward},{"limited1",Reward},{"limited2",Reward},
            {LocalPvfAncientHeroLuckyBoxCatalog.ConfigurationPath,configuration??Configuration()}};
        var index=new Dictionary<long,string>{{490708135,"source"},{20,"reward"},{21,"limited1"},{22,"limited2"}};
        if(commerceRoots)
        {
            texts["ordinary"]="[stackable type]\n`[material]` 0\n[stackable type]\n`[quest]` 0\n";
            foreach(int id in Enumerable.Range(1000,5000))index[id]="ordinary";
        }
        return new(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index}}));
    }
    private static Task Complete()
    {
        var catalog=Catalog();Check.Equal(1,catalog.Prepare([490708135]));Check.Equal(4,catalog.Templates.Count());
        var row=catalog.FindLuckyBox(490708135)!;Check.Equal(89949u,row.Types[0].Weight);
        Check.Equal(16,row.Grades.Sum(x=>x.Value.Length));Check.Equal(12,row.Grades.Sum(x=>x.Value.Count(v=>v.Weight==0)));
        Check.Equal(8,row.Rewards.Sum(x=>x.Value.Length));Check.Equal(2u,row.Rewards[1][0].Count);Check.Equal(3u,row.Rewards[1][1].Count);
        Check.Equal(1u,row.Rewards[1][1].Flag);Check.Equal(1000u,row.LimitedRewards.Aggregate(0u,(sum,x)=>sum+x.Weight));
        Check.Equal(2u,row.MultiOpenMultiplier);Check.Equal(1000u,row.TreasureGaugeMaximum);Check.Equal(10u,row.TreasureGaugeIncrements[4]);
        Check.Equal(1,catalog.Prepare([490708135]));Check.Equal(4,catalog.Templates.Count());
        var mixed=Catalog(commerceRoots:true);
        Check.Equal(1,mixed.Prepare(Enumerable.Range(1000,5000).Select(id=>(uint)id).Append(490708135u)));
        Check.Equal(4,mixed.Templates.Count());Check.Equal(0,mixed.Unavailable.Count());return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        string good=Configuration();
        foreach(string text in new[]{good.Replace("`mythology` 1","`unknown` 1"),good.Replace("20 3 40000 1","20 3 40000"),
            good.Replace("21 1 250 1","999 1 250 1"),good.Replace("[/result item group]",""),good+"[item list]\n20 1 1 0\n[/item list]\n",
            good.Replace("`grade ss` 10","`grade s` 10"),good+"[unverified reward policy]\n1\n"})
        {
            var catalog=Catalog(text);Check.Equal(0,catalog.Prepare([490708135]));Check.Equal(0,catalog.Templates.Count());
            Check.True(catalog.Unavailable.ContainsKey(490708135));Check.True(catalog.FindLuckyBox(490708135) is null);
        }
        var bad=Catalog(reward:Reward+"[unverified expiration]\n30\n");Check.Equal(0,bad.Prepare([490708135]));Check.Equal(0,bad.Templates.Count());
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfAncientHeroLuckyBoxCatalog(provider);
        Check.True(catalog.Prepare([490708135])==1,catalog.Unavailable.GetValueOrDefault(490708135u,"Lucky-box complete resource unavailable"));
        var row=catalog.FindLuckyBox(490708135)!;
        Check.Equal(45,catalog.Templates.Count());Check.Equal(45,row.Rewards.Sum(x=>x.Value.Length));Check.Equal(2,row.LimitedRewards.Length);
        Check.Equal(1000u,row.LimitedRewards.Aggregate(0u,(sum,x)=>sum+x.Weight));Check.Equal(100000u,row.Types.Aggregate(0u,(sum,x)=>sum+x.Weight));
        Check.True(catalog.Templates.Single(x=>x.TemplateId==490709560).AccountCommonInventory);
        Check.True(catalog.Templates.Single(x=>x.TemplateId==490709560).FatigueTimeMonthlyDeletion);
        Check.True(catalog.Templates.Single(x=>x.TemplateId==490708090).AccountAfterFirstTrade);
        Check.Equal(2592000u,catalog.Templates.Single(x=>x.TemplateId==490708090).RelativeLifetimeSeconds);
        Check.Equal("B31D6690BB19EA2F29EC335BEEC3B2F6E5D0B6CC5D53CBCEF5E0D1DAF1A64D7B",row.ConfigurationHash);
        return Task.CompletedTask;
    }
    private static Task Monthly()
    {
        var template=LocalPvfGiftItemTemplates.Parse(490709560,false,Reward+"[fatiguetime monthly delete]\n[stack in account common item inventory]\n",new string('A',64));
        Check.True(template.AccountCommonInventory);Check.True(template.FatigueTimeMonthlyDeletion);
        var first=new DateTimeOffset(2026,11,1,6,0,0,TimeSpan.FromHours(8));
        foreach(var now in new[]{first.AddHours(-6),first.AddSeconds(-1),first.AddDays(-1)})
            Check.Equal(first.ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(template,2,now).Attributes.ExpiresAt!.Value);
        foreach(var now in new[]{first,first.AddSeconds(1),first.AddDays(5)})
            Check.Equal(first.AddMonths(1).ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(template,2,now).Attributes.ExpiresAt!.Value);
        var yearEnd=new DateTimeOffset(2026,12,31,23,59,0,TimeSpan.FromHours(8));
        Check.Equal(new DateTimeOffset(2027,1,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),LocalGiftBoxRules.Grant(template,1,yearEnd).Attributes.ExpiresAt!.Value);
        return Task.CompletedTask;
    }
}

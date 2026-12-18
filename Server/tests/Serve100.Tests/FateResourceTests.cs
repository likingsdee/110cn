using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class FateResourceTests
{
    private const string Grid="""
        [grid preset info]
        0 2 1 2 1 1 2 2 0
        [/grid preset info]
        [node preset]
        [node]
        [id]
        0
        [type]
        1
        [/node]
        [node]
        [id]
        1
        [hide]
        [type]
        7
        [fixed phase spawn]
        0 1 57 1 1 57 2 1 57 3 1 57 4 1 57
        [/fixed phase spawn]
        [/node]
        [node]
        [id]
        2
        [type]
        3
        [/node]
        [/node preset]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in FateLoginTests.Cases())yield return test;
        yield return ("Fate resources: absent root disables optional module; malformed present root fails closed",Presence);
        yield return ("Fate resources: native graph edges hidden fixed waves and preset ordinals are frozen",Layouts);
        yield return ("Fate resources: incomplete duplicate and invalid graph definitions are rejected",InvalidLayouts);
        yield return ("Fate resources: seven rank capacities costs and quoted descriptions retain row boundaries",Ranks);
        yield return ("Fate resources: source35/65 and explicit local sin progression have bounded deterministic selection",Selection);
        yield return ("Fate resources: valid source expiration dates are retained; malformed calendars are rejected",ExpirationDates);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual readonly Fate PVF startup freezes event4171 and all dependent resource identities",ActualResources);
    }
    private static Task Presence()
    {
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>();
        var missing=new LocalFateCatalog(new Dictionary<string,string>(),indices);
        Check.Equal(0,missing.Prepare());Check.Equal(0,missing.Prepare());Check.True(missing.Definition is null);
        Check.True(missing.ResourceProbes.IsEmpty && missing.PreparedMaps.IsEmpty);
        var malformed=new LocalFateCatalog(new Dictionary<string,string>
            {[LocalFateCatalog.Root+"decisionsuntodestiny.evt"]="[dungeon index]\nnot-an-id\n[/dungeon index]\n"},indices);
        Check.True(malformed.Definition is null && malformed.ResourceProbes.IsEmpty && malformed.PreparedMaps.IsEmpty);
        Check.Throws<FileNotFoundException>(()=>malformed.Prepare());Check.Throws<FileNotFoundException>(()=>malformed.Prepare());
        // Present, empty files are not treated as an archived/disabled event.
        var empty=new LocalFateCatalog(new Dictionary<string,string>
            {[LocalFateCatalog.Root+"decisionsuntodestiny.evt"]="",[LocalFateCatalog.Root+"decisionsuntodestiny2.evt"]=""},indices);
        Check.Throws<InvalidDataException>(()=>empty.Prepare());
        var orphan=new LocalFateCatalog(new Dictionary<string,string>
            {[LocalFateCatalog.Root+"decisionsuntodestiny2.evt"]="present"},indices);
        Check.Throws<InvalidDataException>(()=>orphan.Prepare());
        return Task.CompletedTask;
    }
    private static Task Layouts()
    {
        string two=Grid+"\n"+Grid[(Grid.IndexOf("[node preset]",StringComparison.Ordinal))..].Replace("[type]\n7","[type]\n5",StringComparison.Ordinal);
        var rows=LocalFateCatalog.ParseLayouts(0,two);Check.Equal(2,rows.Length);
        Check.Equal(0,rows[0].Grid);Check.Equal(0,rows[0].Preset);Check.Equal(1,rows[1].Preset);
        Check.Equal(3,rows[0].Nodes.Count);Check.True(rows[0].Nodes[0].Next.SequenceEqual(new[]{1,2}));
        Check.True(rows[0].Nodes[1].Hidden);Check.Equal(7,rows[0].Nodes[1].Type);
        Check.Equal(5,rows[0].Nodes[1].FixedWaves.Length);Check.True(rows[0].Nodes[1].FixedWaves.All(waves=>waves.SequenceEqual(new[]{57})));
        Check.Equal(5,rows[1].Nodes[1].Type);Check.True(rows[0].Nodes[2].Next.IsEmpty);
        return Task.CompletedTask;
    }
    private static Task InvalidLayouts()
    {
        foreach(string text in new[]{"",Grid+Grid,Grid.Replace("0 2 1 2 1 1 2 2 0","0 2 1 9 1 1 2 2 0",StringComparison.Ordinal),
            Grid.Replace("0 2 1 2 1 1 2 2 0","0 2 1 1 1 1 2 2 0",StringComparison.Ordinal),
            Grid.Replace("[id]\n1","[id]\n0",StringComparison.Ordinal),Grid.Replace("[type]\n7","[type]\n99",StringComparison.Ordinal),
            Grid.Replace("4 1 57","4 2 57",StringComparison.Ordinal),Grid.Replace("4 1 57","3 1 57",StringComparison.Ordinal),
            Grid.Replace("[id]\n2\n[type]\n3","[id]\n8\n[type]\n3",StringComparison.Ordinal),
            Grid.Replace("[fixed phase spawn]\n0 1 57","[fixed phase spawn]\n0 1 58",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ParseLayouts(0,text));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ParseLayouts(5,Grid));
        return Task.CompletedTask;
    }
    private static Task Ranks()
    {
        string Row(int index,bool sin)=>$"`key{index}` {index} `name` `short` `description with [brackets] and 123\\ntext` {(index==3?1:5)} {2000+index*1000} "+(sin?"0 -10 1":"3 1");
        string bless=string.Join('\n',Enumerable.Range(0,7).Select(index=>Row(index,false)));
        string sins=string.Join('\n',Enumerable.Range(0,7).Select(index=>Row(index,true)));
        var rows=LocalFateCatalog.ParseRanks(bless,false);Check.Equal(7,rows.Length);Check.Equal(new LocalFateRankRule(1,5000),rows[3]);
        Check.Equal(new LocalFateRankRule(5,8000),LocalFateCatalog.ParseRanks(sins,true)[6]);
        foreach(string text in new[]{"",bless+" 1",bless.Replace("`key3` 3","`key3` 2",StringComparison.Ordinal),
            bless.Replace("1 5000","0 5000",StringComparison.Ordinal),bless.Replace("1 5000","1 -1",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ParseRanks(text,false));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ParseRanks(bless,true));
        return Task.CompletedTask;
    }
    private static Task ExpirationDates()
    {
        foreach(string value in new[]{"2021-11-11 06:00:00","2030-11-11 06:00:00","2024-02-29 23:59:59"})
            Check.Equal(value,LocalFateCatalog.ParseActivityExpiration(value));
        foreach(string value in new[]{"","2030-02-29 06:00:00","2030-13-11 06:00:00","2030-11-11 24:00:00","2030-11-11","2030-11-11 06:00:00 extra"})
            Check.Throws<InvalidDataException>(()=>LocalFateCatalog.ParseActivityExpiration(value));
        return Task.CompletedTask;
    }
    private static Task Selection()
    {
        int[] effects=Enumerable.Range(400311032,24).ToArray();int calls=0;
        int Draw(int roll,int candidate,int sin)
        {calls=0;return LocalFateCatalog.SelectEffect(sin,77000,35,65,effects,bound=>
            {calls++;Check.Equal(calls==1?7700000:24,bound);return calls==1?roll:candidate;});}
        Check.Equal(400311055,Draw(2694999,23,0));Check.Equal(2,calls);
        Check.Equal(0,Draw(2695000,0,0));Check.Equal(1,calls);
        Check.Equal(400311032,Draw(7699999,0,77000));Check.Equal(2,calls);
        Check.Equal(0,Draw(2695000,0,-1));Check.Equal(400311032,Draw(7699999,0,int.MaxValue));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.SelectEffect(0,77000,35,65,effects,_=>-1));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.SelectEffect(0,77000,35,65,effects,bound=>bound));
        Check.Throws<InvalidDataException>(()=>LocalFateCatalog.SelectEffect(0,77000,35,65,effects,bound=>bound==24?24:0));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        return ActualResources(provider);
    }
    internal static Task ActualResources(PvfResourceProvider provider)
    {
        var catalog=new LocalFateCatalog(provider);Check.Equal(1,catalog.Prepare());
        var definition=catalog.Definition!;Check.Equal((uint)4171,definition.EventId);Check.Equal((uint)400001963,definition.DungeonId);
        Check.Equal((byte)100,definition.MinimumLevel);Check.Equal(0,definition.DefaultGrid);Check.Equal(24,definition.Collection.Length);
        Check.Equal(7,definition.Blessings.Length);Check.Equal(7,definition.Sins.Length);Check.Equal(5,definition.Rewards.Length);
        Check.Equal(130000,definition.PointLimit);Check.Equal(77000,definition.SinPointLimit);Check.Equal(1149,definition.InstanceBuff);
        Check.Equal(new LocalTownPoint(135,0,454,207,5),definition.Town.Camp);Check.Equal(new LocalTownPoint(38,1,450,234,5),definition.Town.Seria);
        Check.Equal((uint)400001285,definition.Town.EntryNpc);Check.Equal((uint)400001286,definition.Town.CampNpc);Check.Equal(261,definition.Town.Gate);
        Check.Equal(19,catalog.PreparedMaps.Count);Check.Equal(18,definition.LoadingDungeon.Start.MapAliases.Count);
        Check.True(definition.LoadingDungeon.Start.Monsters.Select(actor=>actor.Code).Order().SequenceEqual(new uint[]{407003951,500000186}));
        Check.True(definition.LoadingDungeon.Start.PassiveObjectCodes.SequenceEqual(new uint[]{490020148}));
        Check.Equal(30,definition.NodeMaps.Count);Check.True(Enumerable.Range(0,5).All(phase=>definition.NodeMaps[(phase,5)]==400005357));
        Check.True(definition.ShopNodeTypes.SetEquals(new[]{5}));Check.Equal(35,definition.DropWeight);Check.Equal(65,definition.NoDropWeight);
        Check.True(definition.ShopProducts.SetEquals(Enumerable.Range(490023189,24)));
        Check.Equal(802,definition.ShopPrices.Keys.Count(key=>key.Kind==1));
        Check.Equal(786,definition.ShopPrices.Keys.Count(key=>key.Kind==2));
        foreach(int skill in new[]{91,113,94})Check.Equal(100,definition.ShopPrices[(11,1,skill)]);
        foreach(int equipment in new[]{400310637,400310632,400050211})Check.Equal(300,definition.ShopPrices[(11,2,equipment)]);
        Check.True(!definition.ShopPrices.ContainsKey((11,1,400310637)) && !definition.ShopPrices.ContainsKey((11,2,91)));
        var selector=definition.SelectCollectionEffect!;
        Check.True(selector.Target is not null && selector.Target.GetType().GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic)
            .All(field=>field.FieldType!=typeof(PvfResourceProvider) && field.FieldType.Name!="Source"));
        Check.Equal((ushort)1800,definition.CarrierResetX);Check.Equal((ushort)808,definition.CarrierResetY);
        Check.Equal(57,definition.GoldenWave);Check.Equal(600,definition.GoldenPoints);Check.Equal((uint)407003954,definition.GoldenMonsterId);
        Check.True(definition.ArchivedEventReactivated && definition.OpeningPolicy=="ArchivedEventReactivated");
        Check.Equal(30,definition.SourceExpirationDates.Count);
        Check.True(definition.StageBoxes.Keys.Order().SequenceEqual(Enumerable.Range(490023499,5).Select(id=>(uint)id)));
        Check.True(definition.StageBoxes.OrderBy(pair=>pair.Key).Select(pair=>pair.Value.RewardCount).SequenceEqual(new uint[]{10,10,15,10,5}));
        Check.True(definition.StageBoxes.Values.All(box=>box.Reward.TemplateId==490023498 && box.Reward.AccountCommonInventory
            && box.Reward.StackLimit==int.MaxValue && box.HideBoosterInfo==1 && LocalItemRules.ValidTemplate(box.Reward)));
        var stackables=provider.ReadIndex("stackable",1024*1024).Entries;
        foreach(var pair in definition.SourceExpirationDates)
        {
            string sourceItem=provider.ReadText(stackables[checked((int)pair.Key)],1024*1024);
            var sourceDate=System.Text.RegularExpressions.Regex.Match(sourceItem,@"\[expiration date\]\s*`([^`]+)`");
            Check.True(sourceDate.Success);Check.Equal(sourceDate.Groups[1].Value,pair.Value);
        }
        Check.True(definition.Collection.All(item=>item.Template.FateCollection && item.Template.StackLimit==1 && item.Slot<24 && LocalItemRules.ValidTemplate(item.Template)));
        Check.True(definition.Rewards.All(reward=>!reward.Template.FateCollection && reward.Count==1 && LocalItemRules.ValidTemplate(reward.Template)));
        Check.True(definition.Collection.Select(item=>item.Template.TemplateId).Order().SequenceEqual(Enumerable.Range(490023189,24).Select(id=>(uint)id)));
        Check.True(definition.Collection.Select(item=>item.EffectId).Order().SequenceEqual(Enumerable.Range(400311032,24)));
        var probes=catalog.ResourceProbes;Check.True(probes.Length>80 && probes.Any(probe=>probe.Path.EndsWith("decisionsuntodestinyability.co",StringComparison.Ordinal) && probe.Bytes>1024*1024));
        // The generic text decoder omits Type9 high/low words. The mainline
        // native reader preserves all150 rows, including the level100 range.
        var sourceExperience=provider.ReadExperienceThresholds(1024*1024);
        var sourceSp=LocalProgressionCatalog.ParseSkillPoints(provider.ReadText("etc/sptable.etc",1024*1024));
        File.WriteAllText(Path.Combine(Program.Work,"actual-fate-progression-source.json"),JsonSerializer.Serialize(new
            {ExperienceLength=sourceExperience.Length,ExperienceHead=sourceExperience.Take(4),ExperienceTail=sourceExperience.TakeLast(4),
                HasThreshold99=sourceExperience.Length>=99,HasThreshold100=sourceExperience.Length>=100,
                Threshold99=sourceExperience.Length>=99?sourceExperience[98]:(long?)null,Threshold100=sourceExperience.Length>=100?sourceExperience[99]:(long?)null,
                SpRows=sourceSp.Count,HasAll100Sp=Enumerable.Range(1,100).All(level=>sourceSp.ContainsKey((byte)level)),Sp100=sourceSp.GetValueOrDefault((byte)100)},new JsonSerializerOptions{WriteIndented=true}));
        Check.Equal(150,sourceExperience.Length);Check.Equal(5317313722L,sourceExperience[98]);
        Check.True(Enumerable.Range(1,100).All(level=>sourceSp.ContainsKey((byte)level)));
        var introductions=new LocalQuestCatalog(provider);Check.Equal(2,introductions.Prepare([8884,8885]));
        var firstIntroduction=introductions.Get(8884)!;var secondIntroduction=introductions.Get(8885)!;
        foreach(var quest in new[]{firstIntroduction,secondIntroduction})
        {
            Check.True(quest.FateIntroduction && quest.UnsupportedReason is null);
            Check.Equal((uint)100,quest.GoldAward);Check.Equal((uint)0,introductions.ExperienceReward(quest,100));
        }
        Check.True(secondIntroduction.Required.Length==1 && secondIntroduction.Required[0].SequenceEqual(new ushort[]{8884}));
        // Repeated snapshot reads and Prepare calls reuse the frozen startup result.
        // No mutable inventory, player database, network or client process participates.
        Check.Equal(1,catalog.Prepare());Check.True(ReferenceEquals(definition,catalog.Definition));Check.Equal(probes,catalog.ResourceProbes);
        File.WriteAllText(Path.Combine(Program.Work,"actual-fate-resource.json"),JsonSerializer.Serialize(new
        {Mode="ActualReadonlyFateResources",Program.Build,definition.ResourceHash,definition.EventId,definition.DungeonId,definition.MinimumLevel,
            definition.DefaultGrid,Layouts=definition.Layouts.Count,Maps=catalog.PreparedMaps.Count,definition.Town,
            Collection=definition.Collection.Select(item=>new{item.EffectId,item.Slot,item.Template.TemplateId}),
            Rewards=definition.Rewards.Select(reward=>new{reward.Template.TemplateId,reward.Count}),definition.BossPositions,
            definition.OpeningPolicy,definition.SourceExpirationDates,ResourceProbes=probes,
            Progression=new{ExperienceLength=sourceExperience.Length,HasThreshold100=sourceExperience.Length>=100,SpRows=sourceSp.Count,Sp100=sourceSp[(byte)100]},
            Introductions=new[]{firstIntroduction,secondIntroduction}.Select(quest=>new
                {quest.Id,quest.Hash,quest.FateIntroduction,quest.GoldAward,quest.Required,ExperienceAward=introductions.ExperienceReward(quest,100)}),
            StageBoxes=definition.StageBoxes.Values.Select(box=>new{Source=box.Source.TemplateId,Reward=box.Reward.TemplateId,box.RewardCount,
                box.Reward.AccountCommonInventory,box.Reward.StackLimit,box.HideBoosterInfo}),
            ClientUI="NOT_OBSERVED",BoosterUse="CODE_IMPLEMENTED_UI_NOT_OBSERVED"},new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}

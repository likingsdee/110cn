using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using System.Security.Cryptography;

namespace Serve100.Tests;

internal static class RaidBiddingSourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid bidding consumes complete source timings and exact HARD count weights",Configuration);
        yield return("Raid bidding minimum and cumulative draw boundaries preserve every positive source outcome",Draw);
        yield return("Raid bidding acquires intact remodel lottery jars without drawing their equipment",RemodelJar);
    }
    private static Task Configuration()
    {
        const string config="[bidding item max]\n5\n[bidding start delay time]\n30\n[bidding break time]\n15\n[bidding time]\n15\n[bidding mail prev day]\n15\n[bidding start min price]\n100\n[bidding add gold percent]\n1.05\n[bidding gold default]\n10000\n";
        var parsed=LocalRaidBiddingSourceCatalog.ParseConfiguration(config);
        Check.Equal(5,parsed.MaximumLots);Check.Equal(30,parsed.StartDelaySeconds);Check.Equal(15,parsed.BreakSeconds);
        Check.Equal(15,parsed.BidSeconds);Check.Equal(15,parsed.MailPreviewDays);Check.Equal(100u,parsed.MinimumStartPrice);
        Check.Equal(1.05m,parsed.RaiseFactor);Check.Equal(10000u,parsed.MinimumRaise);
        const string counts="[BIDDING REWARD COUNT]\n[HARD]\n1\n[RATE LIST]\n1 50000 2 40000 3 10000\n[/RATE LIST]\n[/HARD]\n[HARD]\n3\n[RATE LIST]\n3 50000 4 40000 5 10000\n[/RATE LIST]\n[/HARD]\n[/BIDDING REWARD COUNT]\n";
        var table=LocalRaidBiddingSourceCatalog.ParseCountTable(counts,5);
        Check.Equal(2,table.Count);Check.Equal(50000UL,table[1][0].Weight);Check.Equal(2,table[1][1].Count);
        Check.Equal(5,table[3][2].Count);
        Check.Throws<InvalidDataException>(()=>LocalRaidBiddingSourceCatalog.ParseCountTable(counts.Replace("5 10000","6 10000"),5));
        Check.Throws<InvalidDataException>(()=>LocalRaidBiddingSourceCatalog.ParseCountTable(counts.Replace("3 50000","3 0").Replace("4 40000","4 0").Replace("5 10000","5 0"),5));
        Check.Throws<InvalidDataException>(()=>LocalRaidBiddingSourceCatalog.ParseConfiguration(config+"[bidding time]\n1\n"));
        return Task.CompletedTask;
    }
    private static Task Draw()
    {
        var prizeA=new LocalRaidBiddingPrize(11,1,100,Template(11),"A");
        var prizeB=new LocalRaidBiddingPrize(22,2,900,Template(22),"B");
        var source=new LocalRaidBiddingSource(7,1,"source","rules",new(5,30,15,15,15,100,1.05m,10000),
            ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingCountWeight>>.Empty.Add(1,[new(1,2),new(2,3)]),
            ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingRoot>>.Empty.Add(1,[new(100,2,[new(1,prizeA),new(3,prizeB)])]));
        foreach(var (countDraw,expectedCount) in new[]{(0UL,1),(1UL,1),(2UL,2),(4UL,2)})
        {
            var values=new Queue<ulong>(new[]{countDraw}.Concat(Enumerable.Repeat(0UL,expectedCount*2)));
            var result=LocalRaidBiddingRules.Draw(source,1,max=>{ulong x=values.Dequeue();Check.True(x<max);return x;});
            Check.Equal(expectedCount,result.Length);Check.True(result.All(p=>p.TemplateId==11));Check.Equal(0,values.Count);
        }
        foreach(var (draw,expected) in new[]{(0UL,11u),(1UL,22u),(3UL,22u)})
        {
            var values=new Queue<ulong>([0,0,draw]);var result=LocalRaidBiddingRules.Draw(source,1,max=>values.Dequeue());
            Check.Equal(expected,result.Single().TemplateId);Check.Equal(expected==22?2u:1u,result[0].Count);
        }
        // A guide/ordinary source without a matching declaration creates no free substitute lots.
        Check.Equal(0,LocalRaidBiddingRules.Draw(source,0,_=>throw new Exception("No draw should occur")).Length);
        Check.Throws<InvalidDataException>(()=>LocalRaidBiddingRules.Draw(source,1,max=>max));
        Check.Equal(100u,LocalRaidBiddingRules.MinimumBid(source.Configuration,100,0));
        Check.Equal(10100u,LocalRaidBiddingRules.MinimumBid(source.Configuration,100,100));
        Check.Equal(210000u,LocalRaidBiddingRules.MinimumBid(source.Configuration,100,200000));
        Check.Equal(210002u,LocalRaidBiddingRules.MinimumBid(source.Configuration,100,200001));
        return Task.CompletedTask;
    }
    private static Task RemodelJar()
    {
        const string text="[name]\n`Jar`\n[grade]\n1\n[rarity]\n4\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[weight]\n1\n[stackable type]\n`[remodel lottery]` 0\n[int data]\n100090679 1000 1\n[/int data]\n[remodel lottery info]\n1500 0 3000 1 3000 2 1000 3 1000 4 500 5\n[/remodel lottery info]\n[bidding start price]\n3000000\n";
        string hash=new('A',64);
        var template=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490021204,false,text,hash);
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)65,template.FirstBagSlot);
        Check.Equal((ushort)120,template.LastBagSlot);Check.True(template.PvfGiftItem);Check.Equal(490021204u,template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490021204,false,text.Replace("`[remodel lottery]` 0","`[remodel lottery]` 1"),hash));
        return Task.CompletedTask;
    }
    private static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,65535,0,1,ushort.MaxValue,new('A',64))
        {WeaponQualification=LocalWeaponQualification.None};

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Raid bidding actual provider prepares ordinary Ozma source and every intact prize",ActualProvider);
        yield return("Raid bidding actual exported Ozma complete pools preserve all 128 weighted rows and intact prizes",ActualExport);
    }
    private static Task ActualProvider()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var stream=File.OpenRead(config.PvfPath);
        string hash=Convert.ToHexString(SHA256.HashData(stream));
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:hash,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,new(hash,stream.Length));stages.Prepare();
        var catalog=new LocalRaidBiddingSourceCatalog(pvf,stages);Check.Equal(1,catalog.Prepare());
        Check.True(catalog.Get(3,1) is null&&catalog.Get(6,1) is null&&catalog.Get(7,0) is null);
        var source=catalog.Get(7,1)!;Check.True(stages.TryGetOrdinary(7,out var program));
        Check.Equal(program.Source.RuleEntrySha256,source.RuleIdentity);
        Check.True(source.Roots.Keys.Order().SequenceEqual(new[]{1,2,3}));
        Check.Equal(128,source.Roots.Values.SelectMany(rows=>rows).Sum(root=>root.Prizes.Length));
        foreach(var rows in source.Roots.Values)foreach(var root in rows)
        {
            Check.Equal(1000000UL,root.Prizes.Aggregate(0UL,(sum,row)=>checked(sum+row.Weight)));
            Check.True(root.Prizes.All(row=>row.Prize.Count>0&&row.Prize.TemplateId==row.Prize.Template.TemplateId
                &&row.Prize.ResourceHash==row.Prize.Template.ResourceHash));
        }
        return Task.CompletedTask;
    }
    private static Task ActualExport()
    {
        string root=Path.Combine(Program.ExternalFixtures,"raid-auction-resources");
        if(!Directory.Exists(root))throw new DirectoryNotFoundException("Explicit actual auction export is absent");
        var texts=new Dictionary<string,string>();var stackable=new Dictionary<long,string>();
        foreach(string file in Directory.EnumerateFiles(root,"*.item.txt"))
        {
            uint id=uint.Parse(Path.GetFileName(file).Split('.')[0],System.Globalization.CultureInfo.InvariantCulture);
            string path="stackable/"+id+".stk";stackable.Add(id,path);texts.Add(path,File.ReadAllText(file));
        }
        foreach(uint id in new uint[]{490021204,490021645,490023032})
        {
            string path="stackable/"+id+".stk";
            if(texts.ContainsKey(path))continue;
            // A separately exported source is supplied through this explicit evidence directory.
            string file=Directory.EnumerateFiles(Path.Combine(Program.ExternalFixtures,"remodel-lottery"),"*"+id+".stk.txt").Single();
            stackable.Add(id,path);texts.Add(path,File.ReadAllText(file));
        }
        var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {{"stackable",stackable},{"equipment",new Dictionary<long,string>()}});
        var catalog=new LocalRaidBiddingSourceCatalog(resources,new NoStages());
        var config=LocalRaidBiddingSourceCatalog.ParseConfiguration(File.ReadAllText(Path.Combine(root,"ozma-biddingsystem.cos.txt")));
        Check.Equal(1.05m,config.RaiseFactor);
        int rows=0;
        foreach(var (id,expected) in new[]{(490021318u,43),(490021319u,43),(490021320u,42)})
        {
            var pool=catalog.ReadRoot(id,10000,config);Check.Equal(expected,pool.Prizes.Length);rows+=pool.Prizes.Length;
            Check.True(pool.Prizes.All(row=>row.Weight>0&&row.Prize.Template.Kind==LocalItemKind.Stackable
                &&row.Prize.TemplateId==row.Prize.Template.TemplateId&&row.Prize.Count>0&&row.Prize.StartPrice>=100));
            ulong at=0;
            var source=new LocalRaidBiddingSource(7,1,"actual","actual",config,
                ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingCountWeight>>.Empty.Add(1,[new(1,1)]),
                ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingRoot>>.Empty.Add(1,[pool]));
            foreach(var row in pool.Prizes)
            {
                foreach(ulong boundary in new[]{at,checked(at+row.Weight-1)})
                {
                    var draws=new Queue<ulong>([0,0,boundary]);var prize=LocalRaidBiddingRules.Draw(source,1,_=>draws.Dequeue()).Single();
                    Check.Equal(row.Prize.TemplateId,prize.TemplateId);Check.Equal(row.Prize.Count,prize.Count);
                    Check.Equal(row.Prize.StartPrice,prize.StartPrice);Check.Equal(0,draws.Count);
                }
                at=checked(at+row.Weight);
            }
            Check.Equal(1000000UL,at);
            Check.True(pool.Prizes.Any(row=>row.Prize.TemplateId==490021204));
            Check.True(pool.Prizes.Any(row=>row.Prize.TemplateId==490021645));
        }
        Check.Equal(128,rows);return Task.CompletedTask;
    }
    private sealed class NoStages:ILocalRaidStageCatalog
    {public bool TryGetOrdinary(byte type,out StageProgram program){program=null!;return false;}}
}

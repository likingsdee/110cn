using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static class Level100ResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 PVF experience high/low words preserve signed-low bits and reject incomplete pairs",NativeExperience);
        yield return("Level100 progression tables require complete EXP SP and TP through the supported cap",CompleteTables);
        yield return("Level100 fractional character growth continues through levels91 to100 without cumulative rounding",Growth);
        yield return("Level100 honor costs require complete ordered positive native rows and preserve UInt64",HonorCosts);
    }
    private static Task HonorCosts()
    {
        string valid="[honor expert exp table]\n"+string.Join(' ',Enumerable.Range(1,305).Select(n=>$"{n} `{(n==305?150644626479UL:(ulong)n*1000000)}`"))+"\n[/honor expert exp table]";
        var policy=LocalProgressionCatalog.ParseExperiencePresentation(5317313722UL,valid);
        Check.Equal(305,policy.MasteryCosts.Length);Check.Equal(150644626479UL,policy.MasteryCosts[^1]);
        foreach(string invalid in new[]{valid.Replace("1 `1000000`","1 `0`"),valid.Replace("1 `1000000`","1 `-1`"),
            valid.Replace("305 `150644626479`",""),valid.Replace("2 `2000000`","1 `2000000`"),
            valid.Replace("305 `150644626479`","305 `9223372036854775808`")})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseExperiencePresentation(5317313722UL,invalid));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Level100 actual PVF thresholds all job growth SP TP and level100 reward resources remain complete",()=>
        {
            using var configuration=EffectiveConfiguration.Load(Program.Root);
            using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
            ActualResources(resources);
            return Task.CompletedTask;
        });
    }

    private static Task NativeExperience()
    {
        // Independent numeric vector: Type0 row90; Type9 high/low words for
        // rows91,96,97,99,100; finally high1/lowFFFFFFFF exercises unsigned low bits.
        byte[] raw=Convert.FromHexString("0070BF7A78090000000009A4E0068A0900000000093CC673F50901000000095BB2410D090100000009BAC4EF3C090100000009FBEACF54090100000009FFFFFFFF");
        long[] expected=[2021310320,2315706532,4118005308,4517376603,5317313722,5717879547,8589934591];
        Check.True(expected.SequenceEqual(PvfArchive.DecodeExperienceThresholds(raw)));
        // Generic script text retains its existing contract. The dedicated
        // reader owns Type9 pairing and never consumes a following declaration.
        Check.Equal("2021310320 ",PvfArchive.DecodeScript(raw,_=>throw new InvalidOperationException()));
        Check.Equal("\n[marker]\n",PvfArchive.DecodeScript(Convert.FromHexString("090100000009FFFFFFFF0300000000"),_=>"[marker]"));
        foreach(byte[] invalid in new byte[][]
        {
            [],[0,1,0,0],Convert.FromHexString("00FFFFFFFF"),Convert.FromHexString("0901000000"),
            Convert.FromHexString("090100000000FFFFFFFF"),Convert.FromHexString("090100000006FFFFFFFF"),
            Convert.FromHexString("09000000800900000000"),Convert.FromHexString("090100000009FFFFFFFF0901000000"),
            Convert.FromHexString("0200000000"),Convert.FromHexString("0300000000")
        })Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeExperienceThresholds(invalid));
        return Task.CompletedTask;
    }

    private static string Thresholds(int levels=100)=>string.Join(' ',Enumerable.Range(1,levels).Select(level=>(long)level*100000000));
    private static string Points(int? missingSp=null,int? missingTp=null)
        =>"[sp table]\n"+string.Join('\n',Enumerable.Range(1,100).Where(level=>level!=missingSp).Select(level=>$"{level} {(level>=91?270:level*2)}"))
            +"\n[/sp table]\n[tp table]\n"+string.Join('\n',Enumerable.Range(50,51).Where(level=>level!=missingTp).Select(level=>$"{level} 1"))+"\n[/tp table]";

    private static Task CompleteTables()
    {
        Check.Equal((byte)100,LocalProgressionRules.MaximumLevel);
        var thresholds=LocalProgressionCatalog.ParseThresholds(Thresholds());
        Check.Equal(100,thresholds.Length);Check.Equal(9900000000L,thresholds[98]);Check.Equal(10000000000L,thresholds[99]);
        Check.Equal(100,LocalProgressionCatalog.ParseThresholds(Thresholds(150)).Length);
        foreach(string invalid in new[]{"",Thresholds(99),Thresholds()+" 9999999999",Thresholds()+" -1",Thresholds()+" 1.5",Thresholds()+" unknown"})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseThresholds(invalid));
        var points=LocalProgressionCatalog.ParsePointTables(Points());
        Check.Equal((ushort)180,points.Sp[90]);Check.Equal((ushort)270,points.Sp[91]);Check.Equal((ushort)270,points.Sp[100]);
        Check.True(!points.Tp.ContainsKey(49));Check.Equal((ushort)1,points.Tp[50]);Check.Equal((ushort)1,points.Tp[100]);
        foreach(string invalid in new[]{Points(missingSp:91),Points(missingTp:100),
            Points().Replace("91 270","91 270\n91 270",StringComparison.Ordinal),
            Points().Replace("100 1\n[/tp table]","100\n[/tp table]",StringComparison.Ordinal),
            Points().Replace("100 1\n[/tp table]","100 65536\n[/tp table]",StringComparison.Ordinal),
            Points().Replace("[tp table]","[unknown table]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParsePointTables(invalid));
        return Task.CompletedTask;
    }

    private const string SyntheticGrowth="""
        [initial value]
        [HP MAX] 100
        [MP MAX] 50
        [physical attack] 10
        [physical defense] 12
        [magical attack] 11
        [magical defense] 13
        [growtype 1]
        [HP MAX] 5
        [MP MAX] 3
        [physical attack] 0.25
        [physical defense] 0.4
        [magical attack] 0.3
        [magical defense] 0.2
        """;
    private static Task Growth()
    {
        var table=LocalGrowthTable.Parse(SyntheticGrowth);
        for(byte level=91;level<=100;level++)
        {
            var growth=table.Compute(level,0);
            Check.Equal(checked((long)((100+(level-1)*5)*10)),growth["hp_max"]);
            Check.Equal(checked((long)((50+(level-1)*3)*10)),growth["mp_max"]);
            Check.Equal(checked((long)decimal.Truncate((10+(level-1)*0.25m)*10)),growth["strength"]);
        }
        Check.Equal(347L,table.Compute(100,0)["strength"]);
        Check.Throws<InvalidDataException>(()=>table.Compute(100,1));
        return Task.CompletedTask;
    }

    // The Full resource owner calls this with its already-open provider. This
    // adds no archive load, player database, server process or client UI run.
    public static void ActualResources(PvfResourceProvider resources)
    {
        var expProbe=resources.Probe("character/exptable.tbl");
        Check.Equal(1050,expProbe.Bytes);Check.Equal("4890A0A848A6E086F3F241548E57DBDE83BD1F7DDF51486533C440FB7F2C82B7",expProbe.Sha256);
        Check.Equal("BDC3E4807EAB25CA3FA99887EF7C59A406890B9B141DF80373E8F071EA919EDC",resources.Probe("etc/sptable.etc").Sha256);
        Check.Throws<InvalidDataException>(()=>resources.ReadExperienceThresholds(1049));
        var rawRows=resources.ReadExperienceThresholds(1050);Check.Equal(150,rawRows.Length);Check.Equal(26253846207L,rawRows[149]);
        byte[] jobs=Enumerable.Range(0,16).Select(job=>(byte)job).ToArray();
        var catalog=new LocalProgressionCatalog(resources);
        Check.Throws<InvalidOperationException>(()=>catalog.ThresholdForNext(99));
        Check.Throws<InvalidOperationException>(()=>catalog.TraitPointsAtLevel(49));
        Check.Equal(16,catalog.Prepare(jobs));Check.Equal(16,catalog.Prepare(jobs));
        // The native level100 EXP setter clamps to the level99 threshold. Sending
        // an uncapped total again on room load would display its excess again.
        var cappedStats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
        var capped=LocalProgressionRules.AddExperience(0,100,cappedStats,
            LocalProgressionState.Empty with {Experience=5319353722UL},0,catalog);
        var cappedCharacter=new LocalCharacter(1,0,"EXPTEST",0,100,0,0,cappedStats,38,1,450,234,5,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=capped.Progression}};
        Check.Equal(5317313722UL,LocalEntryModule.View(cappedCharacter).Experience);
        Check.Equal(5319353722UL,capped.Progression.Experience);
        Check.Equal(new LocalExperiencePresentation(5317313722UL,2,0),capped.Progression.Present(100));
        Check.Equal(305,catalog.ExperiencePresentation!.MasteryCosts.Length);
        Check.Equal(150644626479UL,catalog.ExperiencePresentation.MasteryCosts[^1]);
        long[] expected=[2021310320,2315706532,2615990668,2922280486,3320457250,3719032191,4118005308,4517376603,4917146074,5317313722,5717879547];
        for(byte level=90;level<=100;level++)Check.Equal(expected[level-90],catalog.ThresholdForNext(level));
        Check.Equal(long.MaxValue,catalog.ThresholdForNext(101));
        for(byte level=91;level<=100;level++)
        {Check.Equal((ushort)270,catalog.SkillPointsAtLevel(level));Check.Equal((ushort)1,catalog.TraitPointsAtLevel(level));}
        Check.Equal((ushort)0,catalog.TraitPointsAtLevel(49));Check.Equal((ushort)1,catalog.TraitPointsAtLevel(50));
        Check.Equal(14670,Enumerable.Range(1,100).Sum(level=>catalog.SkillPointsAtLevel((byte)level)));
        Check.Equal(51,Enumerable.Range(1,100).Sum(level=>catalog.TraitPointsAtLevel((byte)level)));
        var characterIndex=resources.ReadIndex("character",1024*1024);
        var saved=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("independent_saved",123));
        foreach(byte job in jobs)
        {
            string text=resources.ReadText(characterIndex.Entries[job],1024*1024);
            string initial=Regex.Match(text,@"(?is)\[initial value\](.*?)(?=\[growtype\s+\d+\])").Groups[1].Value;
            string increment=Regex.Match(text,@"(?is)\[growtype 1\](.*?)(?=\[(?:growtype\s+\d+|awakening\s+[1-3])\]|$)").Groups[1].Value;
            for(byte level=91;level<=100;level++)
            {
                var stats=catalog.Growth(job,level,0,saved);Check.Equal(123L,stats.Get("independent_saved"));
                foreach(var field in new (string Tag,string Key,long Bonus)[]
                {("HP MAX","hp_max",9800),("MP MAX","mp_max",10500),("physical attack","strength",0),
                    ("physical defense","vitality",0),("magical attack","intelligence",0),("magical defense","spirit",0)})
                {
                    decimal begin=Number(initial,field.Tag),delta=Number(increment,field.Tag);
                    long expectedStat=checked((long)decimal.Truncate((begin+(level-1)*delta)*10)+field.Bonus);
                    Check.Equal(expectedStat,stats.Get(field.Key));
                }
            }
            var table=LocalGrowthTable.Parse(text);
            foreach(Match branch in Regex.Matches(text,@"\[growtype (\d+)\]",RegexOptions.IgnoreCase))
            for(int stage=0;stage<=3;stage++)
                _=table.Compute(100,checked((byte)(stage*16+int.Parse(branch.Groups[1].Value,CultureInfo.InvariantCulture)-1)));
        }
        ActualLevel100Rewards(resources);
    }

    private static void ActualLevel100Rewards(PvfResourceProvider resources)
    {
        ActualCardGold100(resources);
        ActualQuestExperience100(resources);
        ActualGoldCarry100(resources);
    }

    private static void ActualCardGold100(PvfResourceProvider resources)
    {
        const string commonHash="DD7A6F1AE456C832A0F0E391AB1FB0242AC513A0AD80559BAE49EC509839A5D4";
        const string clearHash="84F3144187DE2323CCD2CB64A5BA5FB8396E2645F7160B7AA9EE33804EFD169E";
        const string ruleHash="0F21F1CE5C82D12D039D12C9D75092FF77F47DB1985D70D05F6FE084081E4276";
        string common=resources.ReadText("etc/itemdropinfo_common.etc",1024*1024);
        string clear=resources.ReadText("etc/itemdropinfo_clearreward.etc",1024*1024);
        Check.Equal(commonHash,resources.Probe("etc/itemdropinfo_common.etc").Sha256);
        Check.Equal(clearHash,resources.Probe("etc/itemdropinfo_clearreward.etc").Sha256);
        var source=SourceSection(common,"gold drop ref table");string[] rows=SourceTokens(source);
        Check.Equal(0,rows.Length%3);
        int at=Enumerable.Range(0,rows.Length/3).Select(index=>index*3).Single(index=>rows[index]=="100");
        uint amount=uint.Parse(rows[at+1],CultureInfo.InvariantCulture);int maximum=int.Parse(rows[at+2],CultureInfo.InvariantCulture);
        string[] rates=SourceTokens(SourceSection(clear,"dungeon difficulty gold drop bonusrate"));Check.Equal(5,rates.Length);
        decimal normalRate=decimal.Parse(rates[0],CultureInfo.InvariantCulture);Check.True(amount>0 && normalRate>0 && maximum is >=0 and <=99);
        Check.Equal(1733U,amount);Check.Equal(9,maximum);Check.Equal(1.02m,normalRate);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=commonHash};
        var run=new LocalDungeonState(Guid.Parse("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA"),1,1,LocalDungeonPhase.Ready,2,[3],definition,0)
            {RunId=Guid.Parse("12345678-1234-5678-90ab-1234567890ab"),RewardLevel=100,DungeonCleared=true};
        var catalog=new LocalDungeonCardRewardCatalog(resources);Check.Equal(200,catalog.Prepare());Check.Equal(ruleHash,catalog.Hash);
        // Independent reconstruction binds all 200 gold rows, five difficulty rates, solo rate and rank sources.
        // The v2 61-byte level100/weight10 input hashes to C3E87B46E5312F309248C32F7C826270D72F14C016291B63961C47A73CD97C1B.
        const ulong sample=3472048698525739203UL;
        int variance=checked((int)(sample%(ulong)(maximum*2+1)))-maximum;
        // Independently frozen staged values are base303, half1515, float32 group1545 and solo piece787.
        const uint piece=787;
        uint expected=checked((uint)(piece*(100L+variance)/100L));Check.Equal(747U,expected);
        var plan=catalog.Plan(run,10);Check.Equal(expected,plan.Gold);Check.Equal(ruleHash,plan.ResourceHash);Check.Equal(plan,catalog.Plan(run,10));
        // Rejection controls mutate only decoded text in memory, never the actual archive.
        string missing=WithSourceRows(common,source,rows.Take(at).Concat(rows.Skip(at+3)));
        var incomplete=LocalDungeonCardRewardCatalog.Parse(missing,clear,new string('A',64),new string('B',64));
        Check.Throws<InvalidDataException>(()=>incomplete.Plan(run,10));
    }

    private static void ActualQuestExperience100(PvfResourceProvider resources)
    {
        string text=resources.ReadText("n_quest/questparameter.etc",1024*1024);
        var source=SourceSection(text,"exp reward table");string[] rows=SourceTokens(source);
        Check.True(rows.Length>=202 && rows.Length%2==0,"Actual quest EXP source must contain row zero and the level100 pair");
        long amount=long.Parse(rows[200],CultureInfo.InvariantCulture);Check.True(amount>0);Check.Equal("-1",rows[201]);
        var difficulty=Regex.Match(SourceSection(text,"difficulty").Value,@"(?:^|\s)`10`\s+(-?\d+)(?=\s|$)");
        Check.True(difficulty.Success,"Actual quest EXP difficulty10 source row is absent");
        long rate=long.Parse(difficulty.Groups[1].Value,CultureInfo.InvariantCulture);
        uint expected=checked((uint)decimal.Floor(amount*(1+rate/1000m)));
        var policy=new LocalQuestExperiencePolicy(1,"10",false,true,false);
        var table=LocalQuestExperienceTable.Parse(text);Check.Equal(expected,table.Calculate(policy,100));
        // Exercise the early mainline separately from the ignore-level cap path.
        var mainlineDifficulty=Regex.Match(SourceSection(text,"difficulty").Value,@"(?:^|\s)`1`\s+(-?\d+)(?=\s|$)");
        Check.True(mainlineDifficulty.Success);
        long mainlineBase=long.Parse(rows[26],CultureInfo.InvariantCulture);
        long mainlineRate=long.Parse(mainlineDifficulty.Groups[1].Value,CultureInfo.InvariantCulture);
        uint mainlineExpected=checked((uint)decimal.Floor(mainlineBase*(1+mainlineRate/1000m)));
        Check.Equal(mainlineExpected,table.Calculate(new(13,"1",true,false,false),14));
        // Native100 uses level as the zero-based row index, including at the cap.
        string missing=WithSourceRows(text,source,rows.Take(200));
        Check.Throws<InvalidDataException>(()=>LocalQuestExperienceTable.Parse(missing).Calculate(policy,100));
    }

    private static void ActualGoldCarry100(PvfResourceProvider resources)
    {
        string text=resources.ReadText("etc/goldlimitbylevel.etc",1024*1024);
        var source=SourceSection(text,"gold limit from level");string[] rows=SourceTokens(source);
        Check.Equal(202,rows.Length);Check.Equal("100",rows[200]);
        long expected=long.Parse(rows[201],CultureInfo.InvariantCulture);Check.True(expected>0 && expected<=int.MaxValue);
        var policy=new LocalPlayerMailPolicy(resources,new EmptyTemplates());Check.Equal(0,policy.Prepare([]));
        Check.Equal(expected,policy.GoldCarryLimit(100));Check.Throws<InvalidDataException>(()=>policy.GoldCarryLimit(101));
        string missing=WithSourceRows(text,source,rows.Take(200));
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailPolicy.ParseGold(missing));
    }

    private sealed class EmptyTemplates : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint template)=>null;}
    private static Group SourceSection(string text,string tag)
    {
        // Independent source extraction; expected rows do not use any production catalog parser.
        var match=Regex.Match(text,@"(?ims)^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\r?\n(?<rows>.*?)(?=^[ \t]*\[|\z)");
        Check.True(match.Success,"Actual source section is absent: "+tag);return match.Groups["rows"];
    }
    private static string[] SourceTokens(Group source)=>source.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static string WithSourceRows(string text,Group source,IEnumerable<string> rows)
        =>text[..source.Index]+string.Join(' ',rows)+"\n"+text[(source.Index+source.Length)..];
    private static decimal Number(string block,string tag)
    {
        var match=Regex.Match(block,@"\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
        Check.True(match.Success,"Actual character growth field is absent: "+tag);
        return decimal.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
    }
}

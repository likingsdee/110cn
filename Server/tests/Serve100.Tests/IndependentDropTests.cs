using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class IndependentDropTests
{
    private static readonly LocalItemTemplate Inline=new(100140512,LocalItemKind.Equipment,9,64,14,1,28,100,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
    private static readonly LocalItemTemplate Replacement=Inline with {TemplateId=100140511,ResourceHash=new('B',64)};
    private static readonly LocalItemTemplate External=Inline with {TemplateId=100140510,ResourceHash=new('C',64)};

    private static string Source=>"[independent drop]\n"
        // flag1: the ordinary pool, always hit in this vector.
        +"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n100140512 1\n[/list]\n"
        // flag5: one source with its own base and condition-matched replacement list.
        +"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 5\n[list]\n100140512 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n100140511 1\n[/replace list]\n"
        // flag2: direct external entry, using the 100,000,000 denominator.
        +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
        +"[/independent drop]";

    private static LocalDungeonDefinition Definition(uint id)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(700,100,3)]);
        return new(id,100,0,0,0,room){Rooms=[room],ResourceHash=new('D',64)};
    }

    private static LocalDungeonState Run(LocalDungeonDefinition definition)=>new(
        Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[definition.Id],definition,123)
        {RunId=Guid.Parse("b7de3abe-f426-43e0-acb6-a9070b72ce64"),Room=definition.Start,ActorFirst=402};

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Independent flag5 records select their own base or replacement pool and preserve unrelated records",RecordLocalPools);
        yield return("Independent drops keep flag denominators and replace only the matching flag5 record pool",DenominatorsAndReplacement);
        yield return("Independent drops keep duplicate records as independent samples",DuplicateRows);
        yield return("Independent inline and challenge pools retain zero weights without fallback or probability redistribution",ZeroWeightLists);
        yield return("Independent zero-weight formal sources do not load unavailable item templates",ZeroWeightPreparation);
        yield return("Independent direct creations copy quality and durability while lists retain separate creations",InitialDurability);
        yield return("Independent drops retain zero-count direct rows without producing items",DisabledRowsAreIgnored);
        yield return("Independent direct drops sample solo attempts and cap without difficulty quantity substitution",DirectSoloSampling);
        yield return("Independent direct drops separate monster APC and existing seal ownership",DirectOwnership);
        yield return("Hostile APC independent drops use typed template ownership solo attempts and scoped eligibility",ApcIndependentSampling);
        yield return("Independent drops retain over-denominator thresholds per difficulty without extra draws",OverDenominatorThresholds);
        yield return("Independent drops enforce separate lower upper and difficulty eligibility",IndependentBounds);
        yield return("Independent record-local replacement preserves other sources and applies per-row eligibility",ReplacementEligibility);
        yield return("Independent lists use solo attempts and result cap with difficulty-specific thresholds",SoloListCounts);
        yield return("Independent lists draw each capped success after all trials without rerolling unavailable outcomes",RepeatedListSampling);
        yield return("Independent drops preserve unavailable weighted outcomes without renormalization or reroll",UnavailableWeights);
        yield return("Independent record-local unavailable replacement preserves flag1 without restoring its own base",UnavailableReplacement);
        yield return("Independent drops never turn an unavailable flag2 list into its direct-item fallback",UnavailableExternalList);
        yield return("Independent flag2 expands ordered repeated external references before capped weighted draws",ExternalReferences);
        yield return("Independent flag2 binds external source identity and never rerolls unavailable or zero-weight pools",ExternalSourceIdentity);
        yield return("Independent flag2 rejects missing external sources and malformed bounded references",ExternalMalformed);
        yield return("Independent flag2 native index resolves raw paths and rejects duplicate or escaping references",ExternalNativeIndex);
        yield return("Independent flag2 formal preparation joins indexed files intact templates and frozen source identity",ExternalPreparation);
        yield return("Independent drops retain complete ordinary-source stack qualification and reject special acquisition metadata",IntactAcquisition);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Independent drops actual PVF acquire intact recipes materials consumables and boxes without changing records",ActualAcquisition);}

    private static Task DenominatorsAndReplacement()
    {
        var catalog=LocalIndependentDropCatalog.Parse(Source,[Inline,Replacement,External]);
        Check.True(catalog.HasSupportedEntries(700));
        Check.True(!catalog.HasSupportedEntries(701));
        var normal=Run(Definition(900));
        var ordinary=catalog.Roll(normal,402,normal.Definition!.Start.Monsters[0]);
        Check.Equal(3,ordinary.Length);
        Check.Equal(2,ordinary.Count(row=>row.Template?.TemplateId==Inline.TemplateId));
        Check.True(ordinary.Any(row=>row.Template?.TemplateId==Inline.TemplateId));
        Check.True(ordinary.Any(row=>row.Template?.TemplateId==External.TemplateId));
        var challenge=Run(Definition(901) with {Difficulty=4});
        var hard=catalog.Roll(challenge,402,challenge.Definition!.Start.Monsters[0]);
        Check.Equal(3,hard.Length);
        Check.True(hard.Any(row=>row.Template?.TemplateId==Replacement.TemplateId));
        Check.True(hard.Any(row=>row.Template?.TemplateId==External.TemplateId));
        Check.True(hard.Any(row=>row.Template?.TemplateId==Inline.TemplateId));
        return Task.CompletedTask;
    }

    private static Task DuplicateRows()
    {
        string source="[independent drop]\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"[/independent drop]";
        var catalog=LocalIndependentDropCatalog.Parse(source,[External]);
        var run=Run(Definition(900));
        Check.Equal(2,catalog.Roll(run,402,run.Definition!.Start.Monsters[0]).Length);
        return Task.CompletedTask;
    }

    private static Task DisabledRowsAreIgnored()
    {
        string source="[independent drop]\n"
            // A direct record with zero attempts/cap remains inactive.
            +"0 700 100140510 300000 500000 700000 700000 700000 0 0 0 0 0 0 0 -1 0\n"
            // Active thresholds above the selected scale must not disappear.
            +"0 700 0 4000000 4000000 4000000 4000000 4000000 1 1 1 1 1 0 0 -1 1\n[list]\n100140510 1\n[/list]\n"
            +"0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n"
            +"[/independent drop]";
        var catalog=LocalIndependentDropCatalog.Parse(source,[External]);
        var run=Run(Definition(900));
        Check.Equal(3,catalog.RecordCount);
        Check.Equal(3,catalog.SupportedRecordCount);
        Check.Equal(2,catalog.Roll(run,402,run.Definition!.Start.Monsters[0]).Length);
        return Task.CompletedTask;
    }

    private static LocalItemTemplate Material(uint id)=>LocalPvfGiftItemTemplates.Parse(id,false,
        "[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stack limit]\n100\n[stackable type]\n`[material]` 3\n",new('E',64),monsterTemplateSource:true);

    private static Task DirectSoloSampling()
    {
        var item=Material(6001);
        // Seven solo attempts, irrelevant 2/3/4-player slots and cap three.
        var catalog=LocalIndependentDropCatalog.Parse(Wrap("0 700 6001 500000 500000 500000 500000 500000 7 0 99 65536 3 0 0 -1 0\n"),[item]);
        var counts=new HashSet<uint>();
        for(uint seed=0;seed<128;seed++)
        foreach(byte difficulty in new byte[]{0,4})
        {
            var run=RunAt(100,difficulty) with {Seed=seed};
            uint expected=Math.Min(3U,(uint)Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,1_000_000)<500000));
            var actual=catalog.Roll(run,402,run.Room!.Monsters[0]);counts.Add(expected);
            Check.Equal(expected==0?0:1,actual.Length);
            if(expected!=0){Check.Equal(expected,actual[0].StackCount);Check.Equal(item,actual[0].Template);Check.True(actual[0].PvfDungeonReward);}
            Check.True(actual.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
        }
        // The deterministic seed vector is allowed to miss an empty result;
        // verify the capped range and the non-empty outcomes without making
        // the test depend on one particular policy hash.
        Check.True(counts.All(value=>value<=3)&&counts.Contains(1)&&counts.Contains(2)&&counts.Contains(3));
        foreach(string row in new[]{"0 700 6001 0 0 0 0 0 1 1 1 1 1 0 0 -1 0\n",
            "0 700 6001 1000000 1000000 1000000 1000000 1000000 0 1 1 1 1 0 0 -1 0\n",
            "0 700 6001 1000000 1000000 1000000 1000000 1000000 1 1 1 1 0 0 0 -1 0\n"})
        {
            var inactive=LocalIndependentDropCatalog.Parse(Wrap(row),[item]);var run=RunAt(100,4);
            Check.True(inactive.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
        }
        return Task.CompletedTask;
    }

    private static Task DirectOwnership()
    {
        var item=Material(6001);
        var seal=LocalPvfItemTemplates.Parse(3051,false,"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 10\n[item group name]\n`cloth stuff`\n",new('F',64));
        const string direct="0 700 6001 1000000 1000000 1000000 1000000 1000000 2 2 2 2 2 0 0 -1 0\n";
        string rows=direct+direct.Replace("0 700 6001","1 700 6001",StringComparison.Ordinal)
            +direct.Replace("6001","3051",StringComparison.Ordinal)
            +"1 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n100140510 1\n[/list]\n";
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(rows),[item,seal,External]);
        Check.Equal(4,catalog.RecordCount);Check.Equal(4,catalog.SupportedRecordCount);Check.Equal(2,catalog.MonsterRecordCount);Check.Equal(2,catalog.ApcRecordCount);
        var normal=RunAt(100);var rewards=catalog.Roll(normal,402,normal.Room!.Monsters[0]);
        Check.Equal(1,rewards.Length);Check.Equal(6001U,rewards[0].Template!.TemplateId);Check.Equal(2U,rewards[0].StackCount);
        foreach(var monster in new[]{normal.Room.Monsters[0] with {Dummy=true},normal.Room.Monsters[0] with {BlocksRoom=false},
            normal.Room.Monsters[0] with {HellPhase=3}})
        {
            var room=normal.Room with {Monsters=[monster]};
            Check.True(catalog.Roll(normal with {Room=room},402,monster).IsEmpty);
        }
        Check.True(catalog.Roll(normal with {PartyMemberCount=2},402,normal.Room.Monsters[0]).IsEmpty);
        Check.True(catalog.Roll(normal with {Definition=normal.Definition! with {DisableDrops=true}},402,normal.Room.Monsters[0]).IsEmpty);
        // Record-local replacement leaves flag1 and unrelated direct sources active.
        var mixed=LocalIndependentDropCatalog.Parse(Source.Replace("[/independent drop]",direct+"[/independent drop]",StringComparison.Ordinal),[Inline,Replacement,External,item]);
        var hard=RunAt(100,4);var result=mixed.Roll(hard,402,hard.Room!.Monsters[0]);
        Check.Equal(4,result.Length);Check.Equal(2U,result.Single(r=>r.Template!.TemplateId==6001).StackCount);
        return Task.CompletedTask;
    }

    private static Task OverDenominatorThresholds()
    {
        foreach(byte flag in new byte[]{1,2,5})
        {
            uint denominator=flag==2?100_000_000U:1_000_000U;
            string probabilities=$"0 0 {denominator} {denominator+1} 2147483647";
            string row=$"0 700 {(flag==2?External.TemplateId:0)} {probabilities} 1 1 1 1 1 0 0 -1 {flag}\n";
            if(flag!=2)row+="[list]\n100140512 1\n[/list]\n";
            if(flag==5)row+="[replace list]\n[dungeon condition]\n1 901 1 2\n100140511 1\n[/replace list]\n";
            var templates=flag==2?new[]{External}:flag==5?new[]{Inline,Replacement}:new[]{Inline};
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(row),templates);
            Check.Equal(1,catalog.SupportedRecordCount);Check.True(catalog.HasSupportedEntries(700));
            foreach(byte difficulty in new byte[]{0,1,2,3,4})
            foreach(uint seed in new uint[]{0,1,123,uint.MaxValue})
            {
                var run=Run(Definition(901) with {Difficulty=difficulty}) with {Seed=seed};
                var rewards=catalog.Roll(run,402,run.Room!.Monsters[0]);
                int expected=difficulty>=2?1:0;
                Check.Equal(expected,rewards.Length);
                if(expected==1)
                {
                    Check.Equal(1U,rewards[0].ItemCount);
                    Check.Equal(flag==2?External.TemplateId:flag==5&&difficulty==4?Replacement.TemplateId:Inline.TemplateId,rewards[0].Template!.TemplateId);
                }
            }
        }
        var noFallback=LocalIndependentDropCatalog.Parse(Wrap(InlineRow("100140512 1")+
            "0 700 0 4000000 4000000 4000000 4000000 4000000 1 1 1 1 1 0 0 -1 5\n[list]\n999 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n998 1\n[/replace list]\n"),[Inline]);
        var challenge=Run(Definition(901) with {Difficulty=4});
        Check.Equal(Inline.TemplateId,noFallback.Roll(challenge,402,challenge.Room!.Monsters[0]).Single().Template!.TemplateId);
        return Task.CompletedTask;
    }

    private static string Wrap(string rows)=>"[independent drop]\n"+rows+"[/independent drop]";
    private static string InlineRow(string pool)=>"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n"+pool+"\n[/list]\n";
    private static LocalDungeonState RunAt(byte level,byte difficulty=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(700,level,3)]);
        return Run(Definition(901) with {Start=room,Rooms=[room],Difficulty=difficulty});
    }
    private static Task IndependentBounds()
    {
        foreach(var (minimum,maximum,difficulty) in new (int,int,int)[]{(0,99,-1),(100,0,-1),(99,100,-1),(0,0,2)})
        {
            string source=InlineRow("100140512 1").Replace("0 0 -1 1\n",$"{minimum} {maximum} {difficulty} 1\n",StringComparison.Ordinal);
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(source),[Inline]);
            foreach(byte level in new byte[]{98,99,100,101})foreach(byte mode in new byte[]{0,2,4})
            {
                var run=RunAt(level,mode);
                bool eligible=(minimum==0||level>=minimum)&&(maximum==0||level<=maximum)&&(difficulty<0||mode==difficulty);
                Check.Equal(eligible?1:0,catalog.Roll(run,402,run.Room!.Monsters[0]).Length);
            }
        }
        return Task.CompletedTask;
    }
    private static Task ReplacementEligibility()
    {
        string replacement="0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 99 -1 5\n[list]\n100140512 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n100140511 1\n[/replace list]\n";
        foreach(var (row,level,expected) in new (string,byte,uint)[]{
            (replacement,99,Replacement.TemplateId),(replacement,100,Inline.TemplateId),
            (replacement.Replace("0 99 -1 5","100 0 -1 5",StringComparison.Ordinal),99,Inline.TemplateId),
            (replacement.Replace("0 99 -1 5","100 0 -1 5",StringComparison.Ordinal),100,Replacement.TemplateId),
            (replacement.Replace("0 99 -1 5","0 0 2 5",StringComparison.Ordinal),99,Inline.TemplateId)})
        {
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(InlineRow("100140512 1")+row),[Inline,Replacement]);
            var run=RunAt(level,4);var result=catalog.Roll(run,402,run.Room!.Monsters[0]);
            Check.Equal(expected==Replacement.TemplateId?2:1,result.Length);
            Check.True(result.Any(row=>row.Template!.TemplateId==Inline.TemplateId));
            if(expected==Replacement.TemplateId)Check.True(result.Any(row=>row.Template!.TemplateId==Replacement.TemplateId));
        }
        foreach(string row in new[]{replacement.Replace("1 1 1 1 1 0 99","1 1 1 1 0 0 99",StringComparison.Ordinal),
            replacement.Replace("1000000 1000000 1000000 1000000 1000000","1000000 1000000 1000000 1000000 0",StringComparison.Ordinal)})
        {
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(InlineRow("100140512 1")+row),[Inline,Replacement]);
            Check.Equal(2,catalog.SupportedRecordCount);var run=RunAt(99,4);
            Check.Equal(Inline.TemplateId,catalog.Roll(run,402,run.Room!.Monsters[0]).Single().Template!.TemplateId);
        }
        return Task.CompletedTask;
    }
    private static Task SoloListCounts()
    {
        foreach(int flag in new[]{1,2,5})
        {
            uint denominator=flag==2?100_000_000U:1_000_000U;
            string row=$"0 700 {(flag==2?External.TemplateId:0)} 0 {denominator/4} {denominator/2} {denominator} {denominator} 7 0 99 65536 3 0 0 -1 {flag}\n"
                +(flag!=2?"[list]\n100140512 1\n[/list]\n":"");
            if(flag==5)row+="[replace list]\n[dungeon condition]\n1 901 1 2\n100140512 1\n[/replace list]\n";
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(row),[flag==2?External:Inline]);
            Check.Equal(1,catalog.SupportedRecordCount);Check.True(catalog.HasSupportedEntries(700));
            for(uint seed=0;seed<32;seed++)
            foreach(byte difficulty in new byte[]{0,1,2,3,4})
            {
                var run=RunAt(100,difficulty) with {Seed=seed};var result=catalog.Roll(run,402,run.Room!.Monsters[0]);
                uint chance=new[]{0U,denominator/4,denominator/2,denominator,denominator}[difficulty];
                int expected=Math.Min(3,Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,denominator)<chance));
                Check.Equal(expected,result.Length);
                Check.True(result.All(r=>r.Template!.TemplateId==(flag==2?External.TemplateId:Inline.TemplateId)));
                // A direct flag2 record copies one complete creation; lists
                // create each selected success independently.
                int creations=flag==2&&expected>0?1:expected;
                Check.Equal(creations,result.Select(r=>r.QualitySeed).Distinct().Count());
                Check.True(result.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
            }
            foreach(string counts in new[]{"0 1 1 1 3","7 1 1 1 0","65536 1 1 1 3","7 1 1 1 65536"})
            {
                var inactive=LocalIndependentDropCatalog.Parse(Wrap(row.Replace("7 0 99 65536 3",counts,StringComparison.Ordinal)),[flag==2?External:Inline]);
                var run=RunAt(100,4);Check.True(inactive.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
            }
        }
        return Task.CompletedTask;
    }
    private static Task RepeatedListSampling()
    {
        var first=Material(6001);var second=Material(6002);bool mixed=false,missing=false;
        foreach(int flag in new[]{1,5})
        {
            string row=$"0 700 0 500000 500000 500000 500000 500000 7 0 99 65536 3 0 0 -1 {flag}\n[list]\n6001 1 999 2 6002 1\n[/list]\n";
            if(flag==5)row+="[replace list]\n[dungeon condition]\n1 901 1 2\n6001 1 999 2 6002 1\n[/replace list]\n";
            var catalog=LocalIndependentDropCatalog.Parse(Wrap(row),[first,second]);
            for(uint seed=0;seed<128;seed++)
            {
                var run=RunAt(100,flag==5?(byte)4:(byte)0) with {Seed=seed};
                int hits=Math.Min(3,Enumerable.Range(0,7).Count(i=>Choice(run,catalog.Hash,(uint)i,1_000_000)<500000));
                var expected=new Dictionary<uint,uint>();
                for(uint hit=0;hit<hits;hit++)
                {
                    ulong draw=Choice(run,catalog.Hash,7+hit,4);uint selected=draw==0?6001U:draw==3?6002U:0;
                    if(selected==0){missing=true;continue;}
                    expected[selected]=expected.GetValueOrDefault(selected)+1;
                }
                var actual=catalog.Roll(run,402,run.Room!.Monsters[0]);mixed|=expected.Count==2;
                Check.Equal(expected.Count,actual.Length);
                Check.True(actual.Select(r=>r.Template!.TemplateId).SequenceEqual(expected.Keys));
                foreach(var reward in actual)
                {Check.Equal(expected[reward.Template!.TemplateId],reward.StackCount);LocalDungeonDropRules.ValidateReward(reward);}
                Check.True(actual.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
            }
        }
        Check.True(mixed&&missing);
        string duplicate="0 700 0 1000000 1000000 1000000 1000000 1000000 2 2 2 2 2 0 0 -1 1\n[list]\n6001 1\n[/list]\n";
        var repeated=LocalIndependentDropCatalog.Parse(Wrap(duplicate+duplicate),[first]);var current=RunAt(100);
        var separate=repeated.Roll(current,402,current.Room!.Monsters[0]);
        Check.Equal(2,separate.Length);Check.True(separate.All(r=>r.StackCount==2));
        return Task.CompletedTask;
    }
    private static Task UnavailableWeights()
    {
        // One available interval, one unavailable interval, then a second
        // available interval. Missing assets cannot collapse either boundary.
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(InlineRow("100140512 1 999 8 100140511 1")),[Inline,Replacement]);
        var run=Run(Definition(900));int produced=0,empty=0;
        for(uint seed=0;seed<512;seed++)
        {
            var current=run with {Seed=seed};
            ulong choice=Choice(current,catalog.Hash,1,10);
            uint expected=choice==0?Inline.TemplateId:choice==9?Replacement.TemplateId:0;
            var rewards=catalog.Roll(current,402,current.Room!.Monsters[0]);
            Check.Equal(expected==0?0:1,rewards.Length);
            if(expected==0)empty++;
            else {produced++;Check.Equal(expected,rewards.Single().Template!.TemplateId);LocalDungeonDropRules.ValidateReward(rewards.Single());}
            Check.True(rewards.SequenceEqual(catalog.Roll(current,402,current.Room.Monsters[0])));
        }
        Check.True(produced>0&&empty>0);
        var absent=LocalIndependentDropCatalog.Parse(Wrap(InlineRow("999 1")),[]);
        Check.Equal(1,absent.SupportedRecordCount);Check.True(absent.HasSupportedEntries(700));
        Check.True(absent.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(Wrap(InlineRow("999 1")),[Inline]));
        Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(Wrap(InlineRow("100140512 1")),[Inline with {ResourceHash="invalid"}]));
        return Task.CompletedTask;
    }
    private static Task UnavailableReplacement()
    {
        string source=Wrap(InlineRow("100140512 1")
            +"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 5\n[list]\n999 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n998 1\n[/replace list]\n");
        var catalog=LocalIndependentDropCatalog.Parse(source,[Inline]);
        Check.Equal(2,catalog.SupportedRecordCount);
        foreach(var (id,difficulty,expected) in new (uint,byte,int)[]{(901,4,1),(901,0,1),(900,4,1)})
        {
            var run=Run(Definition(id) with {Difficulty=difficulty});
            Check.Equal(expected,catalog.Roll(run,402,run.Room!.Monsters[0]).Length);
        }
        return Task.CompletedTask;
    }
    private static Task UnavailableExternalList()
    {
        const string direct="0 700 100140510 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n";
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(direct+"[list]\n7\n[/list]\n"+direct),[External],
            new Dictionary<uint,(string Text,string Hash)>{[7]=ExternalFile("999 1")});
        var run=Run(Definition(900));var rewards=catalog.Roll(run,402,run.Room!.Monsters[0]);
        Check.Equal(2,catalog.SupportedRecordCount);Check.Equal(1,rewards.Length);
        Check.Equal(External.TemplateId,rewards.Single().Template!.TemplateId);
        return Task.CompletedTask;
    }
    private static ulong Choice(LocalDungeonState run,string hash,uint counter,ulong bound)
    {
        // Independently encode the documented stable sample identity; this
        // oracle never consults the production pool or candidate filtering.
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,Encoding.UTF8,true))
        {
            writer.Write(run.Seed);writer.Write(run.RunId.ToByteArray());writer.Write((ushort)402);
            var monster=run.Room!.Monsters[0];writer.Write(monster.Code);writer.Write(monster.Level);writer.Write(monster.Type);
            writer.Write(Convert.FromHexString(hash));
        }
        byte[] input=new byte[36];SHA256.HashData(stream.ToArray()).CopyTo(input,0);
        // All preceding draws in this fixed vector have no rejection.
        for(uint previous=0;previous<counter;previous++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),previous);
            Check.True(BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input))>=unchecked(0UL-1_000_000UL)%1_000_000UL);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32),counter);
        ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
        Check.True(sample>=unchecked(0UL-bound)%bound);return sample%bound;
    }

    private static Task IntactAcquisition()
    {
        const uint id=6001;
        string source=Wrap(InlineRow($"{id} 1").Replace("1 1 1 1 1 0 0 -1 1","3 3 3 3 3 0 0 -1 1",StringComparison.Ordinal));
        var run=Run(Definition(900));
        foreach(var (kind,subtype,slot) in new[]{("recipe",0,65),("recipe",1,65),("waste",1,65),("waste",5,65),("material",3,121),("material expert job",1,233),("booster",0,65)})
        {
            string script=$"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stack limit]\n100\n[stackable type]\n`[{kind}]` {subtype}\n";
            var item=LocalPvfGiftItemTemplates.Parse(id,false,script,new('E',64),monsterTemplateSource:true);
            if(kind=="recipe"&&subtype==0)
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,script,new('E',64)));
            var catalog=LocalIndependentDropCatalog.Parse(source,[item]);
            var reward=catalog.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.True(reward.PvfDungeonReward);Check.Equal(3U,reward.StackCount);Check.Equal(item,reward.Template);
            Check.Equal((ushort)slot,item.FirstBagSlot);LocalDungeonDropRules.ValidateReward(reward);
            foreach(var timed in new[]{item with {RelativeLifetimeSeconds=86400},item with {ResourceExpiration=2000000000},
                item with {DailyDeletion=true},item with {WeeklyDeletionDay=1},item with {FatigueTimeMonthlyDeletion=true}})
            {
                var timedCatalog=LocalIndependentDropCatalog.Parse(source,[timed]);
                var timedReward=timedCatalog.Roll(run,402,run.Room!.Monsters[0]).Single();
                var frozen=LocalDungeonDropRules.Freeze(run,run.Room,402,1,[timedReward],DateTimeOffset.FromUnixTimeSeconds(1700000000));
                Check.True(frozen.Single().Reward.ExpiresAt>1700000000);Check.Equal(timed,frozen.Single().Reward.Template);
            }
            foreach(var unsupported in new[]{item with {AccountAfterFirstTrade=true},item with {PetConsumable=true},item with {AccountCommonInventory=true}})
                Check.Throws<InvalidDataException>(()=>LocalIndependentDropCatalog.Parse(source,[unsupported]));
        }
        return Task.CompletedTask;
    }
    private static Task ActualAcquisition()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);var catalog=LocalIndependentDropCatalog.Prepare(resources,items);
        Check.Equal(2000,catalog.RecordCount);Check.Equal(2000,catalog.SupportedRecordCount);
        Check.Equal(1747,catalog.MonsterRecordCount);Check.Equal(253,catalog.ApcRecordCount);ActualApcIndependent(catalog);
        Check.Equal(0,resources.ReadIndependentDropIndex().Entries.Count); // This paired PVF has no external lists.
        foreach(uint monster in new uint[]{120141,120121,120122})Check.True(catalog.HasSupportedEntries(monster));
        Check.True(catalog.TemplateCount>=2994);
        // Ordinary-source rows actually present in the paired PVF. No modified
        // thresholds or replacement PVF are used for this acquisition check.
        var obtained=new HashSet<uint>();
        foreach(var (code,level) in new (uint,byte)[]{(63525,25),(63024,80),(61458,71),(56022,69),(66311,77),(66482,95)})
        {
            var room=new LocalDungeonRoom(0,0,100,[new(code,level,3)]);
            var current=Run(Definition(900) with {Start=room,Rooms=[room]});
            for(uint seed=0;seed<256;seed++)
            foreach(var result in catalog.Roll(current with {Seed=seed},402,room.Monsters[0]))
            {
                Check.True(result.Template?.TemplateId!=2749469,"Event-owned life fragments must not be activated by direct rows");
                if(result.Template is {} template)obtained.Add(template.TemplateId);
                LocalDungeonDropRules.ValidateReward(result);
            }
        }
        foreach(uint id in new uint[]{3229,3300,3309,3324,3330,3331,10305820,10305821})
            Check.True(obtained.Contains(id),$"Actual direct material {id} was never acquired");
        var run=Run(Definition(900));
        foreach(var (id,slot) in new (uint,ushort)[]{(7256,65),(7945,65),(10001802,121),(10313442,65),(10319594,65),(490019260,233)})
        {
            var item=items.Get(id);Check.True(item is {PvfGiftItem:true});Check.Equal(slot,item!.FirstBagSlot);
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item]);
            var reward=selected.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(item,reward.Template);Check.Equal(1U,reward.ItemCount);LocalDungeonDropRules.ValidateReward(reward);
        }
        var timedIds=new uint[]{10094129,490013631,490013633,490013634,490014383,490020657}
            .Concat(Enumerable.Range(10149044,45).Select(x=>(uint)x))
            .Concat(Enumerable.Range(10162995,4).Select(x=>(uint)x))
            .Concat(Enumerable.Range(490013764,10).Select(x=>(uint)x)).ToArray();
        Check.Equal(65,timedIds.Length);int relative=0,weekly=0,absolute=0;
        var now=new DateTimeOffset(2026,10,24,12,0,0,TimeSpan.FromHours(8));
        foreach(uint id in timedIds)
        {
            var item=items.Get(id);Check.True(item is {PvfGiftItem:true,Kind:LocalItemKind.Stackable});
            long expected;
            if(item!.RelativeLifetimeSeconds>0)
            {relative++;Check.True(item.RelativeLifetimeSeconds is 259200 or 1209600);expected=now.ToUnixTimeSeconds()+item.RelativeLifetimeSeconds;}
            else if(item.WeeklyDeletionDay is not null)
            {weekly++;Check.Equal((byte)4,item.WeeklyDeletionDay.Value);expected=new DateTimeOffset(2026,10,29,6,0,0,now.Offset).ToUnixTimeSeconds();}
            else {absolute++;Check.True(item.ResourceExpiration is 1894572000 or 1900620000);expected=item.ResourceExpiration!.Value;}
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item]);
            var rewards=selected.Roll(run,402,run.Room!.Monsters[0]);
            var frozen=LocalDungeonDropRules.Freeze(run,run.Room,402,1,rewards,now);
            Check.Equal(expected,frozen.Single().Reward.ExpiresAt!.Value);
            LocalDungeonDropRules.ValidateDrops(run,run.Room,402,1,frozen);
        }
        Check.Equal(50,relative);Check.Equal(4,weekly);Check.Equal(11,absolute);
        var actionIds=Enumerable.Range(7851,11).Select(x=>(uint)x)
            .Concat(new uint[]{2680999,2749000,2749688,10004029,10315591,10315592,10315593,10315594,490016967}).ToArray();
        Check.Equal(20,actionIds.Length);
        foreach(uint id in actionIds)
        {
            var item=items.Get(id);Check.True(item is {PvfGiftItem:true,Kind:LocalItemKind.Stackable,FirstBagSlot:65});
            if(id is >=7851 and <=7861)Check.Equal(1000U,item!.StackLimit);
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item!]);
            var reward=selected.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(id,reward.Template!.TemplateId);Check.Equal(1U,reward.ItemCount);Check.Equal(0U,reward.QualitySeed);
            LocalDungeonDropRules.ValidateReward(reward);
        }
        foreach(uint id in new uint[]{7577,10000113,10000114})
        {
            var item=items.Get(id);Check.True(item is {PvfGiftItem:true,Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120});
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item!]);
            var reward=selected.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(id,reward.Template!.TemplateId);Check.Equal(1U,reward.ItemCount);Check.Equal(0U,reward.QualitySeed);
            LocalDungeonDropRules.ValidateReward(reward);
            var grant=LocalGiftBoxRules.Grant(item!,1,now);
            Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Raw119.All(b=>b==0));
        }
        foreach(uint id in Enumerable.Range(100380021,30).Select(x=>(uint)x))
        {
            var item=items.Get(id);Check.True(item is {Kind:LocalItemKind.Equipment,WornSlot:32,WornSlotIsNative:true,MaximumDurability:0});
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item!]);
            var reward=selected.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(id,reward.Template!.TemplateId);Check.Equal((ushort)0,reward.Durability);Check.True(reward.QualitySeed>0);
            LocalDungeonDropRules.ValidateReward(reward);
        }
        var jobLists=LocalGameplayResourceText.List(resources.ReadText("skill/skilllist.lst",1024*1024),"skill");
        foreach(var (id,job,skill) in new (uint,byte,ushort)[]{
            (101040543,0,33),(101040545,11,95),(101040547,9,33),(102030534,1,34),(102030536,7,34),
            (106040524,3,91),(106040526,8,91),(106040528,10,91),(106040531,3,91)})
        {
            var item=items.Get(id);Check.True(item is {Kind:LocalItemKind.Weapon,MinimumLevel:95,FirstBagSlot:9,LastBagSlot:64});
            Check.Equal((ushort)(1<<job),item!.UsableJobs);Check.True(item.MaximumDurability>0);
            Check.True(item.WeaponQualification.Jobs.SequenceEqual(new LocalWeaponJobSkill[]{new(job,skill)}));
            var skills=LocalGameplayResourceText.List(resources.ReadText(jobLists[job],1024*1024),"skill");
            Check.True(skills.TryGetValue(skill,out var path));
            Check.True(LocalGameplayResourceText.Blocks(resources.ReadText(path!,1024*1024),"name").Any(name=>!string.IsNullOrWhiteSpace(name)));
            var selected=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{id} 1")),[item]);
            var reward=selected.Roll(run,402,run.Room!.Monsters[0]).Single();
            Check.Equal(item,reward.Template);Check.Equal(item.MaximumDurability,reward.Durability);
            Check.True(reward.QualitySeed>0);LocalDungeonDropRules.ValidateReward(reward);
        }
        Console.WriteLine($"Independent PVF: records={catalog.RecordCount}, retained={catalog.SupportedRecordCount}, templates={catalog.TemplateCount}, hash={catalog.Hash}");
        return Task.CompletedTask;
    }
}

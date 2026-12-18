using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources.NativePvf100;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangOddResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang odd resource facts preserve columns bands strategies and color order",Facts);
        yield return ("Weiyang odd catalog publishes only a complete immutable snapshot",Publication);
        yield return ("Weiyang odd resource parser rejects malformed structure weights and references",Invalid);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF Weiyang odd 18 floors indexed templates complete references and probabilities",Actual);
        yield return ("Actual PVF Weiyang all 199 odd definitions parse without admitting unindexed prototypes",ActualAllDefinitions);
    }
    private sealed class Fixture
    {
        public readonly Dictionary<string,string> Texts=new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<uint,string> Index=[];
        public int Reads;
        public Fixture()
        {
            const string root=LocalWeiyangOddCatalog.Root;
            Texts[root+"odddata.etc"]="""
                [odd power separation]
                10
                [increase hp per odd power]
                1500
                [real odd data]
                `damage` `[real]` -50 50 0 0 10 300001112 0
                [/real odd data]
                [virtual odd data]
                `red` `[virtual_red]` 1 100 1 100 7 300001113 0
                `blue` `[virtual_blue]` 1 100 1 100 8 300001114 0
                `green` `[virtual_green]` 1 100 1 100 9 300001115 0
                `special` `[virtual_red]` 1 100 1 100 1 300001116 1
                [/virtual odd data]
                """;
            for(int floor=1;floor<=18;floor++)Texts[root+$"optiondata/floor_{floor}.etc"]="""
                [real]
                `damage` -5 5 10000000
                [/real]
                [virtual red]
                `red` 1 10 10000000 `red` 9 15 0
                [/virtual red]
                [virtual blue]
                `blue` 1 10 10000000
                [/virtual blue]
                [virtual green]
                `green` 1 10 10000000
                [/virtual green]
                [special virtual red]
                1 1000000 `special` 1 1 1000000
                [/special virtual red]
                """;
            Texts[root+"miangdevilpalacecompounddata.etc"]="""
                [compound cost info]
                [cost info]
                [odd type]
                `odd real`
                [rarity]
                `rare`
                [only material]
                301 2
                [/only material]
                [materials]
                301 1 0 5000
                [/materials]
                [/cost info]
                [/compound cost info]
                [odd real compound rate info]
                [rate info]
                [compound type]
                `rarity`
                [key]
                `rare` `rare`
                [result rate]
                1000000 0 0 0
                [/result rate]
                [/key]
                [/rate info]
                [real odd list]
                100 `seal` 1
                [/real odd list]
                [/odd real compound rate info]
                [odd virtual compound rate info]
                [rate info]
                [compound type]
                `trade`
                [key]
                `seal` `unseal`
                [result rate]
                0 500000 500000
                [/result rate]
                [/key]
                [/rate info]
                [virtual compound rate]
                1000000 `shuffle_2pick` `pick_grade_m`
                [/virtual compound rate]
                [virtual odd list]
                200 `seal` 2 `[virtual_red]` `[virtual_green]`
                [/virtual odd list]
                [/odd virtual compound rate info]
                [compass trade type fusion]
                [rate info]
                900000 90000 10000
                [/rate info]
                [/compass trade type fusion]
                [compass real odd fusion info]
                [single additional option list]
                173 174
                [/single additional option list]
                [party additional option list]
                173 178
                [/party additional option list]
                [fusion rate info]
                `rare` 150000
                [fusion rate info]
                [/compass real odd fusion info]
                """;
            Texts[root+"miangdevilpalacesealingdata.etc"]="""
                [odd sealing exception cost info]
                [cost by option type]
                `odd real` 301 `damage` 100
                [/cost by option type]
                [/odd sealing exception cost info]
                [odd sealing cost info]
                [cost by grade]
                `odd real` 301 1 50 2 150
                [/cost by grade]
                [/odd sealing cost info]
                """;
            Texts[root+"miangdevilpalacedisjointdata.etc"]="""
                [real odd disjoint result]
                `rare` 301 3
                [/real odd disjoint result]
                [virtual odd disjoint result]
                `unique` 302 6
                [/virtual odd disjoint result]
                """;
            AddTemplate(100,0,"`[real]`");AddTemplate(200,1,"`[virtual_green]` `[virtual_red]`");
        }
        private void AddTemplate(uint id,byte subtype,string slots)
        {
            string path=LocalWeiyangOddCatalog.TemplateRoot+$"test_{id}.equ";Index[id]=path;
            Texts[path]=$"[equipment type]\n`[odd]` 16\n[sub type]\n{subtype}\n[rarity]\n{(subtype==0?2:3)}\n[attach type]\n`[sealing]`\n[odd data info]\n[mounting slot]\n{slots}\n[/mounting slot]\n[/odd data info]\n";
        }
        public LocalWeiyangOddCatalog Catalog()=>new(path=>
        {Reads++;return new(Texts.TryGetValue(path,out var value)?value:throw new InvalidDataException("Missing fixture resource"),new string('A',64));},()=>Index,()=>ImmutableHashSet.Create(301U,302U));
    }
    private static Task Facts()
    {
        var f=new Fixture();var catalog=f.Catalog();catalog.Prepare();
        Check.Equal(10,catalog.GetOptionResources().OddPowerSeparation);Check.Equal(1500,catalog.GetOptionResources().IncreaseHpPerOddPower);
        Check.True(catalog.GetOption("damage","[real]")!.NativeColumns.SequenceEqual(new[]{-50,50,0,0,10,300001112,0}));
        Check.True(catalog.GetOption("damage","[virtual_red]") is null);Check.True(catalog.GetTemplate(999) is null);
        var pool=catalog.GetFloorPool(18)!;Check.Equal(18,pool.Floor);Check.Equal(2,pool.Pools["[virtual_red]"].Length);
        Check.Equal(0U,pool.Pools["[virtual_red]"][1].Weight);Check.Equal(9,pool.Pools["[virtual_red]"][1].Minimum);
        Check.True(pool.SpecialRed.NativeHeader.SequenceEqual(new[]{1,1000000}));
        Check.True(catalog.GetTemplate(200)!.MountingSlots.SequenceEqual(new[]{"[virtual_green]","[virtual_red]"}));
        var compound=catalog.GetCompoundResources();Check.True(compound.VirtualOutputs[0].MountingSlots.SequenceEqual(new[]{"[virtual_red]","[virtual_green]"}));
        Check.Equal("shuffle_2pick",compound.VirtualStrategies[0].Strategy);Check.Equal("pick_grade_m",compound.VirtualStrategies[0].GradeStrategy);
        Check.Equal(new LocalWeiyangOddMaterial(0,5000),compound.Costs[0].Materials[1]);
        Check.Equal(150000U,compound.RealFusionWeights[0].Weight);Check.Equal(150U,catalog.GetSealResources().Grades[0].Costs[2]);
        Check.Equal(new LocalWeiyangOddMaterial(302,6),catalog.GetDisjointResources().Rewards[1].Reward);
        return Task.CompletedTask;
    }
    private static Task Publication()
    {
        var f=new Fixture();var catalog=f.Catalog();Check.Throws<InvalidOperationException>(()=>catalog.GetTemplate(100));
        string path=LocalWeiyangOddCatalog.Root+"optiondata/floor_18.etc",original=f.Texts[path];f.Texts.Remove(path);
        Check.Throws<InvalidDataException>(()=>catalog.Prepare());Check.Throws<InvalidOperationException>(()=>catalog.GetFloorPool(1));
        f.Texts[path]=original;catalog.Prepare();var before=catalog.GetOptionResources();int reads=f.Reads;
        f.Texts.Clear();f.Index.Clear();catalog.Prepare();Check.Equal(reads,f.Reads);Check.Equal(5,before.Definitions.Count);
        Check.Equal(5,catalog.GetOptionResources().Definitions.Count);Check.Equal(100U,catalog.GetTemplate(100)!.TemplateId);
        return Task.CompletedTask;
    }
    private static Task Invalid()
    {
        const string root=LocalWeiyangOddCatalog.Root;
        foreach(var (path,from,to) in new (string,string,string)[]{
            ("odddata.etc","-50 50 0 0 10 300001112 0","-50 50 0 0 10 300001112"),
            ("optiondata/floor_1.etc","[/real]","[/wrong real]"),
            ("optiondata/floor_1.etc","10000000","9999999"),
            ("optiondata/floor_1.etc","`damage`","`missing`"),
            ("miangdevilpalacecompounddata.etc","100 `seal` 1","999 `seal` 1"),
            ("miangdevilpalacecompounddata.etc","301 1 0 5000","999 1 0 5000"),
            ("miangdevilpalacecompounddata.etc","1000000 `shuffle_2pick`","999999 `shuffle_2pick`"),
            ("miangdevilpalacecompounddata.etc","`[virtual_red]` `[virtual_green]`","`[virtual_blue]` `[virtual_green]`"),
            ("miangdevilpalacesealingdata.etc","1 50 2 150","1 50 1 150"),
            ("miangdevilpalacesealingdata.etc","[/cost by grade]","[/wrong cost by grade]"),
            ("miangdevilpalacecompounddata.etc","[fusion rate info]\n[/compass real odd fusion info]","[fusion rate info]\n`rare` 1\n[/compass real odd fusion info]")})
        {var f=new Fixture();f.Texts[root+path]=f.Texts[root+path].Replace("\r","").Replace(from,to,StringComparison.Ordinal);bool rejected=false;try{f.Catalog().Prepare();}catch(InvalidDataException){rejected=true;}Check.True(rejected,"Accepted malformed "+path+": "+from);}
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalWeiyangOddCatalog(provider);catalog.Prepare();
        var ids=provider.ReadCommerceIndex("equipment").Entries.Where(x=>x.Value.StartsWith(LocalWeiyangOddCatalog.TemplateRoot,StringComparison.OrdinalIgnoreCase)).ToArray();
        Check.Equal(37,ids.Length);foreach(var row in ids)Check.Equal(checked((uint)row.Key),catalog.GetTemplate(checked((uint)row.Key))!.TemplateId);
        var definitions=catalog.GetOptionResources();Check.Equal(179,definitions.Definitions.Count);
        Check.Equal(48,definitions.Definitions.Values.Count(x=>x.MountingSlot=="[real]"));
        int bands=0;for(int floor=1;floor<=18;floor++)foreach(var pool in catalog.GetFloorPool(floor)!.Pools.Values)
        {Check.Equal(10000000L,pool.Sum(b=>(long)b.Weight));bands+=pool.Length;}
        Check.Equal(17953,bands);var compound=catalog.GetCompoundResources();Check.Equal(6,compound.Costs.Length);Check.Equal(7,compound.VirtualStrategies.Length);
        Check.Equal(1000000L,compound.VirtualStrategies.Sum(x=>(long)x.Weight));Check.Equal(6,catalog.GetDisjointResources().Rewards.Length);
        Check.Equal((byte)0,catalog.GetTemplate(400410171)!.SubType);Check.Equal((byte)1,catalog.GetTemplate(400410000)!.SubType);
        return Task.CompletedTask;
    }
    private static Task ActualAllDefinitions()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence directory is required");
        using var archive=PvfArchive.Open(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var all=new Dictionary<uint,string>();
        for(int i=0;i<archive.FileCount;i++)
        {
            string path=archive.GetPath(i).Replace('\\','/');
            if(!path.StartsWith(LocalWeiyangOddCatalog.TemplateRoot,StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".equ",StringComparison.OrdinalIgnoreCase))continue;
            var match=Regex.Match(path,@"([0-9]+)\.equ$");Check.True(match.Success);all.Add(uint.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),path);
        }
        Check.Equal(199,all.Count);
        // The explicit parser fixture includes unindexed definitions; the production constructor uses the official index only.
        var catalog=new LocalWeiyangOddCatalog(path=>
        {
            int at=archive.Find(path);if(at<0)throw new InvalidDataException("Missing original Weiyang text");
            return new(archive.ReadText(at),Convert.ToHexString(SHA256.HashData(archive.ReadRaw(at))));
        },()=>all,()=>ImmutableHashSet.Create(490015886U,490015887U));
        catalog.Prepare();foreach(uint id in all.Keys)Check.Equal(id,catalog.GetTemplate(id)!.TemplateId);
        Check.Equal(16,all.Keys.Count(id=>catalog.GetTemplate(id)!.SubType==0));
        Check.Equal(183,all.Keys.Count(id=>catalog.GetTemplate(id)!.SubType==1));
        return Task.CompletedTask;
    }

}

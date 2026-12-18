using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangDungeonResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN Weiyang jade quality boost keeps group and trade-type totals and preserves locked grades",()=>
        {
            var entries=ImmutableArray.Create(
                new LocalWeiyangDropEntry(400410178,100),new(400410179,10),new(400410180,0),
                new(400410171,40),new(400410172,20),new(400410173,40),new(400410174,20),
                new(400410175,100)).ToBuilder();
            LocalWeiyangDungeonCatalog.BoostJadeQuality(entries);
            Check.Equal(true,entries.Select(e=>e.Weight).SequenceEqual(new ulong[]{95,15,0,20,25,50,25,100}));
            var low=ImmutableArray.Create(new LocalWeiyangDropEntry(400410178,9000),new(400410179,0)).ToBuilder();
            LocalWeiyangDungeonCatalog.BoostJadeQuality(low);
            Check.Equal(9000ul,low[0].Weight);
            Check.Equal(0ul,low[1].Weight);
            return Task.CompletedTask;
        });
        yield return("Weiyang resources preserve compass columns maze weights event positions and raw drop groups",Facts);
        yield return("Weiyang resource preparation rejects incomplete references without publishing partial facts",Failures);
        yield return("Weiyang resource coin limit accepts absent and identical duplicates and rejects conflicts",CoinFacts);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang facts preserve eighteen floors compass mappings dynamic pools map sources buffs and raw drop groups",Actual);}

    private const string Prefix="etc/gcontents/200618_miangdevilpalace/";
    private sealed class Fixture
    {
        public Dictionary<string,string> Documents {get;}=new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<long,string> Items {get;}=[];
        public Dictionary<long,string> Dungeons {get;}=[];
        public Dictionary<long,string> Maps {get;}=new(){{1,"map/one.map"},{2,"map/two.map"}};
        public Fixture()
        {
            Documents[Prefix+"compassdata.etc"]="[compass data info]\n"+string.Concat(Enumerable.Range(1,18).Select(f=>
                $"[floor]\n{f}\n[option count]\n2\n[alter count]\n0\n[odd power require]\n{f-1}\n[upgrade info]\n32 1 0.1 0.1 {100+f} {200+f} 0 1 {100+f} 0 1\n[/floor]\n"))+"[/compass data info]";
            Documents[Prefix+"miangdevilpalaceinstancebuff.etc"]="0 `None` 0 0 0 1 `CharacterHpMax` -5 0 300001292 150 `Multi` 2 `Appendage` 1 12369 `Appendage` 1 12370 0";
            foreach(int f in Enumerable.Range(1,18))
            {
                Items.Add(100+f,$"stackable/{100+f}.stk");Dungeons.Add(200+f,$"dungeon/{200+f}.dgn");
                Documents[Items[100+f]]=$"[stackable type]\n`[compass]` 0\n[miang devil palace floor]\n{f}\n[stack limit]\n1";
                Documents[Dungeons[200+f]]=f==2?Dungeon.Replace("[miang devil palace alter map list]\n[/miang devil palace alter map list]","",StringComparison.Ordinal)
                    :Dungeon.Replace("[miang devil palace alter map list]\n","[miang devil palace alter map list]\n1 0\n",StringComparison.Ordinal);
                if(f==3)Documents[Dungeons[200+f]]+="\n[limit party count]\n1\n";
                Documents[Prefix+$"optiondata/floor_{f}.etc"]="[compass]\n[group]\n333333 1 10000000 150 0\n[/group]\n[/compass]";
                Documents[Prefix+$"droptable/floor_{f}.etc"]=Drops;
            }
            Documents[Prefix+"droptable/dropdata.lst"]=List;
            Documents[Prefix+"optiondata/optiondata.lst"]=List;
            Documents[Maps[1]]="[event monster position]\n-5 100 0 200 300 7\n[/event monster position]";
            Documents[Maps[2]]="[monster]\n9 1 0 785 347 0 1 1 `[fixed]` `[boss]`\n[/monster]\n[event monster position]\n64 228 0\n[/event monster position]";
        }
        private static string List=>"[list]\n"+string.Join(' ',Enumerable.Range(1,18).Select(f=>$"{f} `Floor_{f}.etc`"))+"\n[/list]";
        public LocalWeiyangDungeonCatalog Catalog()=>new(path=>
        {
            if(!Documents.TryGetValue(path,out string? text))throw new FileNotFoundException(path);
            return new(path,text,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
        },Items,Dungeons,Maps,id=>id==9||id is >=101 and <=118,id=>id==9);
    }
    private static string Maze(int weight)=>$"[maze info]\n[size]\n2 1\n[maze chance rate]\n{weight}\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 1 `boss` 1 0 2\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
    private static string Dungeon=>"[minimum required level]\n100\n[basis level]\n100\n[designate dungeon difficulty]\n1\n[limit party count]\n1\n[dungeon type]\n`miang devil palace`\n[use fatigue only start dungeon]\n4\n[/use fatigue only start dungeon]\n[minimum enter fatigue]\n1\n[disable clear reward]\n[dungeon clear result]\n[reward card]\n0\n[result board]\n1\n[/dungeon clear result]\n"+Maze(89)+Maze(11)
        +"[miang devil palace monster count]\n[common]\n21\n[follower]\n0\n[/miang devil palace monster count]\n[miang devil palace monster list]\n[common]\n9\n[common]\n9\n[follower]\n9\n[/miang devil palace monster list]\n[miang devil palace alter map list]\n[/miang devil palace alter map list]";
    private const string Drops="[common]\n[group]\n9 0\n[/group]\n[group]\n9 3120\n[/group]\n[/common]\n[follower]\n[group]\n[/group]\n[/follower]\n[villain]\n[group]\n9 1\n[/group]\n[/villain]\n[boss]\n[group]\n9 135000\n[/group]\n[group single play]\n101 90000\n[/group single play]\n[/boss]";
    private static Task Facts()
    {
        var fixture=new Fixture();var catalog=fixture.Catalog();Check.Throws<InvalidOperationException>(()=>catalog.GetFloor(1));
        Check.Equal(18,catalog.Prepare());Check.Equal(18,catalog.Prepare());
        Check.Equal(18,catalog.Floors.Length);Check.Equal(18,catalog.Compasses.Length);Check.Equal(18,catalog.Dungeons.Length);
        var floor=catalog.GetFloor(1)!;Check.Equal(0,floor.OddPowerRequired);Check.Equal(2,floor.OptionCount);
        Check.True(floor.UpgradePrefix.SequenceEqual(new decimal[]{32,1,.1m,.1m}));
        var compass=catalog.GetCompassTemplate(101)!;Check.Equal(201U,compass.DungeonId);Check.Equal((byte)1,compass.Floor);
        Check.True(compass.UpgradeValues.SequenceEqual(new long[]{101,201,0,1,101,0,1}));
        Check.Equal(1,catalog.GetBuff(150)!.NativeTokens.Count(token=>token=="Multi"));
        Check.Equal(2,catalog.GetBuff(150)!.NativeTokens.Count(token=>token=="Appendage"));
        Check.Equal(0UL,floor.CompassOptions[0].Entries[1].Weight);
        var dungeon=catalog.GetDungeonResource(201)!;Check.Equal((ushort)4,dungeon.EntryFatigue);Check.Equal(1,dungeon.ResultBoard);
        Check.Equal(21,dungeon.MonsterCounts["common"]);Check.True(dungeon.MonsterPools["common"].SequenceEqual(new uint[]{9,9}));
        Check.True(dungeon.NativeAlterMapValues.SequenceEqual(new long[]{1,0}));Check.True(catalog.GetDungeonResource(202)!.NativeAlterMapValues.IsEmpty);
        Check.True(dungeon.Mazes.Select(m=>m.ChanceWeight).SequenceEqual(new uint?[]{89,11}));
        var map=dungeon.Mazes[0].Maps[0].Resources[0];Check.Equal(-5,map.EventPositions[0].X);Check.Equal(7,map.EventPositions[1].Z);
        Check.True(dungeon.Mazes[0].Maps[1].Resources[0].MonsterDeclaration.Contains("[boss]",StringComparison.Ordinal));
        var drop=catalog.GetDropResources(1)!;Check.Equal(0UL,drop.Roles[0].Groups[0].Entries[0].Weight);
        Check.Equal(0,drop.Roles[1].Groups[0].Entries.Length);Check.Equal(135000UL,drop.Roles[3].Groups[0].Entries[0].Weight);
        Check.Equal("group single play",drop.Roles[3].Groups[1].Tag);
        Check.True(catalog.GetFloor(0) is null&&catalog.GetCompassTemplate(999) is null&&catalog.GetDungeonResource(999) is null);
        Check.Equal(64,catalog.Hash.Length);Check.True(ReferenceEquals(floor,catalog.GetFloor(1)));
        string hash=catalog.Hash;fixture.Documents.Clear();Check.Equal(18,catalog.Prepare());Check.Equal(hash,catalog.Hash);
        var changed=new Fixture();changed.Documents["map/one.map"]=changed.Documents["map/one.map"].Replace("-5 100","-6 100",StringComparison.Ordinal);
        var other=changed.Catalog();other.Prepare();Check.True(hash!=other.Hash);Check.True(dungeon.Hash!=other.GetDungeonResource(201)!.Hash);
        return Task.CompletedTask;
    }
    private static Task Failures()
    {
        void Reject(Action<Fixture> mutate){var fixture=new Fixture();mutate(fixture);var catalog=fixture.Catalog();Check.Throws<InvalidDataException>(()=>catalog.Prepare());Check.Throws<InvalidOperationException>(()=>catalog.GetFloor(1));}
        Reject(f=>f.Documents[Prefix+"compassdata.etc"]=f.Documents[Prefix+"compassdata.etc"].Replace("101 201 0 1 101 0 1","101 201 0 1 101 0",StringComparison.Ordinal));
        Reject(f=>f.Documents["stackable/101.stk"]=f.Documents["stackable/101.stk"].Replace("floor]\n1","floor]\n2",StringComparison.Ordinal));
        Reject(f=>f.Documents[Prefix+"optiondata/floor_1.etc"]=f.Documents[Prefix+"optiondata/floor_1.etc"].Replace("150 0","999 0",StringComparison.Ordinal));
        Reject(f=>f.Documents["map/one.map"]= "[event monster position]\n1 2\n[/event monster position]");
        Reject(f=>f.Documents["dungeon/201.dgn"]=Dungeon.Replace("[maze chance rate]\n89","[maze chance rate]\n-1",StringComparison.Ordinal));
        Reject(f=>f.Documents["dungeon/201.dgn"]=Dungeon+"\n[limit party count]\n4\n");
        Reject(f=>f.Documents[Prefix+"droptable/floor_1.etc"]=Drops.Replace("9 135000","10 135000",StringComparison.Ordinal));
        Reject(f=>f.Documents[Prefix+"droptable/floor_1.etc"]=Drops.Replace("9 135000","9 -1",StringComparison.Ordinal));
        Reject(f=>f.Documents[Prefix+"droptable/floor_1.etc"]=Drops.Replace("[boss]\n","[boss]\n[group]\n9 1\n",StringComparison.Ordinal));
        Reject(f=>f.Documents[Prefix+"droptable/floor_1.etc"]=Drops+"\n[unknown]\n9 1\n[/unknown]");
        Reject(f=>f.Documents[Prefix+"miangdevilpalaceinstancebuff.etc"]+=" 1 `None` 0 0 0");
        var retry=new Fixture();retry.Documents.Remove("map/two.map");var candidate=retry.Catalog();Check.Throws<FileNotFoundException>(()=>candidate.Prepare());
        Check.Throws<InvalidOperationException>(()=>candidate.GetFloor(1));retry.Documents["map/two.map"]="[event monster position]\n1 2 3\n[/event monster position]";
        Check.Equal(18,candidate.Prepare());return Task.CompletedTask;
    }
    private static Task CoinFacts()
    {
        foreach(string tags in new[]{"","\n[coin limit]\n100\n","\n[coin limit]\n100\n[coin limit]\n100\n"})
        {
            var fixture=new Fixture();fixture.Documents["dungeon/201.dgn"]=Dungeon+tags;
            var catalog=fixture.Catalog();catalog.Prepare();Check.Equal<int?>(tags.Length==0?null:100,catalog.GetDungeonResource(201)!.SourceCoinLimit);
        }
        foreach(string tags in new[]{"\n[coin limit]\n100\n[coin limit]\n4\n","\n[coin limit]\n-1\n","\n[coin limit]\n65536\n"})
        {
            var fixture=new Fixture();fixture.Documents["dungeon/201.dgn"]=Dungeon+tags;Check.Throws<InvalidDataException>(()=>fixture.Catalog().Prepare());
        }
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        string path=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data/Pvf/Script.pvf");
        using var provider=new PvfResourceProvider(path,Path.Combine(Path.GetDirectoryName(path)!,"Client100Profile.json"));
        var catalog=new LocalWeiyangDungeonCatalog(provider);Check.Equal(18,catalog.Prepare());
        Check.Equal(656,catalog.Compasses.Length);Check.Equal(656,catalog.Dungeons.Length);
        Check.True(catalog.Dungeons.All(dungeon=>dungeon.SourceCoinLimit==100));
        Check.Equal(2,LocalWeiyangRevivalRules.MemberLimit(catalog.GetBuff(143)!));
        Check.Equal(4,LocalWeiyangRevivalRules.MemberLimit(catalog.GetBuff(144)!));
        Check.Equal((byte)1,catalog.GetCompassTemplate(490015175)!.Floor);Check.Equal(400000187U,catalog.GetCompassTemplate(490015175)!.DungeonId);
        Check.Equal(0,catalog.GetFloor(1)!.OddPowerRequired);Check.Equal(900,catalog.GetFloor(18)!.OddPowerRequired);
        // Static [monster] declarations are retained verbatim here. Their
        // complete template/rank qualification belongs to the eventual
        // ParseDefinition/run-entry consumer, which this resource test does not exercise.
        var first=catalog.GetDungeonResource(400000187)!;
        Check.True(first.Mazes.Select(m=>m.ChanceWeight).SequenceEqual(new uint?[]{89,5,3,2,1}));Check.Equal(21,first.MonsterCounts["common"]);
        Check.Equal(179,catalog.Buffs.Length);Check.Equal(400000850U,first.Mazes[0].Maps.Single(m=>m.Kind=="boss").Resources[0].Id);
        Check.Equal(135000UL,catalog.GetDropResources(18)!.Roles.Single(r=>r.Tag=="boss").Groups[0].Entries.Aggregate(0UL,(sum,e)=>sum+e.Weight));
        return Task.CompletedTask;
    }
}

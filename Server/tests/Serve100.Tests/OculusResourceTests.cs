using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OculusResourceTests
{
    private static readonly ushort[] ModeIds=[0,2,6];
    private static readonly uint[] DungeonIds=[100000007,400000389,100002669];
    private const string Plan="1 1 1 1 1 0 2 1 1 1 1 0 3 1 0 0 0 1";
    private const string Map="[monster]\n42 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus modes freeze separate maps rules coin limits raw plans and semiraid fatigue",Modes);
        yield return("Oculus preparation requires directed warp and reciprocal door reachability",Reachability);
        yield return("Oculus preparation rejects repeated rules missing maps and escaping warp endpoints",Malformed);
        yield return("Oculus spawn plans require three distinct floors and five native byte slots",SpawnPlans);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Oculus PVF prepares all three base modes four starts and complete floor graphs",ActualResources);}

    private static Task Modes()
    {
        int reads=0;
        var catalog=Catalog(readMap:_=>{reads++;return Map;});
        Check.Equal(12,reads);Check.Equal(3,catalog.Prepare());
        Check.True(catalog.Modes.Select(row=>row.Mode).SequenceEqual(ModeIds));
        Check.True(catalog.Get(1) is null&&catalog.Get(3) is null&&catalog.Get(ushort.MaxValue) is null);
        for(int at=0;at<3;at++)
        {
            var mode=catalog.Get(ModeIds[at])!;
            Check.Equal(DungeonIds[at],mode.Dungeon.Id);
            Check.Equal((byte)100,mode.Dungeon.MinimumLevel);Check.Equal((byte)4,mode.Dungeon.Difficulty);
            Check.True(mode.Dungeon.SelectableDifficulties.SequenceEqual(new byte[]{4}));
            Check.Equal((ushort)30,mode.Dungeon.EntryFatigueCost);Check.Equal((ushort)0,mode.Dungeon.RoomFatigueCost);
            Check.Equal((ushort)8,mode.SourceDungeonEntryFatigue);Check.True(!mode.Dungeon.UsesOrdinaryRewards);
            Check.Equal(at==1?6:2,mode.SourceCoinLimit);Check.Equal((byte)(at==0?4:1),mode.Rules.MinimumMembers);
            Check.Equal(1200,mode.Rules.PlayTimeSeconds);Check.Equal(1,mode.Rules.DailyEntryLimit);
            Check.Equal(2,mode.Rules.WeeklyEntryLimit);Check.Equal(1,mode.Rules.WeeklyBossRewardLimit);
            Check.Equal(new LocalOculusAreaPosition(81,1,990,328),mode.Rules.RecruitingArea);
            Check.Equal(new LocalOculusAreaPosition(81,2,700,260),mode.Rules.WaitingArea);
            Check.Equal(4,mode.StartMaps.Length);Check.Equal(4,mode.Dungeon.Rooms.Length);
            Check.Equal(1,mode.WarpConditions.Length);Check.Equal((uint)((at+1)*100+3),mode.ClearMapId);
            Check.Equal(1,mode.ClearMapRawValue);Check.Equal(new[]{"normal","guide","single"}[at],mode.SpawnPlanKind);
            Check.True(mode.SpawnPlans[0].RawColumns.SequenceEqual(Plan.Split(' ').Select(int.Parse)));
            Check.Equal(64,mode.SpawnPlans[0].SourceHash.Length);Check.Equal(64,mode.SourceHash.Length);
            Check.Equal(mode.SourceHash,mode.Dungeon.ResourceHash);Check.Equal(64,mode.SharedRules.SourceHash.Length);
            Check.True(mode.SourcePathgateObjectsRaw.SequenceEqual(new[]{109072488,-1,109072492}));
            Check.True(mode.SharedRules.WarningPrayerRates.SequenceEqual(new[]{50,70,90}));
            Check.Equal(77,mode.SharedRules.MovieTime);Check.Equal(5200,mode.SharedRules.EnterTime);
            Check.Equal(new LocalOculusResourceValue(71,2514),mode.Rules.GrimSeekers[0]);
            Check.Equal(new LocalOculusResourceValue(75,4),mode.Rules.KillCoinLimitBonuses[0]);
        }
        Check.Equal(3,catalog.Modes.Select(row=>row.SourceHash).Distinct().Count());
        Check.Equal(12,reads);return Task.CompletedTask;
    }

    private static Task Reachability()
    {
        var valid=Catalog();Check.Equal(4,valid.Get(0)!.Dungeon.Rooms.Length);
        // Only the first ordinary pair reaches the declared warp; the remaining
        // two rooms are reached by the destination's reciprocal ordinary door.
        foreach(string broken in new[]{
            Dungeon(0).Replace("`BEBE`","`AABE`",StringComparison.Ordinal),
            Dungeon(0).Replace("[source grid pos]\n1 0\n[dest grid pos]\n0 1","[source grid pos]\n0 1\n[dest grid pos]\n1 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:broken));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon(0).Replace("0 0 1 0 0 1 1 1","0 0 1 0 0 1 9 5",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Malformed()
    {
        string rules=Rules();
        Check.Throws<InvalidDataException>(()=>Catalog(rules:rules.Replace("[play time]\n0 1200","[play time]\n0 1200 0 1200",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:rules+"[play time]\n0 1200 2 1200 6 1200\n[/play time]\n"));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon(0).Replace("`map` 1 0 101","`map` 0 0 101",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(readMap:id=>id==102?throw new InvalidDataException("Missing indexed map"):Map));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon(0).Replace("[dest grid pos]\n0 1","[dest grid pos]\n9 5",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon(0).Replace("[clear map]\n103 1","[clear map]\n999 1",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(knownMonster:id=>id!=71));
        foreach(int limit in new[]{0,256})
            Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon(0).Replace("[coin limit]\n2",
                "[coin limit]\n"+limit.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal)));
        Check.Equal(255,Catalog(firstDungeon:Dungeon(0).Replace("[coin limit]\n2","[coin limit]\n255",StringComparison.Ordinal)).Get(0)!.SourceCoinLimit);
        foreach(int bonus in new[]{-1,0,256})
            Check.Throws<InvalidDataException>(()=>Catalog(rules:rules.Replace("0 75 4 2 75 4 6 75 4",
                "0 75 "+bonus.ToString(System.Globalization.CultureInfo.InvariantCulture)+" 2 75 4 6 75 4",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task SpawnPlans()
    {
        foreach(string invalid in new[]{
            "2 1 1 1 1 0 2 1 1 1 1 0 3 1 0 0 0 1",
            "0 1 1 1 1 0 2 1 1 1 1 0 3 1 0 0 0 1",
            "1 256 1 1 1 0 2 1 1 1 1 0 3 1 0 0 0 1",
            "1 -1 1 1 1 0 2 1 1 1 1 0 3 1 0 0 0 1",
            Plan+" 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace(Plan,invalid,StringComparison.Ordinal)));
        var changed=Catalog(rules:Rules().Replace(Plan,Plan.Replace("1 1 1 1 1 0","1 255 1 1 1 0",StringComparison.Ordinal),StringComparison.Ordinal));
        Check.Equal(255,changed.Get(0)!.SpawnPlans[0].RawColumns[1]);
        Check.True(changed.Get(0)!.SpawnPlans[0].SourceHash!=Catalog().Get(0)!.SpawnPlans[0].SourceHash);
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalOculusCatalog(resources);Check.Equal(3,catalog.Prepare());
        var seals=new LocalAwakeningMaterialDropCatalog(resources,new LocalPvfItemTemplates(resources));
        seals.Prepare(catalog.Modes.Select(mode=>mode.Dungeon),catalog.Modes);
        Check.Equal(64,seals.Hash.Length);
        var items=new LocalPvfItemTemplates(resources);Check.Equal(1,items.Prepare([10312874]));
        var stone=items.Get(10312874)??throw new InvalidDataException("Actual Time Guide Stone template is absent");
        foreach(uint amount in new uint[]{23,28})LocalDungeonDropRules.ValidateReward(new(0,stone){StackCount=amount});
        foreach(uint amount in new uint[]{0,22,29})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(new(0,stone){StackCount=amount}));
        var clearMaps=new uint[]{100000194,400001071,100004079};
        var expectedStarts=new LocalOculusGridPosition[]{new(4,0),new(9,0),new(4,3),new(9,4)};
        for(int at=0;at<3;at++)
        {
            var mode=catalog.Get(ModeIds[at])!;
            Check.Equal(DungeonIds[at],mode.Dungeon.Id);Check.Equal(47,mode.Dungeon.Rooms.Length);
            Check.True(mode.StartMaps.SequenceEqual(expectedStarts));Check.Equal(45,mode.WarpConditions.Length);
            Check.Equal(clearMaps[at],mode.ClearMapId);Check.Equal(1,mode.ClearMapRawValue);
            Check.True(mode.Dungeon.Rooms.Select(room=>new LocalOculusGridPosition(room.X,room.Y).Floor).Distinct().Order().SequenceEqual(new byte[]{0,1,2,3}));
            Check.Equal(7,mode.SpawnPlans.Length);Check.True(mode.SpawnPlans.All(plan=>plan.RawColumns.Length==18&&plan.SourceHash.Length==64));
            Check.Equal((byte)100,mode.Dungeon.MinimumLevel);Check.Equal((byte)4,mode.Dungeon.Difficulty);
            Check.Equal((ushort)30,mode.Dungeon.EntryFatigueCost);Check.Equal((ushort)0,mode.Dungeon.RoomFatigueCost);
            Check.Equal((ushort)8,mode.SourceDungeonEntryFatigue);Check.True(!mode.Dungeon.UsesOrdinaryRewards);
            Check.Equal(1200,mode.Rules.PlayTimeSeconds);Check.Equal(1,mode.Rules.DailyEntryLimit);
            Check.Equal(2,mode.Rules.WeeklyEntryLimit);Check.Equal(1,mode.Rules.WeeklyBossRewardLimit);
            Check.Equal((byte)(at==0?4:1),mode.Rules.MinimumMembers);Check.Equal(at==1?6:2,mode.SourceCoinLimit);
            Check.Equal(new LocalOculusAreaPosition(81,1,990,328),mode.Rules.RecruitingArea);
            Check.Equal(new LocalOculusAreaPosition(81,2,700,260),mode.Rules.WaitingArea);
            Check.Equal(64,mode.SourceHash.Length);Check.Equal(2,mode.Rules.GrimSeekers.Length);
            Check.Equal(at!=0,mode.UsesPublishedLayout);
            if(mode.UsesPublishedLayout)
            {
                var layout=LocalOculusLayoutRules.Create(mode,new Guid(at,0,0,new byte[8]));
                Check.Equal(10,layout.Cells.Length);Check.Equal(7,layout.Cells.Count(cell=>cell.Monster!=0));
                foreach(var cell in layout.Cells.Where(cell=>cell.Monster!=0))
                {
                    var room=layout.Dungeon.Rooms.Single(room=>room.X==cell.Position.X&&room.Y==cell.Position.Y);
                    Check.True(mode.EventSpawnMaps.Contains(room.MapId));
                    var source=mode.Dungeon.Rooms.Single(value=>value.MapId==room.MapId);
                    Check.True(room.Monsters is [{NativeSpawnIndex:null,AiScriptIndex:null,Level:135}]);
                    Check.Equal(source.Monsters[0].Level,room.Monsters[0].Level);
                }
            }
            Check.Equal(2,mode.Rules.Imposters.Length);Check.Equal(2,mode.Rules.Kaiju.Length);Check.Equal(3,mode.Rules.SoryunMonsterIds.Length);
            Check.True(mode.SharedRules.WarningPrayerRates.SequenceEqual(new[]{50,70,90}));
        }
        Check.Equal(3,catalog.Prepare());return Task.CompletedTask;
    }

    private static LocalOculusCatalog Catalog(string? rules=null,string? firstDungeon=null,
        Func<uint,string>? readMap=null,Func<uint,bool>? knownMonster=null)
        =>LocalOculusCatalog.Parse(rules??Rules(),Enumerable.Range(0,3).ToDictionary(at=>DungeonIds[at],at=>at==0&&firstDungeon is not null?firstDungeon:Dungeon(at)),
            readMap??(_=>Map),knownMonster??(_=>true),_=>true);

    private static string Dungeon(int index)
    {
        int first=(index+1)*100;
        return $"""
            [minimum required level]
            100
            [basis level]
            100
            [designate dungeon difficulty]
            4
            [coin limit]
            {(index==1?6:2)}
            [use fatigue only start dungeon]
            8
            [/use fatigue only start dungeon]
            [pathgate object]
            109072488 -1 109072492
            [maze info]
            [size]
            2 2
            [greed]
            `BEBE`
            [map specification]
            `map` 0 0 {first} `map` 1 0 {first+1} `map` 0 1 {first+2} `map` 1 1 {first+3}
            [/map specification]
            [start map]
            0 0 1 0 0 1 1 1
            [/start map]
            [boss map]
            1 1
            [/boss map]
            [clear condition]
            [clear map]
            {first+3} 1
            [/clear condition]
            [warp map condition]
            [source grid pos]
            1 0
            [dest grid pos]
            0 1
            [/warp map condition]
            [disable clear reward]

            """;
    }

    private static string Rules()
    {
        var result=new StringBuilder();
        void Block(string tag,string value)=>result.Append('[').Append(tag).Append("]\n").Append(value).Append("\n[/").Append(tag).Append("]\n");
        void Pair(string tag,int value)=>Block(tag,$"0 {value} 2 {value} 6 {value}");
        void Triple(string tag,int id,int value)=>Block(tag,$"0 {id} {value} 2 {id} {value} 6 {id} {value}");
        Pair("play time",1200);Pair("shop npc index",900);Pair("shop open monster index",70);
        Block("dungeon index","0 100000007 2 400000389 6 100002669");Pair("boss",50);Pair("luise",51);Pair("rosebery ron",52);
        Block("soryun","0 60 0 61 0 62 2 60 2 61 2 62 6 60 6 61 6 62");
        Triple("grim seeker",71,2514);Triple("imposters",72,3318);Triple("kaiju",73,3720);Triple("move object",74,1);
        Triple("kill coin limit bonus",75,4);Triple("kill timeover bonus",76,20);
        Pair("need fatigue",30);Pair("limit daily enter count",1);Pair("limit weekly enter count",2);Pair("limit weekly boss reward count",1);
        Block("recruiting area","0 81 1 990 328 2 81 1 990 328 6 81 1 990 328");
        Block("waiting area","0 81 2 700 260 2 81 2 700 260 6 81 2 700 260");
        Pair("nayu passive object index",77);Pair("quest clear condition",-1);Block("limit minimum member count","0 4 2 1 6 1");
        Block("imposters buff","40 0 100 0 0");Block("attack bonus damage rate","25 45");Block("extra attack bonus damage rate","45 25");
        Block("disconnect wait time","300");Block("disconnect retry item","10313050");Block("movie time","77");Block("enter time","5200");
        Block("effect passive object index","109055674");Block("effect setting","90 1 100 5 120 20");Block("repair machine index","317");Block("warning prayer rate","50 70 90");
        Block("spawn plan",$"[normal]\n[plan]\n{Plan}\n[/plan]\n[hard]\n[plan]\n{Plan}\n[/plan]\n[guide]\n[plan]\n{Plan}\n[/plan]\n[extend]\n[plan]\n\n[/plan]\n[single]\n[plan]\n{Plan}\n[/plan]\n[/extend]");
        return result.ToString();
    }
}

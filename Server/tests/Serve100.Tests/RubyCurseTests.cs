using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RubyCurseTests
{
    internal static string World=>"[dungeon]\n"+string.Join(' ',LocalRubyCurse.Ids.Select(id=>$"{id} -1"))+"\n[/dungeon]";
    internal static string Parameters=>"[worldmap index]\n180\n[enterable level]\n100\n[max floor count]\n60\n[floor dungeon index]\n"
        +string.Join(' ',LocalRubyCurse.Ids.Select((id,index)=>$"{index+1} {id}"))+"\n[/floor dungeon index]";
    internal static string Dungeon(uint id)
    {
        byte floor=LocalRubyCurse.Floor(id);
        string prefix="[minimum required level]\n100\n[basis level]\n135\n[designate dungeon difficulty]\n2\n[difficulty]\n2\n"
            +"[minimum enter fatigue]\n1\n[character coin limit]\n0\n[curse of bloodyfruit dungeon]\n[no experience monster and result]\n"
            +"[use fatigue only start dungeon]\n2\n[/use fatigue only start dungeon]\n[difficulty dropitem list]\n[item info]\n10312876\n[/difficulty dropitem list]\n"
            +"[dungeon clear result]\n[result board]\n0\n[reward card]\n0\n[/dungeon clear result]\n";
        string maze="[maze info]\n[size]\n4 3\n[greed]\n`AAJJNNMM AALLPPOO BBHHHHGG`\n[map specification]\n"
            +"`map` 0 2 1 `map` 1 0 2 `map` 2 0 3 `map` 3 0 4 `map` 1 1 5 `map` 2 1 6 `map` 3 1 7 `map` 1 2 8 `map` 2 2 9 `map` 3 2 10\n[/map specification]\n"
            +"[start map]\n0 2\n[/start map]\n[boss map]\n4 4\n[/boss map]\n[random boss map]\n"
            +(floor==58?"[multiple boss index]\n11 12 13\n[/multiple boss index]":"[boss index]\n11\n[/boss index]")
            +"\n[appear map]\n1 0 2 0 3 0 3 1 3 2\n[/appear map]\n[/random boss map]\n";
        return prefix+maze+maze+(floor==60?"":$"[linked dungeon]\n[next]\n{(floor==23?9707:LocalRubyCurse.Ids[floor])} 0 2\n[/next]\n[/linked dungeon]");
    }
    internal static string Map(uint id)=>(id==1?"":"[monster]\n1 1 0 100 100 0 1 1 `[fixed]` `[normal]`\n[/monster]\n")
        +"[event monster position]\n100 100 0 200 100 0 300 100 0\n[/event monster position]";
    private static readonly Lazy<LocalDungeonCatalog> Prepared=new(()=>LocalDungeonCatalog.ParseRubyResources(World,Parameters,Dungeon,Map,_=>true));
    internal static LocalDungeonCatalog Catalog()=>Prepared.Value;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ruby native floor projection independent vectors and complete600 resource variants",Resources);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ruby sixty sequential floors preserve fatigue rollback clear proofs week fence no-board and forbidden coins",LocalDungeonSettlementTests.RubyFloors);
        yield return("Ruby actual TCP native progress clear no-board and continued next-floor entry",LocalDungeonSettlementTests.RubyTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Ruby sixty floors prepare both mazes event bosses and unchanged reward resource admission",Actual);}
    private static Task Resources()
    {
        Check.Bytes(new byte[]{3,0,0,0,0,0,0,0,0,0,0,0},LocalRubyPackets.Progress(3));
        Check.Bytes(new byte[]{0,228,37,0,0,3},LocalRubyPackets.Floor(9700,3));
        Check.Throws<ProtocolException>(()=>LocalRubyPackets.Progress(61));
        var definitions=Catalog().PreparedDefinitions();Check.Equal(600,definitions.Length);
        foreach(var d in definitions)
        {
            Check.Equal((byte)2,d.Difficulty);Check.Equal((ushort)2,d.EntryFatigueCost);Check.Equal((ushort)0,d.RoomFatigueCost);
            Check.True(!d.UsesOrdinaryRewards);Check.True(d.Rooms.Any(room=>room.Monsters.Any(monster=>monster.NativeSpawnIndex==10000)));
            Check.Equal(d.RubyFloor!.Floor==58?3:1,d.Rooms.Sum(room=>room.Monsters.Count(monster=>monster.Type==3)));
        }
        Check.Equal(9723U,definitions.First(d=>d.Id==9722).RubyFloor!.Next);Check.Equal(9707U,definitions.First(d=>d.Id==9722).RubyFloor!.NativeNext);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildRuby(World,Parameters.Replace("60\n[floor","59\n[floor",StringComparison.Ordinal),Dungeon,Map,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildRuby(World,Parameters,Dungeon,_=>Map(1).Replace("[event monster position]","[wrong]",StringComparison.Ordinal),_=>true));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=provider.ReadIndex("map",1048576);var dungeons=provider.ReadIndex("dungeon",1048576);var monsters=provider.ReadIndex("monster",1048576);
        var definitions=LocalDungeonCatalog.BuildRuby(provider.ReadText("worldmap/curseofbloodyfruit.wdm",1048576),
            provider.ReadText("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc",1048576),id=>provider.ReadText(dungeons.Entries[id],1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id));
        Check.Equal(600,definitions.Length);Check.Equal(60,definitions.Select(d=>d.Id).Distinct().Count());
        foreach(var d in definitions){LocalMainlineDungeonCatalog.RequireReachable(d);Check.Equal(10,d.Rooms.Length);Check.Equal((byte)2,d.Difficulty);}
        var ghent=LocalDungeonCatalog.ParseDefinition(100000002,provider.ReadText(dungeons.Entries[100000002],1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id),mainline:true,knownAic:_=>true)!;
        var drops=new LocalDungeonDropCatalog(provider,new LocalPvfItemTemplates(provider));drops.Prepare(definitions.Add(ghent));
        Check.True(drops.PreparedLevels.Contains((byte)135));
        return Task.CompletedTask;
    }
}

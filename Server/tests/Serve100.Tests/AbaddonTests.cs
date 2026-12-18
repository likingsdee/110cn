using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AbaddonTests
{
    internal const string World="[dungeon]\n100000157 [is clear quest]\n6071 100000158 [is clear quest]\n6071 100000159 [is clear quest]\n6071 100000160 [is clear quest]\n6071 100000161 [is clear quest]\n6071\n[/dungeon]";
    internal static string Parameters=>"[limit time max]\n60000\n[revive time]\n3500\n[dungeon group]\n100000157 0 100000158 0 100000159 1 100000160 1 100000161 1\n[/dungeon group]\n"
        +"[limit time]\n"+string.Join(' ',Enumerable.Range(1,14).Append(999).Select(id=>$"{id} 20000"))+"\n[/limit time]\n"
        +"[monster kill time]\n100000157 1 1500\n[/monster kill time]\n[monster hp percent time]\n100000157 1 25 5000\n[/monster hp percent time]\n"
        +"[server timeout check delay]\n7000\n[return to village time on fail]\n3\n[account best time dungeon]\n100000157 100000158 100000159 100000160 100000161\n[/account best time dungeon]\n"
        +"[reward]\n"+string.Join('\n',LocalAbaddonRules.Ids.Select(id=>$"[dungeon]\n{id} "+(LocalAbaddonRules.First(id)
            ?"1 4 `abaddon_equip_4` `无相冥渊` `装备选择暂停` 5 8 `abaddon_special_3` `无相冥渊` `中层奖励` 9 10 `abaddon_special_11` `无相冥渊` `深层奖励`"
            :$"0 0 `abaddon_special_{id-100000146}` `无相冥渊` `通关奖励`")+"\n[/dungeon]"))+"\n[/reward]";
    internal static string Dungeon(uint id)
    {
        bool first=LocalAbaddonRules.First(id);int count=first?11:id==100000161?9:14;
        var coordinates=id==100000160?Enumerable.Range(0,3).Select(x=>(X:x,Y:0)).Concat(Enumerable.Range(0,11).Select(x=>(X:x,Y:1))).ToArray()
            :Enumerable.Range(0,count).Select(x=>(X:x,Y:0)).ToArray();
        var start=id==100000160?(X:0,Y:1):(X:0,Y:0);var boss=id==100000160?(X:10,Y:1):(X:count-1,Y:0);
        string grid=id==100000160?"JJFFEEAAAAAAAAAAAAAAAA\nDDFFFFFFFFFFFFFFFFFFEE":"BB"+string.Concat(Enumerable.Repeat("FF",count-2))+"EE";
        return $"[minimum required level]\n{(first?95:96)}\n[basis level]\n{(first?125:135)}\n[limit party count]\n1\n[abaddon for the imprisoned]\n[disable drop item]\n[disable clear reward]\n[disable exp]\n"
            +(first?"[no fatigue]\n":"[use fatigue only first enter]\n10\n")
            +"[dungeon clear result]\n[reward card]\n0\n[result board]\n1\n[/dungeon clear result]\n"
            +$"[maze info]\n[size]\n{(id==100000160?11:count)} {(id==100000160?2:1)}\n[greed]\n`{grid}`\n[map specification]\n"
            +string.Join(' ',coordinates.Select((c,index)=>$"`{(c==boss?"boss":"map")}` {c.X} {c.Y} {(c==boss?999:index+1)}"))
            +$"\n[/map specification]\n[start map]\n{start.X} {start.Y}\n[/start map]\n[boss map]\n{boss.X} {boss.Y}\n[/boss map]\n"
            +(id==100000160?"[warp map condition]\n[source grid pos]\n2 0\n[dest grid pos]\n10 1\n[/warp map condition]":"");
    }
    internal static string Map(uint id)=>$"[monster]\n1 1 0 100 100 0 1 1 `[fixed]` `[{(id==999?"boss":"normal")}]`\n[/monster]";
    internal static string RewardSource=>string.Join('\n',new[]{13,14,15}.Select((id,index)=>$"[table]\n`abaddon_special_{id}` `card 1` 10313060 10000 {new[]{14,18,20}[index]}\n[/table]"))
        +"\n[table]\n`abaddon_special_3` `card 1` 490014289 10000 10\n[/table]\n[table]\n`abaddon_special_11` `card 1` 490014289 10000 20\n[/table]";
    internal static LocalItemTemplate Material=>new(10313060,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('C',64));
    internal static readonly Lazy<LocalDungeonCatalog> Prepared=new(()=>LocalDungeonCatalog.ParseAbaddonResources(World,Parameters,Dungeon,Map,_=>true,RewardSource,
        id=>id==10313060?Material:Material with {TemplateId=490014289,FirstBagSlot=65,LastBagSlot=120}));
    internal static LocalDungeonCatalog Catalog()=>Prepared.Value;
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Abaddon independent resource qualification warp and native character-list vectors",Resources);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Abaddon five prisons durable admission shared first fatigue clear progress and free timed revival",LocalDungeonSettlementTests.AbaddonLifecycle);
        yield return("Abaddon account three-character binding reset rollback unknown commit and receipt rejection",LocalDungeonSettlementTests.AbaddonFailures);
        yield return("Abaddon real TCP admission replay result without reward cards and town return",LocalDungeonSettlementTests.AbaddonTcp);
        yield return("Abaddon second prison real TCP empty common result permits exit selection and town return without replaying result",LocalDungeonSettlementTests.AbaddonFirstResultTcp);
        yield return("Abaddon fifth prison real TCP no-card C69 C70 callbacks replay heartbeat and town return",LocalDungeonSettlementTests.AbaddonFifthResultTcp);
        yield return("Abaddon real TCP native start HP timeout and lifecycle return preserve heartbeat and cancellation",LocalDungeonSettlementTests.AbaddonClockTcp);
        yield return("Abaddon native timer reports source guards timeout rollback automatic return and free native revival",LocalDungeonSettlementTests.AbaddonMechanics);
        yield return("Abaddon fixed floor mail atomic claims inventory full cold recovery and shared daily replay",LocalDungeonSettlementTests.AbaddonMail);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Abaddon five native prisons maps monsters gate and unchanged disabled drops prepare",Actual);}
    private static Task Resources()
    {
        Check.Bytes(Convert.FromHexString("01070000000200000041420301"),LocalAbaddonPackets.First([new(7,"AB",3,true,true,false)]));
        Check.Bytes(Convert.FromHexString("0100070200000041420100"),LocalAbaddonPackets.Second([new(7,"AB",3,true,true,false)]));
        Check.Throws<ProtocolException>(()=>LocalAbaddonPackets.Second([new(256,"AB",0,false,false,false)]));
        Check.Throws<ProtocolException>(()=>LocalAbaddonPackets.First([new(1,"AB",11,false,false,false)]));
        Check.Bytes(Convert.FromHexString("D20400002E16000000000000"),LocalAbaddonMechanicsPackets.Result(1234,5678));
        var emptyResult=LocalDungeonSettlementPackets.ClearResultWithoutCards();
        // Independent fixed N35 vector: eight absent member groups, zero costs,
        // zero EXP and no gold/item tuple; common format markers remain one.
        var expectedResult=new byte[261];expectedResult[139]=1;expectedResult[195]=1;
        Check.Bytes(expectedResult,emptyResult);
        var mailed=LocalAbaddonMechanicsPackets.Mailed(10313060,14);Check.Equal(84,mailed.Length);
        Check.Bytes(Convert.FromHexString("645D9D000E000000"),mailed[..8]);Check.True(mailed[8..].All(value=>value==0));
        Check.Throws<ProtocolException>(()=>LocalAbaddonMechanicsPackets.ReadHp(new byte[17]));
        const string material="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[item group name]\n`mineral stuff`\n[stackable type]\n`[material]` 1";
        Check.Equal((ushort)121,LocalPvfItemTemplates.Parse(10313060,false,material,new('D',64)).FirstBagSlot);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10313061,false,material,new('D',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(10313060,false,material.Replace("`[trade]`","`[free]`",StringComparison.Ordinal),new('D',64)));
        Check.Equal(5,Catalog().PreparedDefinitions().Length);
        foreach(var dungeon in Catalog().PreparedDefinitions())
        {
            Check.True(dungeon.Abaddon&&dungeon.DisableDrops&&dungeon.DisableClearReward&&dungeon.DisableExperience&&!dungeon.UsesOrdinaryRewards&&!dungeon.AllowsOrdinaryMonsterDrops);
            Check.Equal((ushort)0,dungeon.RoomFatigueCost);
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildAbaddon(World,Parameters.Replace("3500","3501",StringComparison.Ordinal),Dungeon,Map,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildAbaddon(World,Parameters,id=>Dungeon(id).Replace("[disable drop item]","[other]",StringComparison.Ordinal),Map,_=>true));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=p.ReadIndex("map",1048576);var dungeons=p.ReadIndex("dungeon",1048576);var monsters=p.ReadIndex("monster",1048576);var worlds=p.ReadIndex("worldmap",1048576);
        var items=new LocalPvfItemTemplates(p);items.Prepare([10313060,490014289]);Check.True(items.Get(10313060) is not null&&items.Get(490014289) is not null);
        var definitions=LocalDungeonCatalog.BuildAbaddon(p.ReadText(worlds.Entries[100],1048576),p.ReadText("etc/abaddonimprisoned/abaddonimprisonedinfo.etc",1048576),
            id=>p.ReadText(dungeons.Entries[id],1048576),id=>p.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id),
            p.ReadText("etc/itemdropinfo_clearreward.etc",1048576),items.Get);
        Check.Equal(5,definitions.Length);Check.Equal(59,definitions.Sum(row=>row.Rooms.Length));
        foreach(var d in definitions)
        {
            LocalMainlineDungeonCatalog.RequireReachable(d);Check.True(d.Abaddon&&d.DisableExperience&&!d.AllowsOrdinaryMonsterDrops);
            Check.True(d.Rooms.SelectMany(row=>row.Monsters).All(monster=>monster.Level==(LocalAbaddonRules.First(d.Id)?125:135)));
        }
        var ghent=LocalDungeonCatalog.ParseDefinition(100000002,p.ReadText(dungeons.Entries[100000002],1048576),
            id=>p.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id),mainline:true,knownAic:_=>true)!;
        var drops=new LocalDungeonDropCatalog(p,new LocalPvfItemTemplates(p));drops.Prepare(definitions.Add(ghent));
        Check.True(definitions.Where(d=>!LocalAbaddonRules.First(d.Id)).Select(d=>d.AbaddonReward!.Count).SequenceEqual(new uint[]{14,18,20}));
        Check.Equal(15,definitions.Sum(d=>d.AbaddonMailRewards.Length));
        Check.Equal(6,definitions.Sum(d=>d.AbaddonMechanics!.Symbols.Length));
        Check.Equal(54,definitions.Sum(d=>d.AbaddonMechanics!.RoomTimes.Count));
        var quests=new LocalQuestCatalog(p);quests.Prepare();
        Check.Equal(5,new LocalDungeonCatalog(p,quests,itemTemplates:items).PreparedDefinitions().Count(row=>row.Abaddon));
        return Task.CompletedTask;
    }
}

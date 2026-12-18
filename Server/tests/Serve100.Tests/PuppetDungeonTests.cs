using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SkyQuestDungeonResourceTests
{
    internal static ILocalQuestCatalog PuppetQuests()
    {
        var quests=new Quests();
        quests.Definitions[3167]=LocalQuestCatalog.Parse(3167,LocalGameplayRulesTests.MeetNpc);
        foreach(var (id,map,previous) in new (ushort,uint,ushort)[]{(3168,57901,3167),(3169,57911,3168)})
            quests.Definitions[id]=Objective(id,map,previous) with {MinimumLevel=19,DestinationDungeons=[12]};
        return quests;
    }
    internal static LocalQuestState PuppetState(ILocalQuestCatalog quests,ushort id=3168)=>LocalQuestState.Empty with
    {
        Cleared=(id==3169?new ushort[]{3167,3168}:new ushort[]{3167}).ToImmutableDictionary(q=>q,_=>(byte)1),
        Active=id==0?ImmutableDictionary<ushort,LocalActiveQuest>.Empty:
            ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(quests.Get(id)!.Hash,[1],ImmutableHashSet<string>.Empty))
    };
    private static LocalCharacter PuppetCharacter(ILocalQuestCatalog quests,ushort id=3168)=>
        TownRouteCatalogTests.Character(23,3161) with {Town=40,Area=7,Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=PuppetState(quests,id)}};
    // Independently recorded PVF room coordinates; synthetic monsters and open gates.
    private static string PuppetMaze(ushort quest,(int X,int Y,uint Map)[] rooms,int height=3)=>
        "[maze info]\n"+(quest==0?"":"[quest connection]\n0 "+quest+" -1\n")
        +"[size]\n5 "+height+"\n[greed]\n`"+new string('P',10*height)+"`\n[map specification]\n"
        +string.Join(' ',rooms.Select((r,i)=>$"`{(i==rooms.Length-1?"boss":"map")}` {r.X} {r.Y} {r.Map}"))
        +$"\n[/map specification]\n[start map]\n{rooms[0].X} {rooms[0].Y}\n[/start map]\n[boss map]\n{rooms[^1].X} {rooms[^1].Y}\n[/boss map]\n";
    private static string PuppetDungeon=>"[minimum required level]\n19\n[basis level]\n21\n"
        +PuppetMaze(0,[(0,2,58606),(1,2,58607),(1,1,58608),(1,0,58609),(2,1,58610),(3,1,58611),(3,0,58612),(4,0,58613)])
        +"[maze info]\nunsupported hard maze\n[maze info]\nunsupported hard maze\n"
        +PuppetMaze(3168,[(0,2,57895),(0,1,57896),(1,1,57897),(2,1,57898),(3,1,57899),(4,1,57900),(4,0,57901)])
        +PuppetMaze(3169,[(4,1,57903),(3,1,57910),(2,1,57904),(1,1,57905),(0,1,57906),(0,0,57907),(1,0,57908),(2,0,57909),(3,0,57911)]);
    private static string PuppetRoom(uint map)=>Room+(map==57911?Companion.Replace("65006","55417",StringComparison.Ordinal):"");
    internal static LocalDungeonCatalog PuppetCatalog(ILocalQuestCatalog quests)=>LocalDungeonCatalog.ParsePuppetResources(World,PuppetDungeon,PuppetRoom,code=>code==51,quests);
    private static Task PuppetQualifications()
    {
        var quests=PuppetQuests();var catalog=PuppetCatalog(quests);var c=PuppetCharacter(quests);
        Check.True(catalog.Available(185,100).IsEmpty&&catalog.Get(185,12,100) is null);
        Check.True(catalog.AvailableForCharacter(185,c).SequenceEqual(new uint[]{12}));
        foreach(var (id,maze,start,boss,count) in new (ushort,byte,uint,uint,int)[]{(3168,3,57895,57901,7),(3169,4,57903,57911,9)})
        {
            c=PuppetCharacter(quests,id);
            foreach(uint hint in new[]{0U,(uint)id})
            {
                var d=catalog.GetForCharacter(185,12,c,hint,[id])!;
                Check.Equal(maze,d.MazeIndex);Check.Equal(start,d.Start.MapId);Check.Equal(count,d.Rooms.Length);
                Check.Equal(boss,d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY).MapId);
                Check.True(d.QuestConnections.SetEquals(new[]{id}));
            }
        }
        c=PuppetCharacter(quests);
        foreach(var denied in new[]{c with {Level=18},c with {Gameplay=c.Gameplay with {Initialized=false}},
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}}})
        {
            Check.True(catalog.AvailableForCharacter(185,denied).IsEmpty);
            Check.True(catalog.GetForCharacter(185,12,denied,3168,[3168]) is null);
        }
        Check.True(catalog.GetForCharacter(185,12,PuppetCharacter(quests,0),0,[]) is {MazeIndex:0,Start.MapId:58606});
        Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(185,12,c,3168,[]));
        Check.True(catalog.GetForCharacter(2,12,c,0,[3168]) is null);
        Check.True(catalog.GetForCharacter(185,13,c,0,[3168]) is null);
        var active=c.Gameplay.Quests.Active[3168];
        foreach(var invalid in new[]{active with {ObjectiveHash=new string('F',64)},active with {Remaining=[2]},active with {Remaining=default},active with {Receipts=null!}})
        {
            var changed=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(3168,invalid)}}};
            Check.True(catalog.GetForCharacter(185,12,changed,0,[3168]) is {MazeIndex:0},"Malformed task state cannot select a task maze");
        }
        Check.Equal(3,catalog.PreparedDefinitions().Length);
        var companion=catalog.PreparedDefinitions().Single(d=>d.MazeIndex==4).Rooms.Single(r=>r.MapId==57911).Companions.Single();
        Check.Equal(55417U,companion.Code);Check.Equal((byte)21,companion.Level);Check.Equal((byte)5,companion.Type);
        Check.Equal((byte)0,companion.ScriptIndex);
        return Task.CompletedTask;
    }
    private static Task PuppetResourceFailures()
    {
        var quests=PuppetQuests();
        foreach(string invalid in new[]{World.Replace("12 3167","12 [in progress] 3167",StringComparison.Ordinal),World.Replace("12 3167","12 -1",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePuppetResources(invalid,PuppetDungeon,PuppetRoom,_=>true,quests));
        foreach(string invalid in new[]{PuppetDungeon.Replace("57901","57902",StringComparison.Ordinal),PuppetDungeon.Replace("0 3168 -1","0 3168 2",StringComparison.Ordinal),PuppetDungeon.Replace("level]\n19","level]\n18",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePuppetResources(World,invalid,PuppetRoom,_=>true,quests));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParsePuppetResources(World,PuppetDungeon,_=>Room,_=>true,quests));
        var bad=(Quests)PuppetQuests();bad.Definitions[3168]=bad.Definitions[3168] with {Required=[[3166]]};
        Check.Throws<InvalidDataException>(()=>PuppetCatalog(bad));
        return Task.CompletedTask;
    }
    private static void PuppetActualResources(LocalDungeonCatalog catalog,ILocalQuestCatalog quests)
    {
        Check.Equal(3,catalog.PreparedDefinitions().Count(d=>d.Id==12));
        foreach(var (id,maze,start,boss,count) in new (ushort,byte,uint,uint,int)[]{(0,0,58606,58613,8),(3168,3,57895,57901,7),(3169,4,57903,57911,9)})
        {
            var c=PuppetCharacter(quests,id);Check.True(catalog.AvailableForCharacter(185,c).SequenceEqual(new uint[]{12,13}));
            var d=catalog.GetForCharacter(185,12,c,id,id==0?[]:[id])!;
            Check.Equal(maze,d.MazeIndex);Check.Equal(start,d.Start.MapId);Check.Equal(count,d.Rooms.Length);
            Check.Equal(boss,d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY).MapId);
            Check.True(d.Rooms.SelectMany(r=>r.Monsters).Select(m=>m.Level).Distinct().SequenceEqual(new byte[]{21}));
            Check.True(d.Rooms.Single(r=>r.MapId==boss).Monsters.Any(m=>m.Type==3));
            AssertReachable(d);
        }
    }
    private static void AssertReachable(LocalDungeonDefinition d)
    {
        // Every actual room must be reachable through reciprocal PVF doors.
        var reached=new HashSet<(byte,byte)>{(d.Start.X,d.Start.Y)};
        for(int n=0;n<d.Rooms.Length;n++)foreach(var r in d.Rooms.Where(r=>reached.Contains((r.X,r.Y))).ToArray())
            foreach(var next in d.Rooms.Where(t=>!reached.Contains((t.X,t.Y))))
            {
                var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,185,[d.Id]){Definition=d,Room=r,ClearedRooms=[(r.X,r.Y)]};
                try{LocalDungeonNavigation.Destination(run,next.X,next.Y);reached.Add((next.X,next.Y));}catch(InvalidDataException){}
            }
        Check.Equal(d.Rooms.Length,reached.Count);
    }
}

internal static partial class GranForestTests
{
    private static Task PuppetQuestTcp()=>PassQuestTcp(12);
    private static Task GolemQuestTcp()=>PassQuestTcp(13);
    private static async Task PassQuestTcp(uint dungeon)
    {
        bool golem=dungeon==13;
        var quests=golem?SkyQuestDungeonResourceTests.GolemQuests():SkyQuestDungeonResourceTests.PuppetQuests();
        var catalog=golem?SkyQuestDungeonResourceTests.GolemCatalog(quests):SkyQuestDungeonResourceTests.PuppetCatalog(quests);
        var state=golem?SkyQuestDungeonResourceTests.GolemState(quests):SkyQuestDungeonResourceTests.PuppetState(quests);
        byte maze=golem?(byte)2:(byte)3;
        await using var f=await Fixture.Create(new SkyTowns(),catalog,assetsFactory:s=>s,quests:quests);
        var account=await SeedSky(f.Store,state);ushort id=account.Selected!.Id;
        await f.Store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await Ready(socket,3);
        await LocalEntryTests.Send(socket,15,new byte[4],80);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,80)).Body);await LocalEntryTests.ReadExpected(socket,0,36,80);
        Check.Bytes([1,0,(byte)dungeon,0,0,0,1],(await LocalEntryTests.ReadExpected(socket,0,5,80)).Body);await LocalEntryTests.ReadExpected(socket,0,27,80);
        await LocalEntryTests.Send(socket,15,[(byte)dungeon,0,0,0],81);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,81)).Body);
        // Native body observed for the reported click; expectations below are independent constants.
        byte[] body=Convert.FromHexString(golem?"0D0000000000000000FFFF0000000000620C000000":"0C0000000000000000FFFF0000000000600C000000");
        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;long revision=f.Account.Selected.Revision;
        await LocalEntryTests.Send(socket,16,body,82);
        foreach(var pair in new (byte Class,ushort Op)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
        {
            var p=await LocalEntryTests.ReadExpected(socket,pair.Class,pair.Op,82);
            if(pair.Class==1)Check.Bytes([1,3,(byte)id,(byte)(id>>8)],p.Body);
            if(pair.Op==28){Check.Equal(dungeon,BinaryPrimitives.ReadUInt32LittleEndian(p.Body));Check.Equal(maze,p.Body[7]);Check.Equal(golem?(byte)2:(byte)4,p.Body[8]);Check.Equal((byte)0,p.Body[9]);}
            if(pair.Op==29)
            {
                Check.Equal(golem?(byte)3:(byte)0,p.Body[0]);Check.Equal(golem?(byte)1:(byte)2,p.Body[1]);
                Check.Equal(golem?57912U:57895U,BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14)));
                if(golem)Check.Bytes([0,0,0,0,0,0,0x93,1,0xDC,7,0,0,22,5,0,0,0,0,0,0,0],p.Body.AsSpan(40,21).ToArray());
            }
        }
        var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(maze,run.Definition!.MazeIndex);
        await LocalEntryTests.Send(socket,16,body,83);Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,83)).Body);
        await LocalEntryTests.Send(socket,120,[],84);await LocalEntryTests.ReadExpected(socket,1,120,84);
        Check.Equal(run.RunId,f.Owner.Snapshot.Get<LocalDungeonState>()!.RunId);
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision+1,saved.Selected!.Revision);Check.Equal((ushort)(fatigue-1),saved.Selected.Gameplay.Progression.Fatigue);
        Check.True(saved.Selected.Gameplay.Quests.Active.ContainsKey(golem?(ushort)3170:(ushort)3168));Check.Equal((ushort)40,saved.Selected.Town);Check.Equal((ushort)7,saved.Selected.Area);
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    // Independent synthetic resource grammar, not an original capture or production output.
    private const string Town="""
        [area]
        0 `synthetic/outdoor.map`
        [need level]
        1
        `[normal]`
        [/area]
        [area]
        1 `synthetic/seria_room.map`
        [need level]
        1
        `[gate]` 450 234
        [/area]
        [area]
        2 `synthetic/entrance.map`
        [need level]
        1
        `[dungeon gate]` 2
        [/area]
        """;
    private const string Outdoor="[town movable area]\n10 196 90 142 38 2 622 196 0 0 38 1\n[/town movable area]";
    private const string Room="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]";
    private const string Entrance="[town movable area]\n1 193 80 160 -1 -1 1040 157 90 185 38 0\n[/town movable area]";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in ReceiptCandidateCases())yield return test;
        yield return("Gran real TCP scene control191 restores kind0 synchronization without granting progress or stale owner access",SceneControlLoop);
        yield return("Ghent real TCP both difficulties preserve eight-fatigue SQL rollback entry replay room travel and reconnect",GhentEntryLoop);
        yield return("Memory Land real TCP normal1 adventure2 preserve fatigue rollback replay room travel and reconnect",MemoryLandEntryLoop);
        yield return("Los Chest Farming real TCP Mine Pain and all Dark aliases preserve difficulties rollback fatigue replay rooms and reconnect",LosChestFarmingEntryLoops);
        yield return("Gran synthetic route validates entrance selector and return without granting other regions",RouteRules);
        yield return("Gran native dungeon fields independently consume entry info map actors and display",WireFields);
        yield return("Gran real TCP entrance selector entry load duplicate and motion preserve durable return point",EntryLoop);
        yield return("Gran real TCP target confirmation preserves the open selector before settings and entry",SelectorContinuation);
        yield return("Gran real TCP fatigue rejection is explicit repeatable read only and refresh permits entry",FatigueRejection);
        yield return("Gran real TCP low level entry uses native error14 without custom notice consumption or entry grant",LevelRejection);
        yield return("Gran real TCP independent native C16 quest hint enters ordinary maze after rejected entry and durable town motion",OrdinaryQuestHintLoop);
        yield return("Gran real SQLite quest hints preserve eligible preference and cannot grant unqualified maze branches",QuestHintQualification);
        yield return("Gran replacement owner cannot inherit an earlier selector or dungeon run",Replacement);
        yield return("Gran loaded run disconnect and normal server restart recover the entrance without inherited permission",Reconnect);
        yield return("Gran cached-room wire restores the scene without recreating actors and reserves native sentinel keys",CachedRoomWire);
        yield return("Gran room identities reject ambiguous coordinates and exhausted actor ranges before entry",RoomIdentities);
        yield return("Gran real TCP first visits create scenes and loaded revisits restore the native cache",CachedRoomLoop);
        yield return("Gran cinematic layer resource hash actors and unsupported combat fail closed",CinematicResources);
        yield return("Gran real TCP cinematic enter return duplicates and ordinary movement preserve room ownership",CinematicLoop);
        yield return("Gran connection actor high-water rejects exhaustion and a different connection owner",ActorHighWater);
        yield return("Gran real SQLite rollback and real TCP roster reselection preserve nonreused run actor ranges",ActorHighWaterLoop);
        yield return("Gran native death-report grammar retains opaque fields and rejects inconsistent complete lengths",DeathReportGrammar);
        yield return("Gran synthetic chapter quest destinations and passive objects retain the task maze without accepting malformed rows",ChapterQuestResources);
        yield return("Sky quest gate185 selector entry revalidates accepted frozen quest and current scene owner",SkyQuestQualification);
        yield return("Sky quest gate185 real TCP qualified3163 enters maze2 and selector entry replay keeps one fatigue charge",SkyQuestTcp);
        yield return("Puppet real TCP captured3168 entry enters maze3 and replay preserves fatigue and quest",PuppetQuestTcp);
        yield return("Golem real TCP captured3170 entry enters maze2 with Barn and replay preserves fatigue and quest",GolemQuestTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Gran actual PVF worldmap2 and real TCP entry use the actual initial map and monster rows",ActualResources);}
    private static LocalTownRoutes Routes()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance);
    private static Task RouteRules()
    {
        var r=Routes();Check.Equal(3,r.Prepare());Check.Equal((int?)2,r.DungeonGate(38,2));
        Check.True(r.AllowsTransition(new(38,0,104,227,5),new(38,2,1085,249,5),1));
        Check.True(r.AllowsTransition(new(38,2,1085,249,5),new(38,0,104,227,5),1));
        Check.True(!r.AllowsTransition(new(38,1,450,234,5),new(38,2,1085,249,5),1));
        Check.True(!r.AllowsTransition(new(38,0,104,227,5),new(38,3,1085,249,5),1));
        Check.True(!r.AllowsTransition(new(38,0,104,227,5),new(38,2,1085,249,5),0));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance.Replace("38 0","38 3",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance.Replace("-1 -1","-1 0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance+Entrance));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town.Replace("`[dungeon gate]` 2","`[dungeon gate]` 3",StringComparison.Ordinal),Outdoor,Room,Entrance));
        return Task.CompletedTask;
    }
    private static Task WireFields()
    {
        var run=new LocalDungeonWireRun(3,0,3,0,0,1,58548,0x11223344,[new(1,5,0),new(2,5,3)]);
        byte[] info=LocalDungeonPackets.Info(run);
        Check.Bytes(Convert.FromHexString("03000000000000000300FFFF000000000C000000FFFFFFFF000000000000000000000000"),info);
        byte[] map=LocalDungeonPackets.Start(run);Check.Equal(65,map.Length);
        Check.Equal((byte)0,map[0]);Check.Equal((byte)1,map[1]);Check.Equal(0x11223344U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(3)));
        Check.Equal((byte)2,map[7]);Check.Equal((byte)1,map[13]);Check.Equal(58548U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(14)));
        Check.Equal((byte)2,map[18]);Check.Equal((ushort)402,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(25)));
        Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(27)));Check.Equal((byte)5,map[31]);Check.Equal((byte)0,map[32]);
        Check.Equal((ushort)403,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(46)));Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(48)));
        Check.Equal((byte)3,map[53]);Check.Bytes([0,0,0,255],map[61..]);
        Check.Bytes([1,3,7,0],LocalDungeonPackets.EntryAccepted(7));Check.Bytes([0,4,0,0],LocalDungeonPackets.EntryRejected());
        Check.Bytes([0,22,0,0],LocalDungeonPackets.EntryFatigueRejected());
        Check.Equal(91,LocalDungeonPackets.Loaded(1,0).Length);
        Check.True(LocalDungeonPackets.NormalOptions(RequestParser.Enter(EntryBody())));
        var special=EntryBody();special[4]=1;Check.True(!LocalDungeonPackets.NormalOptions(RequestParser.Enter(special)));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadLoaded(new byte[7]));
        var view=LocalEntryModule.View(new(7,0,"测试",0,1,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,2,1085,249,5,0,new string('A',64)));
        byte[] add=LocalEntryPackets.ActorDisplayAdd(view);
        Check.Equal((byte)0,add[9]);uint size=BinaryPrimitives.ReadUInt32LittleEndian(add.AsSpan(12));Check.Equal(4U,size);
        Check.Bytes(Encoding.GetEncoding("GB18030").GetBytes("测试"),add.AsSpan(16,(int)size).ToArray());
        Check.Equal((byte)0,add[20]);Check.Equal((byte)1,add[21]);Check.Equal(38,add.Length);
        return Task.CompletedTask;
    }
    private static Task CachedRoomWire()
    {
        var restored=new LocalDungeonWireRun(3,0,3,0,1,1,76126,0x11223344,[new(1,5,0),new(2,5,3)],410,CreateRoom:false);
        // Native33E3042 skips map/spawn fields for cache mode0, then reads groups/owner.
        Check.Bytes(Convert.FromHexString("010100443322110200010000000000FF"),LocalDungeonPackets.Start(restored));
        Check.Bytes(Convert.FromHexString("010102443322110200010000000000FF"),LocalDungeonPackets.Start(restored with {TransitionMode=2}));
        var last=restored with {CreateRoom=true,ActorBase=65533};
        byte[] created=LocalDungeonPackets.Start(last);
        Check.Equal((ushort)65533,BinaryPrimitives.ReadUInt16LittleEndian(created.AsSpan(25)));
        Check.Equal((ushort)65534,BinaryPrimitives.ReadUInt16LittleEndian(created.AsSpan(46)));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(last with {ActorBase=65534}));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(last with {ActorBase=401}));
        return Task.CompletedTask;
    }
    private static Task DeathReportGrammar()
    {
        // Synthetic independent field bytes; no captured player statistics.
        byte[] body=Convert.FromHexString("67452301341208070605040302010D0C0B0A18171615141312111D1C1B1A01"
            +"A2A1B2B1C8C7C6C5C4C3C2C1D2D1"
            +"0102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F2021222324252627"
            +"12345678");
        var report=LocalDungeonPackets.ReadDeathReport(body);
        Check.Equal(0x01234567U,report.ActorKey);Check.Equal((ushort)0x1234,report.ReportedOwnerKey);
        Check.Equal(0x0102030405060708UL,report.Field6);Check.Equal(0x0A0B0C0DU,report.Field14);
        Check.Equal(0x1112131415161718UL,report.Field18);Check.Equal(0x1A1B1C1DU,report.Field26);
        Check.Equal(1,report.Entries.Length);Check.Equal(new LocalDungeonDeathEntry(0xA1A2,0xB1B2,0xC1C2C3C4C5C6C7C8,0xD1D2),report.Entries[0]);
        Check.Bytes(Enumerable.Range(1,39).Select(i=>(byte)i).ToArray(),report.NativeTail.ToArray());
        Check.Bytes([0x12,0x34,0x56,0x78],report.OpaqueTrailer.ToArray());Check.Bytes(body,report.CompleteBody.ToArray());
        for(int length=0;length<body.Length;length++)
        {byte[] truncated=body[..length];Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadDeathReport(truncated));}
        byte[] excess=[..body,0];Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadDeathReport(excess));
        var miscount=body.ToArray();miscount[30]=2;Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadDeathReport(miscount));
        body[0]=0;body[^1]=0;
        Check.Equal(0x01234567U,report.ActorKey);Check.Equal((byte)0x67,report.CompleteBody[0]);Check.Equal((byte)0x78,report.OpaqueTrailer[3]);
        // A reportedFFFF owner is structurally valid but is not authenticated.
        var passive=new byte[74];passive[4]=255;passive[5]=255;
        var empty=LocalDungeonPackets.ReadDeathReport(passive);Check.Equal(0,empty.Entries.Length);Check.Equal(ushort.MaxValue,empty.ReportedOwnerKey);
        var maximum=new byte[74+14*255];maximum[30]=255;
        Check.Equal(255,LocalDungeonPackets.ReadDeathReport(maximum).Entries.Length);
        return Task.CompletedTask;
    }
    private static Task ChapterQuestResources()
    {
        string Quest(string type,int subtype,string data,ushort parent=0)=>
            $"[grade]\n`[{(parent==0?"epic":"sub")}]`\n[type]\n`[{type}]`\n[sub type]\n{subtype}\n"
            +$"[int data]\n{data}\n[/int data]\n[level]\n3 10000\n[dungeon info]\n3 -1\n[/dungeon info]\n"
            +(parent==0?"[pre required quest]\n4873\n[/pre required quest]\n":$"[main quest]\n{parent}\n");
        var chapter=LocalQuestCatalog.Parse(3146,Quest("quest clear",2,"3157 3054"));
        var passive=LocalQuestCatalog.Parse(3157,Quest("hunt enemy",-1,"3 -1 13099 3 1",3146));
        var terminal=LocalQuestCatalog.Parse(3054,Quest("clear map",-1,"76136",3146));
        Check.Equal(LocalQuestKind.QuestClear,chapter.Kind);Check.True(chapter.Children.SequenceEqual(new ushort[]{3157,3054}));
        Check.Equal((ushort)4873,chapter.Required.Single().Single());
        Check.Equal(LocalQuestKind.HuntEnemy,passive.Kind);Check.True(passive.Data.SequenceEqual(new[]{3,-1,13099,3,1}));
        Check.Equal(LocalQuestKind.ClearMap,terminal.Kind);Check.Equal(76136,terminal.Data.Single());
        foreach(var quest in new[]{chapter,passive,terminal})Check.Equal(3,quest.DestinationDungeons.Single());
        Check.Equal((ushort)3146,passive.Parent);Check.Equal((ushort)3146,terminal.Parent);
        const string dungeon="""
            [minimum required level]
            1
            [basis level]
            5
            [maze info]
            [size]
            1 1
            [greed]
            `AA`
            [map specification]
            `boss` 0 0 58548
            [/map specification]
            [start map]
            0 0
            [/start map]
            [boss map]
            0 0
            [/boss map]
            [maze info]
            [quest connection]
            0 3145 -1
            [size]
            1 1
            [greed]
            `AA`
            [map specification]
            `boss` 0 0 76126
            [/map specification]
            [start map]
            0 0
            [/start map]
            [boss map]
            0 0
            [/boss map]
            [maze info]
            [quest connection]
            0 3146 -1
            [size]
            2 1
            [greed]
            `BBEE`
            [map specification]
            `map` 0 0 76131 `boss` 1 0 76136
            [/map specification]
            [start map]
            0 0
            [/start map]
            [boss map]
            1 0
            [/boss map]
            """;
        LocalDungeonDefinition Parse(string rows)=>LocalDungeonCatalog.ParseDefinition(3,dungeon,
            map=>map==76131?$"[passive object]\n{rows}\n[/passive object]\n":"",_=>true,2)!;
        var definition=Parse("245 1 2 0 13099 563 411 0 245 -1 2 400");
        Check.Equal((byte)2,definition.MazeIndex);Check.True(definition.QuestConnections.SetEquals(new ushort[]{3146}));
        Check.Equal(76131U,definition.Start.MapId);Check.Equal(76136U,definition.Rooms.Single(r=>r.X==1).MapId);
        Check.True(definition.Start.PassiveObjectCodes.SequenceEqual(new uint[]{245,13099,245}));
        Check.True(definition.Start.Monsters.IsEmpty);Check.True(definition.Rooms.Single(r=>r.X==1).PassiveObjectCodes.IsEmpty);
        foreach(string rows in new[]{"13099 1 2","0 1 2 0","-1 1 2 0","4294967296 1 2 0","13099 2147483648 2 0","13099 x 2 0"})
            Check.Throws<InvalidDataException>(()=>Parse(rows));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(3,dungeon,
            _=>"[passive object]\n13099 1 2 0",_=>true,2));
        Check.Equal(1024,Parse(string.Concat(Enumerable.Repeat("245 1 2 0 ",1024))).Start.PassiveObjectCodes.Length);
        Check.Throws<InvalidDataException>(()=>Parse(string.Concat(Enumerable.Repeat("245 1 2 0 ",1025))));
        return Task.CompletedTask;
    }
    private static Task RoomIdentities()
    {
        var start=new LocalDungeonRoom(0,1,58548,[]);
        var next=new LocalDungeonRoom(1,1,76126,[new(1,5,0),new(2,5,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,1,1,start){Rooms=[next,start]};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[3U],definition){Room=next};
        Check.Equal((ushort)402,LocalDungeonNavigation.ActorBase(run));
        var ordered=LocalDungeonNavigation.OrderedRooms(definition);
        Check.Equal((ushort)65533,LocalDungeonNavigation.ActorBase(run with {ActorFirst=65533}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.ActorBase(run with {ActorFirst=65534}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.ActorBase(run with {ActorFirst=401}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.ActorBase(run with {Room=next with {Y=2}}));
        var changedStart=start with {Companions=[new(10,5,5,0)]};
        var changed=run with {Definition=definition with {Start=changedStart,Rooms=[next,changedStart]},ActorFirst=1000};
        Check.Equal((ushort)1000,LocalDungeonNavigation.ActorBase(changed with {Room=null}));
        Check.Equal((ushort)1001,LocalDungeonNavigation.ActorBase(changed with {Room=next with {Monsters=[]}}));
        Check.Equal(start,LocalDungeonNavigation.Destination(run with {Room=start},0,1));
        Check.Equal(next,LocalDungeonNavigation.Destination(run with {Room=start},1,1));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(run,0,1));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.OrderedRooms(definition with {Rooms=[start,next,next]}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.OrderedRooms(definition with {Rooms=[start with {MapId=999},next]}));
        Check.True(ordered==LocalDungeonNavigation.OrderedRooms(definition),"Repeated lookups should reuse the validated immutable room array");
        Check.Equal((ushort)402,LocalDungeonNavigation.ActorBase(run));
        var actors=Enumerable.Repeat(new LocalDungeonMonster(1,5,0),255).ToImmutableArray();
        var tooMany=Enumerable.Range(0,256).Select(i=>new LocalDungeonRoom((byte)i,0,(uint)(i+1),actors)).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.OrderedRooms(new(3,1,0,255,0,tooMany[0]){Rooms=tooMany}));
        return Task.CompletedTask;
    }
    private static async Task CachedRoomLoop()
    {
        var start=new LocalDungeonRoom(0,1,58548,[]);
        var next=new LocalDungeonRoom(1,1,76126,[]);
        await using var f=await Fixture.Create(catalog:new EmptyNavigationCatalog(new(3,1,0,1,1,start){Rooms=[start,next]}));
        using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANCACHE",2);
        await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
        await LocalEntryTests.Send(socket,16,EntryBody(),21);await EntryReplies(socket,21,id,0);
        Check.True(f.Owner.Snapshot.Get<LocalDungeonState>()!.InitializedRooms.IsEmpty);
        await LocalEntryTests.Send(socket,37,new byte[8],22);await Until(socket,0,3);
        var first=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.True(first.InitializedRooms.Contains((0,1)));
        await Move(1,1,23,true);await LocalEntryTests.Send(socket,37,new byte[8],24);await Until(socket,0,3);
        var second=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(2,second.InitializedRooms.Count);
        await Move(0,1,25,false);await LocalEntryTests.Send(socket,37,new byte[8],26);await Until(socket,0,3);
        await Move(1,1,27,false);await LocalEntryTests.Send(socket,37,new byte[8],28);await Until(socket,0,3);
        var restored=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(first.RunId,restored.RunId);Check.Equal(first.Seed,restored.Seed);Check.Equal(2,restored.InitializedRooms.Count);
        Check.Equal((ushort)2,f.Account.Selected!.Area);
        async Task Move(byte x,byte y,ushort sequence,bool create)
        {
            var body=new byte[100];body[0]=x;body[1]=y;await LocalEntryTests.Send(socket,45,body,sequence);
            await LocalEntryTests.ReadExpected(socket,1,45,sequence);var map=await LocalEntryTests.ReadExpected(socket,0,29,sequence);
            Check.Equal(x,map.Body[0]);Check.Equal(y,map.Body[1]);Check.Equal(create?(byte)1:(byte)0,map.Body[13]);
            if(create){Check.Equal((byte)0,map.Body[18]);Check.Equal(23,map.Body.Length);}
            else {Check.Bytes([0,255],map.Body[14..]);Check.Equal(16,map.Body.Length);}
            await LocalEntryTests.ReadExpected(socket,0,36,sequence);
        }
    }
    private static Task ActorHighWater()
    {
        Guid owner=Guid.NewGuid();var start=new LocalDungeonRoom(0,0,1,[new(1,5,0),new(2,5,0)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,start);
        var first=new LocalDungeonActorSpace(owner).Reserve(owner,definition);Check.Equal((ushort)402,first.First);Check.Equal(404,first.Next.NextActor);
        var second=first.Next.Reserve(owner,definition);Check.Equal((ushort)404,second.First);Check.Equal(406,second.Next.NextActor);
        Check.Throws<InvalidDataException>(()=>second.Next.Reserve(Guid.NewGuid(),definition));
        Check.Throws<InvalidDataException>(()=>new LocalDungeonActorSpace(owner,65534).Reserve(owner,definition));
        var last=new LocalDungeonActorSpace(owner,65533).Reserve(owner,definition);Check.Equal((ushort)65533,last.First);Check.Equal(65535,last.Next.NextActor);
        Check.Throws<InvalidDataException>(()=>last.Next.Reserve(owner,definition));
        var empty=definition with {Start=start with {Monsters=[]}};
        Check.Throws<InvalidDataException>(()=>last.Next.Reserve(owner,empty));
        Check.Equal(403,new LocalDungeonActorSpace(owner).Reserve(owner,empty).Next.NextActor);
        var passiveStart=start with {PassiveObjectCodes=[0,401,402,404,404,ushort.MaxValue,uint.MaxValue]};
        var passiveNext=new LocalDungeonRoom(1,0,2,[]){Companions=[new(2012,5,5,0)],PassiveObjectCodes=[406]};
        var collision=definition with {Start=passiveStart,Rooms=[passiveStart,passiveNext]};
        var safe=new LocalDungeonActorSpace(owner).Reserve(owner,collision);
        Check.Equal((ushort)407,safe.First);Check.Equal(410,safe.Next.NextActor);
        Check.Equal((ushort)410,safe.Next.Reserve(owner,collision).First);
        var edge=definition with {Start=start with {PassiveObjectCodes=[65534]}};
        Check.Throws<InvalidDataException>(()=>new LocalDungeonActorSpace(owner,65533).Reserve(owner,edge));
        // A code at the exclusive end does not consume the preceding free range.
        Check.Equal((ushort)65532,new LocalDungeonActorSpace(owner,65532).Reserve(owner,edge).First);
        return Task.CompletedTask;
    }
    private static async Task ActorHighWaterLoop()
    {
        RollbackAssetsStore? failing=null;
        await using var f=await Fixture.Create(templates:new InitializedTemplates(),assetsFactory:s=>failing=new(s));
        using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANRANGES",2);
        await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
        var before=f.Account;failing!.FailNextCommit=true;
        await LocalEntryTests.Send(socket,16,EntryBody(),21);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,21)).Body);
        Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
        Check.Equal(LocalDungeonPhase.Selecting,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        var durable=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.Equal(before.Selected!.Revision,durable.Selected!.Revision);Check.Equal((ushort)156,durable.Selected.Gameplay.Progression.Fatigue);
        await LocalEntryTests.Send(socket,16,EntryBody(),22);await EntryReplies(socket,22,id);
        var first=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal((ushort)402,first.ActorFirst);
        Check.Equal(404,f.Owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
        await LocalEntryTests.Send(socket,16,EntryBody(),23);await LocalEntryTests.ReadExpected(socket,1,16,23);
        Check.Equal(404,f.Owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
        await LocalEntryTests.Send(socket,37,new byte[8],24);await Until(socket,0,3);
        await LocalEntryTests.Send(socket,7,[],25);await LocalEntryTests.ReadExpected(socket,1,7,25);await LocalEntryTests.ReadExpected(socket,0,2,25);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(404,f.Owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
        await Ready(socket,30);await EntranceReady(socket,id);await Selector(socket,40);
        await LocalEntryTests.Send(socket,16,EntryBody(),41);await EntryReplies(socket,41,id,actorBase:404);
        var second=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(first.RunId!=second.RunId);Check.Equal((ushort)404,second.ActorFirst);
        Check.Equal(406,f.Owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
        Check.Equal((ushort)154,f.Account.Selected!.Gameplay.Progression.Fatigue);
    }
    private sealed class InitializedTemplates(ushort fatigue=156,long fatigueDay=0) : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>new LocalEntryTests.SyntheticTemplates().Get(job) is {} template
            ? template with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Progression=LocalProgressionState.Empty with {Hp=100,Mp=80,Fatigue=fatigue,FatigueDay=fatigueDay}}} : null;
    }
    private sealed class RollbackAssetsStore(SqliteStateStore store) : ILocalAssetsStore
    {
        public bool FailNextCommit {get;set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>store.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>store.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await store.PrepareGameplayChangeAsync(expected,before,character,next,token);
            if(!FailNextCommit)return write;FailNextCommit=false;return new RolledBackWrite(write);
        }
        private sealed class RolledBackWrite(IPreparedLocalAssetsWrite write) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit(){write.Dispose();throw new LocalEntryPersistenceException("SyntheticKnownRollback",new IOException("Injected after proved rollback"));}
            public void Dispose()=>write.Dispose();
        }
    }
    private static async Task EntryLoop()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANLOOP",2);
        await Ready(socket,3);await LocalEntryTests.Send(socket,15,new byte[4],10);
        Check.Bytes([0,4],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
        await EntranceReady(socket,id);
        var before=f.Account;await Selector(socket,20);
        await LocalEntryTests.Send(socket,16,EntryBody(99),21);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,21)).Body);
        await LocalEntryTests.Send(socket,16,EntryBody(),22);
        await EntryReplies(socket,22,id);uint seed=f.Owner.Snapshot.Get<LocalDungeonState>()!.Seed;
        Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,16,EntryBody(),23);
        Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,23)).Body);
        await LocalEntryTests.Send(socket,120,[],24);await LocalEntryTests.ReadExpected(socket,1,120,24);
        Check.Equal(seed,f.Owner.Snapshot.Get<LocalDungeonState>()!.Seed);
        await LocalEntryTests.Send(socket,37,new byte[8],25);
        await LocalEntryTests.ReadExpected(socket,1,37,25);Check.Equal(91,(await LocalEntryTests.ReadExpected(socket,0,37,25)).Body.Length);
        foreach(ushort opcode in new ushort[]{30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,opcode,25);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,37,new byte[16],26);await LocalEntryTests.ReadExpected(socket,1,37,26);
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(999,300),27);
        await LocalEntryTests.Send(socket,120,[],28);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,28)).Body);
        Check.Equal(before.Selected,f.Account.Selected);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(durable.Selected is not null);
        Check.Equal(before.Selected! with { Stats=durable.Selected!.Stats },durable.Selected);
        Check.True(before.Selected.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(durable.Selected.Stats.Values.OrderBy(x=>x.Key)));
        Check.Equal((ushort)2,durable.Selected.Area);
    }
    private static async Task FatigueRejection()
    {
        // Day0 is an exhausted uninitialized day, not a daily reset grant.
        foreach(long day in new[]{0L,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow.AddDays(-1))})
        {
            await using var f=await Fixture.Create(templates:new InitializedTemplates(0,day),assetsFactory:s=>s);
            using var socket=await f.Open();await LocalEntryTests.List(socket);
            ushort id=await LocalEntryTests.Create(socket,"GRANFATIGUE",2);
            await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
            var before=f.Account;var selector=f.Owner.Snapshot.Get<LocalDungeonState>()!;
            if(day!=0)
            {
                await LocalEntryTests.Send(socket,16,EntryBody(),21);await EntryReplies(socket,21,id);
                Check.Equal((ushort)155,f.Account.Selected!.Gameplay.Progression.Fatigue);
                Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                continue;
            }
            for(ushort sequence=21;sequence<=22;sequence++)
            {
                await LocalEntryTests.Send(socket,16,EntryBody(),sequence);
                Check.Bytes([0,22,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,sequence)).Body);
                Check.Equal(selector,f.Owner.Snapshot.Get<LocalDungeonState>()!);
                Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
            }
            // Another rejection must not be mislabeled as fatigue exhaustion.
            byte[] invalid=EntryBody();invalid[5]=1;
            await LocalEntryTests.Send(socket,16,invalid,23);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,23)).Body);
            await LocalEntryTests.Send(socket,15,[3,0,0,0],24);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,24)).Body);
            Check.True(LocalAssetsRules.SameAccountFacts(before,f.Account));
            var durable=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
            Check.Equal(before.Selected!.Revision,durable.Selected!.Revision);
            Check.Equal((ushort)0,durable.Selected.Gameplay.Progression.Fatigue);
        }
    }
    private static async Task SelectorContinuation()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANTARGET",2);
        await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
        var account=f.Account;var selector=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        await LocalEntryTests.Send(socket,15,[99,0,0,0],21);
        Check.Bytes([0,4],(await LocalEntryTests.ReadExpected(socket,1,15,21)).Body);
        Check.Equal(selector,f.Owner.Snapshot.Get<LocalDungeonState>()!);
        // Independent synthetic settings shape; the native helper sends target15,
        // settings197 and entry16 without waiting for the target ACK.
        byte[] settings=new byte[376];BinaryPrimitives.WriteUInt32LittleEndian(settings,372);
        byte[] batch=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,15,22,[3,0,0,0])
            .Concat(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,197,23,settings))
            .Concat(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,16,24,EntryBody())).ToArray();
        await CounterTests.Write(socket,batch);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,22)).Body);
        // Exact next-frame order proves no second fatigue/permission/selector
        // notification or synthetic settings ACK precedes the true entry.
        await EntryReplies(socket,24,id);
        // Settings197 commits its 372-byte snapshot before entry16. Entry must
        // preserve every other account/character fact, including revisions.
        Check.True(LocalAssetsRules.SameAccountFacts(account with
            {GameOptions=ImmutableArray.CreateRange(settings.AsSpan(4).ToArray())},f.Account));
        var stored=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Bytes(settings.AsSpan(4).ToArray(),stored.GameOptions.ToArray());
        Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,37,new byte[8],25);await Until(socket,0,3);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
    }
    private static async Task OrdinaryQuestHintLoop()
    {
        // Independent C16 field vector: ordinary dungeon3, quest preference3146.
        // This basic fixture uses synthetic resources, not an original capture replay.
        byte[] body=Convert.FromHexString("030000000000000000FFFF00000000004A0C000000");
        Check.Equal(21,body.Length);Check.Equal(3146U,RequestParser.Enter(body).QuestHint);
        Check.True(LocalDungeonPackets.NormalOptions(RequestParser.Enter(body)));
        var catalog=new QuestHintCatalog();var quests=HintQuests();
        await using var f=await Fixture.Create(catalog:catalog,templates:new InitializedTemplates(),assetsFactory:s=>s,quests:quests);
        using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANHINT",2);
        await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
        var before=f.Account;Check.True(before.Selected!.Gameplay.Quests.Active.IsEmpty);
        byte[] wrongDungeon=body.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(wrongDungeon,99);
        byte[] wrongOptions=body.ToArray();wrongOptions[4]=1;
        foreach(var input in new[]{(wrongDungeon,(ushort)21),(wrongOptions,(ushort)22)})
        {
            await LocalEntryTests.Send(socket,16,input.Item1,input.Item2);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,input.Item2)).Body);
            Check.Equal(LocalDungeonPhase.Selecting,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(before,f.Account);
            // A supported nonzero difficulty now needs the frozen definition
            // before rejection; this catalog lookup does not publish a run.
            Check.Equal(input.Item2==21?0:1,catalog.Selections.Count);
        }
        // C120 is an ordered barrier for C35, which has no success ACK.
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(1100,260),23);
        await LocalEntryTests.Send(socket,120,[],24);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,24)).Body);
        var moved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal((ushort)1100,moved.Selected!.X);Check.Equal((ushort)260,moved.Selected.Y);
        Check.Equal(before.Selected.Revision+1,moved.Selected.Revision);
        Check.Equal(before.Selected.Gameplay.Progression.Fatigue,moved.Selected.Gameplay.Progression.Fatigue);
        await Selector(socket,25);await LocalEntryTests.Send(socket,16,body,26);await EntryReplies(socket,26,id);
        var selected=catalog.Selections.Last();Check.Equal(0U,selected.Hint);Check.True(selected.Eligible.IsEmpty);
        var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal((byte)0,run.Definition!.MazeIndex);Check.True(run.Definition.QuestConnections.IsEmpty);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.True(f.Account.Selected.Gameplay.Quests.Cleared.IsEmpty);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(moved.Selected.Revision+1,durable.Selected!.Revision);
        Check.Equal((ushort)155,durable.Selected.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)1100,durable.Selected.X);Check.Equal((ushort)260,durable.Selected.Y);
        Check.True(durable.Selected.Gameplay.Quests.Active.IsEmpty);Check.True(durable.Selected.Gameplay.Quests.Cleared.IsEmpty);
        await LocalEntryTests.Send(socket,37,new byte[8],27);await Until(socket,0,3);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
    }
    private static LocalGameplayRulesTests.QuestCatalog HintQuests()
    {
        string text=LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n3 -1\n[/dungeon info]\n";
        // Synthetic tasks100/101 test preference order, without attributing a
        // maze connection to the unrelated native quest3146.
        return new(LocalQuestCatalog.Parse(100,text),LocalQuestCatalog.Parse(101,text),
            LocalQuestCatalog.Parse(4000,text.Replace("3 -1","99 -1",StringComparison.Ordinal)));
    }
    private static async Task QuestHintQualification()
    {
        string file=Path.Combine(Program.Work,"gran-hint-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareCreateAsync(account,"HINTQUAL",new InitializedTemplates().Get(0)!,1,default))
        {write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        var character=account.Selected! with {Town=38,Area=2,X=1085,Y=249,Revision=checked(account.Selected!.Revision+1)};
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=character,Characters=[character]},false,default))
        {write.Commit();account=write.Proposed;}
        Check.Equal(LocalEntryPhase.TownReady,account.Phase);Check.Equal((ushort)38,account.Selected!.Town);
        Check.Equal((ushort)2,account.Selected.Area);
        var assets=await store.ReadAssetsAsync(account,default);var quests=HintQuests();var catalog=new QuestHintCatalog();
        var executor=new LocalDungeonExecutor(store,Routes(),catalog,new FoundationExecutor(),store,quests);var run=LocalDungeonState.Empty;
        var selector=(LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(0),Context(),default)).Outcome!;
        Check.True(selector.Result==LocalDungeonStatus.SelectorOpened,$"Expected SelectorOpened, got {selector.Result}: {selector.Reason}");run=selector.Run;
        // Independent domain inputs cover both absent sentinels and the native U16 range boundary.
        foreach(uint hint in new[]{0U,uint.MaxValue,3146U,65535U})
            await Enter(hint,LocalDungeonStatus.EntryStarted,0,58548,0,[]);
        await Enter(65536,LocalDungeonStatus.Rejected,0,0,null,[]);
        var first=LocalQuestsRules.Accept(account.Selected!,assets,quests.Get(100)!,quests);
        var both=LocalQuestsRules.Accept(first,assets,quests.Get(101)!,quests);await SaveQuests(both.Gameplay.Quests);
        await Enter(101,LocalDungeonStatus.EntryStarted,2,76122,101,[100,101]);
        await Enter(100,LocalDungeonStatus.EntryStarted,1,76121,100,[100,101]);
        await Enter(3146,LocalDungeonStatus.EntryStarted,1,76121,0,[100,101]);
        await SaveQuests(LocalQuestsRules.MarkCompleted(both,quests.Get(101)!).Gameplay.Quests);
        await Enter(101,LocalDungeonStatus.EntryStarted,1,76121,0,[100]);
        var other=LocalQuestsRules.Accept(account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=LocalQuestState.Empty}},
            assets,quests.Get(4000)!,quests);await SaveQuests(other.Gameplay.Quests);
        await Enter(4000,LocalDungeonStatus.EntryStarted,0,58548,0,[]);
        // An unqualified catalog branch must still be rejected after the hint is discarded.
        catalog.ForcedDefinition=catalog.SecondBranch;
        await Enter(3146,LocalDungeonStatus.Rejected,0,0,0,[]);
        catalog.ForcedDefinition=catalog.Ordinary with {Id=99};
        await Enter(3146,LocalDungeonStatus.Rejected,0,0,0,[]);
        catalog.ForcedDefinition=null;catalog.RejectSelection=true;
        await Enter(3146,LocalDungeonStatus.Rejected,0,0,0,[]);

        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
                .Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        async Task SaveQuests(LocalQuestState state)
        {
            var next=account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=state}};
            using var write=await store.PrepareGameplayChangeAsync(account,assets,next,assets,default);write.Commit();
            account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        async Task Enter(uint hint,LocalDungeonStatus expected,byte maze,uint map,uint? passedHint,ImmutableArray<ushort> eligible)
        {
            var before=account;var beforeAssets=assets;int calls=catalog.Selections.Count;
            var effect=await executor.ExecuteAsync(new LocalDungeonEnterCommand(3,true,hint),Context(),default);
            using var prepared=effect.Prepared;var publication=prepared?.Success??effect;
            Check.True(prepared?.Commit() is null);var outcome=(LocalDungeonOutcome)publication.Outcome!;
            Check.Equal(expected,outcome.Result);
            if(passedHint is {} value)
            {Check.Equal(calls+1,catalog.Selections.Count);Check.Equal(value,catalog.Selections[^1].Hint);Check.True(eligible.SequenceEqual(catalog.Selections[^1].Eligible));}
            else Check.Equal(calls,catalog.Selections.Count);
            if(expected==LocalDungeonStatus.EntryStarted)
            {
                Check.True(prepared is not null);Check.Equal(maze,outcome.Run.Definition!.MazeIndex);Check.Equal(map,outcome.Run.Definition.Start.MapId);
                account=outcome.Account;assets=outcome.Assets!;Check.Equal(before.Selected!.Revision+1,account.Selected!.Revision);
            }
            else
            {Check.True(prepared is null);Check.True(!outcome.Apply);Check.Equal(run,outcome.Run);Check.Equal(before,outcome.Account);Check.Equal(beforeAssets,assets);}
            var durable=await new SqliteStateStore(file).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            var durableAssets=await new SqliteStateStore(file).ReadAssetsAsync(durable,default);
            Check.Equal(account.Selected!.Revision,durable.Selected!.Revision);
            Check.Equal(account.Selected.Gameplay.Progression.Fatigue,durable.Selected.Gameplay.Progression.Fatigue);
            Check.True(before.Selected!.Gameplay.Quests.Active.Keys.Order().SequenceEqual(durable.Selected.Gameplay.Quests.Active.Keys.Order()));
            Check.True(before.Selected.Gameplay.Quests.Cleared.OrderBy(row=>row.Key).SequenceEqual(durable.Selected.Gameplay.Quests.Cleared.OrderBy(row=>row.Key)));
            Check.Equal(assets.Revision,durableAssets.Revision);Check.Equal(beforeAssets.Receipts.Count,durableAssets.Receipts.Count);
        }
    }
    private static async Task Replacement()
    {
        await using var f=await Fixture.Create();using var old=await f.Open();
        await LocalEntryTests.List(old);ushort id=await LocalEntryTests.Create(old,"GRANOWNER",2);await Ready(old,3);
        await EntranceReady(old,id);await Selector(old,20);
        using var replacement=await f.Open();await LocalEntryTests.List(replacement);await Ready(replacement,30);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(f.Owner.Snapshot.Get<LocalDungeonActorSpace>() is null);
        await LocalEntryTests.Send(replacement,16,EntryBody(),34);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(replacement,1,16,34)).Body);
        await EntranceReady(replacement,id);await Selector(replacement,35);await LocalEntryTests.Send(replacement,16,EntryBody(),36);await EntryReplies(replacement,36,id);
        Check.True(f.Owner.Snapshot.Active);
    }
    private static async Task Reconnect()
    {
        string folder=Path.Combine(Program.Work,"gran-restart-"+Guid.NewGuid().ToString("N"));ushort id;
        await using(var first=await Fixture.Create(folder:folder))
        {
            using(var s=await first.Open())
            {
                await LocalEntryTests.List(s);id=await LocalEntryTests.Create(s,"GRANRESTORE",2);await Ready(s,3);
                await EntranceReady(s,id);await Selector(s,20);await LocalEntryTests.Send(s,16,EntryBody(),21);await EntryReplies(s,21,id);
                await LocalEntryTests.Send(s,37,new byte[8],22);await Until(s,0,3);
                Check.Equal(LocalDungeonPhase.Ready,first.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            using var reconnect=await first.Open();await LocalEntryTests.List(reconnect);await Ready(reconnect,30);
            CheckHomeReturn(first.Account);
            Check.Equal(LocalDungeonPhase.Idle,first.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            await LocalEntryTests.Send(reconnect,16,EntryBody(),34);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(reconnect,1,16,34)).Body);
        }
        await using var restarted=await Fixture.Create(folder:folder);using var after=await restarted.Open();
        await LocalEntryTests.List(after);await Ready(after,40);
        CheckHomeReturn(restarted.Account);
        Check.Equal(LocalDungeonPhase.Idle,restarted.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await EntranceReady(after,id);await Selector(after,44);await LocalEntryTests.Send(after,16,EntryBody(),45);await EntryReplies(after,45,id);
        static void CheckHomeReturn(LocalAccountSnapshot account)
        {
            Check.Equal((ushort)1,account.Selected!.Area);Check.Equal((ushort)450,account.Selected.X);
            Check.Equal((ushort)2,account.Selected.RoomReturnPoint!.Area);Check.Equal((ushort)1085,account.Selected.RoomReturnPoint.X);
        }
    }
    private static async Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var p=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalDungeonCatalog(p);
        Check.True(catalog.Available(2,1).Contains(3));Check.True(!catalog.Available(2,1).Contains(5));
        Check.True(catalog.Available(1,100).IsEmpty);Check.True(catalog.Get(2,5,1) is null);
        var d=catalog.Get(2,3,1)!;Check.Equal((byte)1,d.MinimumLevel);Check.Equal((byte)0,d.MazeIndex);
        Check.Equal(58548U,d.Start.MapId);Check.Equal((byte)0,d.Start.X);Check.Equal((byte)1,d.Start.Y);
        Check.True(d.Start.Monsters.Length>0);Check.True(d.Start.Monsters.All(m=>m.Level==5));
        DungeonDropResourceTests.ActualResources(p,new LocalPvfItemTemplates(p),catalog);
        DungeonCommerceTests.ActualResources(p,catalog);
        LocalDungeonCardRewardCatalogTests.ActualResources(p);
        LocalDungeonPaidCardRewardCatalogTests.ActualResources(p,new LocalPvfItemTemplates(p),catalog);
        var routes=new LocalTownRoutes(p);routes.Prepare();var templates=new LocalCharacterTemplates(p);templates.Prepare();
        await using var f=await Fixture.Create(routes,catalog,templates);using var s=await f.Open();
        await LocalEntryTests.List(s);ushort id=await LocalEntryTests.Create(s,"ACTUALGRAN",2);await Ready(s,3);
        await EntranceReady(s,id);await Selector(s,20);await LocalEntryTests.Send(s,16,EntryBody(),21);
        await EntryReplies(s,21,id,checked((byte)d.Start.Monsters.Length));
        await LocalEntryTests.Send(s,37,new byte[8],22);await Until(s,0,3);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
    }
    // Called by the Full host-resource case with its already open provider.
    public static void ActualQuestMaze(PvfResourceProvider provider,LocalCharacter character,
        ILocalQuestCatalog? questCatalog=null,ILocalDungeonExperienceCatalog? experience=null)
    {
        var catalog=new LocalDungeonCatalog(provider);questCatalog??=new LocalQuestCatalog(provider);
        var quest=questCatalog.Get(3145)??throw new InvalidDataException("Actual first dungeon quest is missing");
        Check.Equal(LocalQuestKind.ClearMap,quest.Kind);Check.Equal(76126,quest.Data[0]);Check.True(quest.DestinationDungeons.Contains(3));
        var fresh=character with {Level=1,Gameplay=character.Gameplay with {Initialized=true,Quests=LocalQuestState.Empty,
            Progression=character.Gameplay.Progression with {GrowType=0,Hp=100,Mp=80}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,fresh.Id,fresh.Revision,[]);
        var accepted=LocalQuestsRules.Accept(fresh,assets,quest,questCatalog);
        var ordinary=catalog.GetForCharacter(2,3,fresh,0,[])!;
        Check.Equal((byte)0,ordinary.MazeIndex);Check.Equal(58548U,ordinary.Start.MapId);
        Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(2,3,fresh,3145,[]));
        var task=catalog.GetForCharacter(2,3,accepted,3145,[3145])!;
        var automatic=catalog.GetForCharacter(2,3,accepted,0,[3145])!;
        Check.Equal(task,automatic);Check.Equal((byte)1,task.MazeIndex);Check.Equal(76121U,task.Start.MapId);
        Check.True(task.QuestConnections.Contains(3145));Check.Equal((byte)4,task.BossX);Check.Equal((byte)0,task.BossY);
        var boss=task.Rooms.Single(room=>room.X==task.BossX&&room.Y==task.BossY);
        Check.Equal(76126U,boss.MapId);Check.True(!boss.MapAliases.Contains(58553));
        Check.True(boss.Monsters.Any(monster=>monster.Type==3&&monster.BlocksRoom));
        Check.Equal(64,task.ResourceHash.Length);Check.Equal(1m,task.ExperienceMultiplier);
        if(experience is not null)
        {
            Check.Equal(64,experience.Hash.Length);
            foreach(var monster in boss.Monsters.Where(monster=>monster.BlocksRoom))
                Check.True(experience.Reward(monster.Level,fresh.Level,monster.Type,task.ExperienceMultiplier)>0);
        }
        // Reuse the caller's open provider and explicitly prepare both children
        // needed by this continuation chain.
        var chapterCatalog=new LocalQuestCatalog(provider);Check.Equal(5,chapterCatalog.Prepare([3145,4873,3146,3157,3054]));
        var chapter=chapterCatalog.Get(3146)??throw new InvalidDataException("Actual chapter quest is missing");
        var passive=chapterCatalog.Get(3157)??throw new InvalidDataException("Actual passive-object child is missing");
        var terminal=chapterCatalog.Get(3054)??throw new InvalidDataException("Actual terminal map child is missing");
        Check.Equal(LocalQuestKind.QuestClear,chapter.Kind);Check.True(chapter.Children.SequenceEqual(new ushort[]{3157,3054}));
        Check.Equal((ushort)4873,chapter.Required.Single().Single());
        Check.Equal(LocalQuestKind.HuntEnemy,passive.Kind);Check.True(passive.Data.SequenceEqual(new[]{3,-1,13099,3,1}));
        Check.Equal(LocalQuestKind.ClearMap,terminal.Kind);Check.Equal(76136,terminal.Data.Single());
        foreach(var objective in new[]{chapter,passive,terminal})Check.Equal(3,objective.DestinationDungeons.Single());
        Check.Equal((ushort)3146,passive.Parent);Check.Equal((ushort)3146,terminal.Parent);
        var continuation=fresh with {Level=3,Gameplay=fresh.Gameplay with {Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3145,1).Add(4873,1)}}};
        continuation=LocalQuestsRules.Accept(continuation,assets,chapter,chapterCatalog);
        continuation=LocalQuestsRules.Accept(continuation,assets,passive,chapterCatalog);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(continuation,assets,terminal,chapterCatalog));
        var next=catalog.GetForCharacter(2,3,continuation,3146,[3146,3157])!;
        Check.Equal(next,catalog.GetForCharacter(2,3,continuation,0,[3146,3157])!);
        Check.Equal((byte)2,next.MazeIndex);Check.Equal(76131U,next.Start.MapId);
        Check.True(next.QuestConnections.SetEquals(new ushort[]{3146}));Check.Equal(6,next.Rooms.Length);
        Check.True(next.Start.PassiveObjectCodes.Take(4).SequenceEqual(new uint[]{3,4,109006903,109006903}));
        Check.Equal(1,next.Start.PassiveObjectCodes.Count(code=>code==13099));
        Check.True(next.Start.PassiveObjectCodes.Count(code=>code==245)>1);
        Check.Equal(76136U,next.Rooms.Single(room=>room.X==next.BossX&&room.Y==next.BossY).MapId);
        Check.True(!next.Rooms.Any(room=>room.MapAliases.Contains(58553)));
    }
    private static byte[] EntryBody(uint id=3)
    {var b=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(b,id);b[9]=255;b[10]=255;return b;}
    private static async Task Ready(Socket s,ushort sequence)
    {
        await LocalEntryTests.Send(s,4,[0,0],sequence);await LocalEntryTests.ReadExpected(s,1,4,sequence);await LocalEntryTests.ReadExpected(s,0,1378,sequence);
        await LocalEntryTests.Send(s,120,[],++sequence);await Until(s,0,24);
        await LocalEntryTests.Send(s,120,[],++sequence);await LocalEntryTests.ReadExpected(s,1,120,sequence);await LocalEntryTests.ReadExpected(s,0,2,sequence);
    }
    private static async Task EntranceReady(Socket s,ushort id)
    {
        await LocalEntryTests.Send(s,1418,[],11);await LocalEntryTests.ReadExpected(s,1,1418,11);
        await LocalEntryTests.ReadExpected(s,0,23,11);var returned=await LocalEntryTests.ReadExpected(s,0,24,11);
        Check.Equal((byte)38,returned.Body[0]);
        if(returned.Body[1]==2)
        {Check.Equal((ushort)1085,BinaryPrimitives.ReadUInt16LittleEndian(returned.Body.AsSpan(6)));return;}
        Check.Equal((byte)0,returned.Body[1]);
        // Source-observed failure fields, encoded as an independent synthetic request; not a raw capture.
        var b=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(b,38);b[4]=2;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(5),1085);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7),249);
        b[9]=5;BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(10),38);
        await LocalEntryTests.Send(s,36,b,12);var area=await LocalEntryTests.ReadExpected(s,0,23,12);
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(area.Body));Check.Equal((byte)2,area.Body[6]);await LocalEntryTests.ReadExpected(s,0,24,12);
    }
    private static async Task Selector(Socket s,ushort seq)
    {
        await LocalEntryTests.Send(s,15,new byte[4],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(s,1,15,seq)).Body);
        await LocalEntryTests.ReadExpected(s,0,36,seq);Check.Bytes([1,0,3,0,0,0,1],(await LocalEntryTests.ReadExpected(s,0,5,seq)).Body);
        Check.Equal(47,(await LocalEntryTests.ReadExpected(s,0,27,seq)).Body.Length);
    }
    private static async Task EntryReplies(Socket s,ushort seq,ushort actor,byte monsterCount=2,ushort actorBase=402)
    {
        foreach(var pair in new (byte Class,ushort Op)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
        {
            var p=await LocalEntryTests.ReadExpected(s,pair.Class,pair.Op,seq);
            if(pair.Op==28){Check.Equal(36,p.Body.Length);Check.Equal(3U,BinaryPrimitives.ReadUInt32LittleEndian(p.Body));}
            if(pair.Op==29){Check.Equal(58548U,BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14)));Check.Equal(monsterCount,p.Body[18]);Check.Equal(23+21*monsterCount,p.Body.Length);
                if(monsterCount>0)Check.Equal(actorBase,BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(25)));}
            if(pair.Class==1)Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],p.Body);
        }
    }
    private static async Task Until(Socket s,byte cls,ushort op)
    {for(int i=0;i<20;i++){var p=await LocalEntryTests.Read(s);if(p.Class==cls && p.Opcode==op)return;}throw new InvalidOperationException("Expected packet was not received");}
    private sealed class SyntheticCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2 && level>=1 ? [3U] : [];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)
            ? new(3,1,0,3,0,new(0,1,58548,[new(1,5,0),new(2,5,3)])) : null;
    }
    private sealed class EmptyNavigationCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2&&level>=1?[definition.Id]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)?definition:null;
    }
    private sealed class QuestHintCatalog : ILocalDungeonCatalog
    {
        public List<(uint Hint,ImmutableArray<ushort> Eligible)> Selections {get;}=[];
        public LocalDungeonDefinition Ordinary {get;}=new(3,1,0,3,0,new(0,1,58548,[new(1,5,0),new(2,5,3)]));
        public LocalDungeonDefinition FirstBranch {get;}=new(3,1,1,0,1,new(0,1,76121,[])){QuestConnections=[100]};
        public LocalDungeonDefinition SecondBranch {get;}=new(3,1,2,0,1,new(0,1,76122,[])){QuestConnections=[101]};
        public LocalDungeonDefinition? ForcedDefinition {get;set;}
        public bool RejectSelection {get;set;}
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2&&level>=1?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)?Ordinary:null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
        {
            Selections.Add((questHint,eligibleQuests));
            if(RejectSelection)throw new InvalidDataException("Synthetic catalog refuses this maze");
            if(ForcedDefinition is not null)return ForcedDefinition;
            if(Get(gate,id,character.Level) is null)return null;
            if(questHint==101&&eligibleQuests.Contains(101))return SecondBranch;
            if(eligibleQuests.Contains(100))return FirstBranch;
            return eligibleQuests.Contains(101)?SecondBranch:Ordinary;
        }
    }
    internal sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Module {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];
        public GameSession Owner=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(ILocalTownRoutes? routes=null,ILocalDungeonCatalog? catalog=null,
            ILocalCharacterTemplates? templates=null,string? folder=null,Func<SqliteStateStore,ILocalAssetsStore>? assetsFactory=null,
            ILocalQuestCatalog? quests=null)
        {
            folder??=Path.Combine(Program.Work,"gran-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var store=new SqliteStateStore(Path.Combine(folder,"gran.db"));await store.InitializeLocalEntryAsync(default);
            var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));routes??=Routes();
            catalog??=new SyntheticCatalog();templates??=new LocalEntryTests.SyntheticTemplates();
            TcpServer? server=null;Fixture? fixture=null;
            var module=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n"),()=>server!.GamePort);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(module.Routes(),false),sink,NullLogger.Instance,
                ()=>{var session=new GameSession(8,new ChannelEntryExecutor(new LocalDungeonExecutor(store,routes,catalog,
                    new LocalEntryExecutor(store,templates,routes),assetsFactory?.Invoke(store),quests)));fixture!.Sessions.Add(session);return session;},module);
            fixture=new(){Store=store,Server=server,Module=module,Sink=sink};await server.StartAsync();return fixture;
        }
        public async Task<Socket> Open()
        {var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await s.ConnectAsync(IPAddress.Loopback,Server.GamePort);await LocalEntryTests.ReadLogin(s,Server.GamePort);return s;}
        public async ValueTask DisposeAsync(){await Server.DisposeAsync();Module.Dispose();await Sink.DisposeAsync();}
    }
}

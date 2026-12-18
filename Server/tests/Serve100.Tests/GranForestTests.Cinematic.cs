using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private static Task CinematicResources()
    {
        // Synthetic grammar matching the qualified pair, not a copied resource/capture.
        const string maze="[maze info]\n[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n"
            +"`map` 0 0 53480 `layered` 0 0 53501 `boss` 1 0 53481\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        string dungeon="[basis level]\n29\n"+maze+maze+maze;
        const string layer="[ai character]\n55423 1 2 0 `[character]` `[normal]` 0 0\n"
            +"2010 3 4 0 `[character]` `[normal]` 0 0\n[/ai character]\n";
        LocalDungeonDefinition Parse(string text)=>LocalDungeonCatalog.ParseDefinition(24,dungeon,
            id=>id==53501?text:"",_=>true,2,true,_=>true)!;
        var definition=Parse(layer);var scene=definition.Start.CinematicLayer!;
        Check.Equal(53501U,scene.MapId);Check.Equal(2,scene.Companions.Length);
        Check.True(scene.Monsters.IsEmpty&&scene.Companions.All(c=>!c.CreditsPlayerKills));
        Check.True(!definition.Start.MapAliases.Contains(53501));
        Check.True(definition.ResourceHash!=Parse(layer+"\n").ResourceHash);
        Check.Throws<InvalidDataException>(()=>Parse(layer+"[monster]\n1 1 0 0 0 0 1 1 `[fixed]` `[normal]`\n[/monster]\n"));
        Check.Throws<InvalidDataException>(()=>Parse(layer.Replace("`[character]`","`[monster]`",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Parse(layer.Replace("55423","55424",StringComparison.Ordinal)));
        const string terminal="[monster]\n107009972 1 0 392 693 0 1 1 `[fixed]` `[dummy]` `[boss]`\n[/monster]\n";
        string awakening="[basis level]\n100\n[maze info]\n[quest connection]\n0 6422 -1\n[size]\n2 1\n[greed]\n`BBEE`\n"
            +"[map specification]\n`map` 0 0 100000354 `map` 1 0 100000355 `layered` 1 0 100000442\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
        LocalDungeonDefinition Awakening(string text)=>LocalDungeonCatalog.ParseDefinition(100000194,awakening,
            id=>id==100000442?text:id==100000355?terminal:"",_=>true,0)!;
        var awakeningDefinition=Awakening(terminal);var terminalRoom=awakeningDefinition.Rooms.Single(r=>r.X==1);
        Check.True(LocalDungeonScriptTerminal.SharedAwakeningLayer(awakeningDefinition,terminalRoom));
        Check.True(awakeningDefinition.ResourceHash!=Awakening(terminal+"\n").ResourceHash);
        Check.Throws<InvalidDataException>(()=>Awakening(terminal.Replace("107009972","107009973",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Awakening(terminal+layer));
        Check.Throws<InvalidDataException>(()=>Awakening(terminal+terminal));
        Check.Throws<InvalidDataException>(()=>Awakening(terminal.Replace("`[dummy]` ","",StringComparison.Ordinal)));
        const string noireMaze="[maze info]\n[quest connection]\n0 3275 -1\n[size]\n6 1\n[greed]\n`BBBBBBBBBBEE`\n"
            +"[map specification]\n`map` 0 0 70162 `boss` 5 0 70168 `layered` 5 0 70171\n[/map specification]\n"
            +"[start map]\n0 0\n[/start map]\n[boss map]\n5 0\n[/boss map]\n";
        const string noireBase="[monster]\n70150 1 0 274 248 0 1 1 `[fixed]` `[dummy]` `[boss]`\n[/monster]\n";
        string noireLayer=noireBase.Replace("`[dummy]` ","",StringComparison.Ordinal)
            +"[ai character]\n6517 1 2 0 `[character]` `[normal]` 0 0\n[/ai character]\n";
        LocalDungeonDefinition Noire(string text)=>LocalDungeonCatalog.ParseDefinition(239,"[basis level]\n41\n"+noireMaze+noireMaze+noireMaze,
            id=>id==70171?text:id==70168?noireBase:"",_=>true,2,true,_=>true)!;
        var noire=Noire(noireLayer);Check.True(LocalNoireCinematic.SharedLayer(noire,noire.Rooms.Single(r=>r.MapId==70168)));
        Check.True(noire.ResourceHash!=Noire(noireLayer+"\n").ResourceHash);
        foreach(string bad in new[]{noireLayer.Replace("70150","70151",StringComparison.Ordinal),
            noireLayer.Replace("6517","6518",StringComparison.Ordinal),noireLayer+noireBase,noireBase,
            noireLayer.Replace("`[boss]`","`[dummy]` `[boss]`",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Noire(bad));
        // Quest3452 蘑菇庄园(156): the story start room carries two layered maps;
        // both must be accepted as one noncombat scene.
        const string mushroom="[basis level]\n57\n[maze info]\n[quest connection]\n0 3452 -1\n[size]\n2 5\n[greed]\n`BBBBBBBBBBBBBBBBBBBB`\n"
            +"[map specification]\n`map` 0 4 70193 `boss` 1 4 70201 `layered` 0 4 70202 70351\n[/map specification]\n"
            +"[start map]\n0 4\n[/start map]\n[boss map]\n1 4\n[/boss map]\n";
        const string mushroomLayerA="[passive object]\n52800 1 0 0\n15208 2 0 0\n[/passive object]\n[NPC]\n1000 `[left]` 0 0 0\n[/NPC]\n";
        const string mushroomLayerB="[passive object]\n839 1 0 0\n52800 2 0 0\n[/passive object]\n[NPC]\n1001 `[left]` 0 0 0\n[/NPC]\n";
        LocalDungeonDefinition Mushroom(string a,string b)=>LocalDungeonCatalog.ParseDefinition(156,mushroom+mushroom,
            id=>id==70202?a:id==70351?b:"",_=>true,1,true,_=>true)!;
        var mushroomDefinition=Mushroom(mushroomLayerA,mushroomLayerB);
        var mushroomLayer=mushroomDefinition.Start.CinematicLayer!;
        Check.Equal(70202U,mushroomLayer.MapId);Check.True(mushroomLayer.Monsters.IsEmpty);
        Check.True(mushroomLayer.PassiveObjectCodes.SequenceEqual(new uint[]{839,15208,52800}));
        Check.Equal(2,mushroomLayer.NpcTemplates.Count);
        Check.True(!mushroomDefinition.Start.MapAliases.Contains(70202)&&!mushroomDefinition.Start.MapAliases.Contains(70351));
        Check.True(mushroomDefinition.ResourceHash!=Mushroom(mushroomLayerA+"\n",mushroomLayerB).ResourceHash);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(156,mushroom.Replace("70351","70349")+mushroom.Replace("70351","70349"),
            id=>id==70202?mushroomLayerA:id==70351?mushroomLayerB:"",_=>true,1,true,_=>true));
        var start=definition.Start with {CinematicLayer=scene with {PassiveObjectCodes=[403]}};
        var guarded=definition with {Start=start,Rooms=[start,definition.Rooms[1]]};
        Guid owner=Guid.NewGuid();var allocation=new LocalDungeonActorSpace(owner).Reserve(owner,guarded);
        Check.Equal((ushort)404,allocation.First);Check.Equal(406,allocation.Next.NextActor);
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,2,[24],guarded){ActorFirst=404,Room=guarded.Rooms[1]};
        Check.Equal((ushort)406,LocalDungeonNavigation.ActorBase(run));
        foreach(int length in new[]{64,100})
        {
            byte[] body=new byte[length];body[0]=2;body[1]=2;body[10]=1;body[11]=0x9e;body[12]=0xd8;
            var parsed=LocalDungeonPackets.ReadMove(body);Check.Equal(((byte)2,(byte)2,true),parsed);
            body[10]=0;Check.True(!LocalDungeonPackets.ReadMove(body).Layer);
            body[10]=2;Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadMove(body));
        }
        return Task.CompletedTask;
    }

    private static async Task CinematicLoop()
    {
        var layer=new LocalDungeonRoom(0,1,53501,[],0)
            {Companions=[new(55423,29,5,0),new(2010,29,5,1)],PassiveObjectCodes=[402]};
        var start=new LocalDungeonRoom(0,1,58548,[]){CinematicLayer=layer};
        var next=new LocalDungeonRoom(1,1,76126,[]);
        await using var f=await Fixture.Create(catalog:new EmptyNavigationCatalog(new(3,1,0,1,1,start){Rooms=[start,next]}),
            templates:new InitializedTemplates(),assetsFactory:s=>s);
        using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANSCENE",2);
        await Ready(socket,3);await EntranceReady(socket,id);await Selector(socket,20);
        await LocalEntryTests.Send(socket,16,EntryBody(),21);await EntryReplies(socket,21,id,0);
        await Move(0,1,true,22,false); // Layer request before the base is loaded.
        await Loaded(23);var before=f.Owner.Snapshot.Get<LocalDungeonState>()!;var account=f.Account;
        Check.Equal((ushort)155,account.Selected!.Gameplay.Progression.Fatigue);
        await Move(1,1,true,24,false); // Coordinates cannot grant another room's scene.
        await Move(0,1,true,25,true,1,true);
        var entering=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(entering.InCinematicLayer&&entering.InitializedLayers.IsEmpty);
        await Move(0,1,true,25,false); // Repeat cannot advance the layer twice.
        await Loaded(26);
        var cinematic=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(1,cinematic.InitializedLayers.Count);Check.True(cinematic.ClearedRooms.IsEmpty);
        await Move(0,1,true,25,false); // Same sequence after load is still a repeat.
        await Move(1,1,false,27,false); // No ordinary exit from the cinematic.
        await Move(0,1,true,28,true,2,false);await Loaded(29);
        var restored=f.Owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(!restored.InCinematicLayer);Check.Equal(before.RunId,restored.RunId);
        Check.Equal(before.ActorFirst,restored.ActorFirst);Check.Equal(before.Seed,restored.Seed);
        Check.True(restored.DeadActors.IsEmpty&&restored.ClearedRooms.IsEmpty&&restored.GroundDrops.IsEmpty);
        Check.Equal(1,restored.Visited.Count);Check.Equal(1,restored.InitializedRooms.Count);Check.Equal(account,f.Account);
        Check.Equal(0,(await f.Store.ReadAssetsAsync(f.Account,default)).Receipts.Count);
        await Move(0,1,true,30,false); // One-shot cinematic cannot mint another layer/cache entry.
        await Move(0,1,false,31,false); // A no-op success would leave native pending set.
        await Move(1,1,false,32,true,0,true);await Loaded(33);
        Check.Equal(76126U,f.Owner.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        await Move(0,1,false,34,true,0,false);await Loaded(35);

        async Task Loaded(ushort sequence)
        {await LocalEntryTests.Send(socket,37,new byte[8],sequence);await Until(socket,0,3);}
        async Task Move(byte x,byte y,bool special,ushort sequence,bool accepted,byte mode=0,bool create=false)
        {
            var body=new byte[100];body[0]=x;body[1]=y;body[10]=special?(byte)1:(byte)0;
            await LocalEntryTests.Send(socket,45,body,sequence);
            Check.Bytes(accepted?[1]:[0,4,0],(await LocalEntryTests.ReadExpected(socket,1,45,sequence)).Body);
            if(!accepted)return;
            var map=(await LocalEntryTests.ReadExpected(socket,0,29,sequence)).Body;
            Check.Equal(mode,map[2]);Check.Equal(create?(byte)1:(byte)0,map[13]);
            if(mode==1)
            {
                Check.Equal(53501U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(14)));Check.Equal((byte)2,map[18]);
                Check.Equal((ushort)403,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(25)));
                Check.Equal((ushort)404,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(46)));
                Check.Equal(55423U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(27)));
                Check.Equal(2010U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(48)));
            }
            if(!create){Check.Equal(16,map.Length);Check.Bytes([0,255],map[14..]);}
            await LocalEntryTests.ReadExpected(socket,0,36,sequence);
        }
    }
}

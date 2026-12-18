using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task ActualSkyTowerOpeningResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        var definition=LocalDungeonCatalog.ParseDefinition(100000326,resources.ReadText(dungeons[100000326],1<<20),
            id=>resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),0,true,id=>aics.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters).Lookup)!;
        Check.True(definition.QuestConnections.SetEquals([12303]));
        Check.Equal(6,definition.Rooms.Length);Check.Equal((byte)100,definition.MinimumLevel);
        var room=definition.Start;
        Check.Equal(100001120U,room.MapId);Check.Equal((byte)0,room.X);Check.Equal((byte)1,room.Y);
        Check.Equal(11,room.Monsters.Length);
        Check.True(room.Monsters.Take(7).All(monster=>!monster.BlocksRoom));
        Check.True(room.Monsters.Skip(7).All(monster=>monster is {Code:109011684,Type:0,BlocksRoom:true}));
        var layer=room.CinematicLayer!;
        Check.Equal(100001121U,layer.MapId);
        Check.True(layer.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{109011598,109011599,109011600,109011598}));
        Check.True(layer.Monsters.All(monster=>monster is {Type:0,BlocksRoom:true,Dummy:false}));
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,185,[definition.Id],definition)
            {ActorFirst=402,Room=room};
        ushort first=LocalDungeonNavigation.ActorBase(run);
        Check.Equal(first+11,(int)LocalDungeonNavigation.SceneActorBase(run with {InCinematicLayer=true}));
        Check.Equal(first+11,(int)LocalDungeonNavigation.ActorBase(run with {Room=layer}));
        var allocated=new HashSet<ushort>();
        foreach(var current in definition.Rooms.Append(layer))
        {
            ushort offset=LocalDungeonNavigation.ActorBase(run with {Room=current});
            for(int index=0;index<current.Monsters.Length+current.Companions.Length;index++)
                Check.True(allocated.Add(checked((ushort)(offset+index))),"Opening layer actor overlaps another spawn");
        }
        string layerText=resources.ReadText(maps[100001121],1<<20);
        foreach(string invalid in new[]{layerText.Replace("`[fixed]`","`[fixed]` `[displayhuntdummy]`",StringComparison.Ordinal),
            layerText.Replace("[/monster]","999999 1 0 1 1 0 1 1 `[unsupported]` `[normal]`\n[/monster]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(100000326,resources.ReadText(dungeons[100000326],1<<20),
                id=>id==100001121?invalid:resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),0,true,id=>aics.ContainsKey(id),
                new LocalMonsterObjectTypes(resources,monsters).Lookup));
        return Task.CompletedTask;
    }

    private static async Task SkyTowerOpeningFlow()
    {
        uint[] friends=[109011616,109011617,109011615,109011618,109011619,109011620,109011000];
        var layer=new LocalDungeonRoom(0,1,100001121,[new(109011598,1,0),new(109011599,1,0),new(109011600,1,0),new(109011598,1,0)]);
        var opening=new LocalDungeonRoom(0,1,100001120,
            friends.Select(code=>new LocalDungeonMonster(code,1,0,false))
                .Concat(Enumerable.Repeat(new LocalDungeonMonster(109011684,1,0),4)).ToImmutableArray())
            {CinematicLayer=layer};
        LocalDungeonRoom Room(byte x,byte y,uint map)=>new(x,y,map,[new(109011598,1,0)]);
        var middle=Room(1,1,100001122);
        var bossRoom=new LocalDungeonRoom(0,0,100001127,[new(109011607,1,3)]);
        var definition=new LocalDungeonDefinition(100000326,1,0,0,0,opening)
            {Rooms=[opening,middle,Room(2,1,100001123),Room(2,0,100001124),Room(1,0,100001125),bossRoom],
                ResourceHash=new('A',64),QuestConnections=[12303],DisableDrops=true};
        await using var f=await Seed("sky-tower-opening",opening,dungeonId:definition.Id);
        f.Run=f.Run with {Definition=definition,Room=opening,Gate=185,Visited=[(0,1)],InitializedRooms=[(0,1)]};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(1,1))).Result);
        for(int index=7;index<10;index++)await Kill(f,checked((ushort)(first+index)));
        Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(new LocalDungeonMoveCommand(0,1){Layer=true,Sequence=31})).Result);
        Check.True(!f.Run.InCinematicLayer);
        await Kill(f,checked((ushort)(first+10)));
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(1,1))).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,31))).Result);
        ushort layerFirst=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.Equal(first+11,(int)layerFirst);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(layer,f.Run.Room!);Check.True(!f.Run.InCinematicLayer);
        Check.True(!f.Run.ClearedRooms.Contains((0,1))&&!f.Run.DungeonCleared);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(1,1))).Result);
        for(int index=7;index<11;index++)Check.True(f.Run.DeadActors.Contains(checked((ushort)(first+index))));
        var firstDeath=Death(layerFirst,f.Account.Selected!.Id);
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstDeath)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);Check.True(result.ExperienceAward>0);
        long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstDeath)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        for(int index=1;index<4;index++)await Kill(f,checked((ushort)(layerFirst+index)));
        Check.True(f.Run.ClearedRooms.Contains((0,1))&&!f.Run.DungeonCleared);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        foreach(var origin in new[]{opening,layer})
        {
            ushort offset=LocalDungeonNavigation.ActorBase(f.Run with {Room=origin});
            for(int index=origin==opening?7:0;index<origin.Monsters.Length;index++)
            {
                ushort actor=checked((ushort)(offset+index));
                var death=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,origin,actor);
                Check.True(death.ExperienceAward>0);
                var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(cold.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,origin,actor)].Input)!;
                Check.Equal(origin.MapId,input.MapId);
            }
        }
        Check.Equal(8U,LocalDungeonSettlementRules.RewardWeight(f.Account,cold,f.Run));
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,1))).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        ushort nextActor=LocalDungeonNavigation.ActorBase(f.Run);
        Check.True(nextActor>=layerFirst+4,"Later room must reserve every opening and layer actor");
        await Kill(f,nextActor);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(0,1))).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(layer,f.Run.Room!);Check.Equal(layerFirst,LocalDungeonNavigation.ActorBase(f.Run));
        Check.True(f.Run.ClearedRooms.Contains((0,1)));
        revision=f.Assets.Revision;experience=f.Account.Selected!.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstDeath)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(0,1){Layer=true,Sequence=32})).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,1))).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        foreach(var target in new[]{(X:(byte)2,Y:(byte)1),(X:(byte)2,Y:(byte)0),(X:(byte)1,Y:(byte)0),(X:(byte)0,Y:(byte)0)})
        {
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(target.X,target.Y))).Result);
            await Navigate(new LocalDungeonLoadedCommand());
            await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        }
        Check.True(f.Run.DungeonCleared);
        cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.Equal(16U,LocalDungeonSettlementRules.RewardWeight(f.Account,cold,f.Run));
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
    }
}

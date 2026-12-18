using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    private static Task ActualOzmaGuideThroneWarps()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var stream=File.OpenRead(config.PvfPath);
        var archive=new StageArchiveIdentity(Convert.ToHexString(SHA256.HashData(stream)),stream.Length);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:archive.Sha256,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,archive);stages.Prepare();
        var layouts=new LocalRaidDungeonCatalog(pvf,resources,stages);layouts.Prepare();
        Check.True(stages.TryGet(7,LocalRaidMode.Guide,out var program));
        Check.True(layouts.TryGet(7,LocalRaidMode.Guide,1,400001555,out var dungeon));
        var binding=LocalRaidSharedOzmaNativeSourceAdapter.Prepare(pvf,program,layouts);
        Check.True(binding.Matches(dungeon));
        var layout=dungeon.Layout;
        Check.Equal(new LocalEvildomClearCondition(false,109010898,1),layout.RaidClearCondition);
        var first=layout.Rooms.Single(room=>room.MapId==400004368);
        var middle=layout.Rooms.Single(room=>room.MapId==400004369);
        var last=layout.Rooms.Single(room=>room.MapId==400004370);
        var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,null!,Guid.NewGuid(),dungeon,123,402,600,LocalDungeonPhase.Ready,
            first,1,true,false,[new(null!,0,LocalRaidSharedMemberLife.Ready)],[],[]);
        var hp=ImmutableDictionary<int,int>.Empty.Add(302,5000);
        // C45 uses the coordinates from the observed threshold portal request.
        byte[] wire=new byte[64];wire[0]=3;
        var move=LocalDungeonPackets.ReadMove(wire);
        Check.Equal((middle.X,middle.Y),(move.X,move.Y));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp.SetItem(302,5001),run,move.X,move.Y));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp.Remove(302),run,move.X,move.Y));
        Check.True(LocalRaidRecruiting.CanMoveFromRoom(program,hp,run,move.X,move.Y),"C45 rejected at the native 5000 HP threshold");
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp,run,last.X,last.Y));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp,run,1,0));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program with {Mode=LocalRaidMode.Normal},hp,run,move.X,move.Y));
        LocalDungeonState Mirror(LocalRaidSharedRun source)=>new(Guid.Empty,0,1,LocalDungeonPhase.Ready,-1,[],layout,source.Seed)
            {RunId=source.RunId,Room=source.Room,ActorFirst=source.ActorFirst,DeadActors=source.DeadActors,ClearedRooms=ImmutableHashSet.Create((source.Room.X,source.Room.Y))};
        Check.Equal(middle,LocalDungeonNavigation.Destination(Mirror(run),move.X,move.Y));
        run=run with {Room=middle};
        int actorBase=LocalDungeonNavigation.ActorBase(Mirror(run));
        var astaroth=checked((ushort)(actorBase+middle.Monsters.IndexOf(middle.Monsters.Single(m=>m.Code==109012564))));
        var controller=checked((ushort)(actorBase+middle.Monsters.IndexOf(middle.Monsters.Single(m=>m.Code==109012896))));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp,run,last.X,last.Y));
        Check.True(!LocalRaidRecruiting.CanMoveFromRoom(program,hp,run with {DeadActors=[controller]},last.X,last.Y));
        run=run with {DeadActors=[astaroth]};
        Check.True(LocalRaidRecruiting.CanMoveFromRoom(program,hp,run,last.X,last.Y),"C45 blocked by the live controller after Astaroth died");
        Check.Equal(last,LocalDungeonNavigation.Destination(Mirror(run),last.X,last.Y));
        Check.True(LocalRaidOzmaModeRules.GuideThronePassage(program,hp,run,first.X,first.Y) is null);
        Check.True(!LocalRaidRecruiting.DeathClearsBossRoom(run,middle.Monsters.Single(m=>m.Code==109012564)));
        Check.True(!LocalRaidRecruiting.DeathClearsBossRoom(run with {Room=first},first.Monsters.Single(m=>m.Code==109010898)));
        var final=run with {Room=last};
        foreach(var monster in last.Monsters)
            Check.Equal(monster.Code==109010898,LocalRaidRecruiting.DeathClearsBossRoom(final,monster));
        return Task.CompletedTask;
    }
}

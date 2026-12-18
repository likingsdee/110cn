using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class StormLaneTests
{
    private static Task IoliteResource()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);
        var room=new LocalDungeonRoom(0,0,100000218,[new(109010261,135,3)]);
        var definition=new LocalDungeonDefinition(100000003,96,0,0,0,room)
            {Rooms=[room],Difficulty=4,BasisLevel=135,ResourceHash=new('A',64)};
        var material=LocalStormLaneMaterialDropCatalog.Prepare(resources,items,[definition])!;
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[definition.Id],definition)
            {RunId=Guid.NewGuid(),Room=room,ActorFirst=402};
        var rewards=material.Roll(run,402,room.Monsters[0]);Check.Equal(1,rewards.Length);
        Check.True(rewards[0].Template is {TemplateId:10312876,Kind:LocalItemKind.Stackable,PvfGiftItem:false});
        Check.Equal(1U,rewards[0].ItemCount);Check.Equal(1,LocalDungeonDropRules.Freeze(run,room,402,1,rewards).Length);
        var index=resources.ReadIndex("stackable",1024*1024);
        Check.True(resources.ReadText(index.Entries[10312876],1024*1024).Contains("`堇青石`",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}

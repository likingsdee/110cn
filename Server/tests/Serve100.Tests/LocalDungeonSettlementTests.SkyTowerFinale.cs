using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task ActualSkyTowerFinaleResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        var definition=LocalDungeonCatalog.ParseDefinition(100000336,resources.ReadText(dungeons[100000336],1<<20),
            id=>resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),5,true,id=>aics.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters).Lookup)!;
        Check.True(definition.QuestConnections.SetEquals([12320]));
        var room=definition.Rooms.Single(candidate=>candidate.MapId==100001309);

        Check.Equal((byte)2,room.X);Check.Equal((byte)0,room.Y);
        Check.True(room.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{109011616,109011650,109011611}));
        Check.True(room.Monsters.Take(2).All(monster=>!monster.BlocksRoom));
        Check.True(room.Monsters[2].BlocksRoom);
        var layer=room.CinematicLayer!;
        Check.Equal(100001310U,layer.MapId);Check.Equal(5,layer.Monsters.Length);
        Check.True(layer.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{109011172,109011304,109011306,109011170,109011607}));
        Check.True(layer.Monsters.Take(4).All(monster=>monster is {Type:0,BlocksRoom:true,Dummy:false}));
        Check.True(layer.Monsters[4] is {Type:3,BlocksRoom:true,Dummy:false});
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,185,[definition.Id],definition)
            {ActorFirst=402,Room=room};
        ushort first=LocalDungeonNavigation.ActorBase(run);
        Check.Equal(first+3,(int)LocalDungeonNavigation.SceneActorBase(run with {InCinematicLayer=true}));
        Check.Equal(first+3,(int)LocalDungeonNavigation.ActorBase(run with {Room=layer}));
        var allocated=new HashSet<ushort>();
        foreach(var current in definition.Rooms.Append(layer))
        {
            ushort offset=LocalDungeonNavigation.ActorBase(run with {Room=current});
            for(int index=0;index<current.Monsters.Length+current.Companions.Length;index++)
                Check.True(allocated.Add(checked((ushort)(offset+index))),"Finale battle actor overlaps a base spawn");
        }
        string layerText=resources.ReadText(maps[100001310],1<<20);
        foreach(string invalid in new[]{layerText.Replace("`[fixed]`","`[fixed]` `[displayhuntdummy]`",StringComparison.Ordinal),
            layerText.Replace("[/monster]","999999 1 0 1 1 0 1 1 `[unsupported]` `[normal]`\n[/monster]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(100000336,resources.ReadText(dungeons[100000336],1<<20),
                id=>id==100001310?invalid:resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),5,true,id=>aics.ContainsKey(id),
                new LocalMonsterObjectTypes(resources,monsters).Lookup));
        return Task.CompletedTask;
    }
    private static async Task SkyTowerFinaleFlow()
    {
        var layer=new LocalDungeonRoom(2,0,100001310,[new(109011172,1,0),new(109011304,1,0),
            new(109011306,1,0),new(109011170,1,0),new(109011607,1,3)]);
        var room=new LocalDungeonRoom(2,0,100001309,[new(109011616,1,0,false),new(109011650,1,0,false),new(109011611,1,0)])
            {CinematicLayer=layer};
        var definition=new LocalDungeonDefinition(100000336,1,5,2,0,room)
            {Rooms=[room],ResourceHash=new('A',64),QuestConnections=[12320],DisableDrops=true};
        Check.True(LocalSkyTowerFinaleStory.Layer(definition,room));
        Check.True(!LocalWisdomStory.Layer(definition,room),"The generic Wisdom branch cannot own the finale's base movie");
        Check.Equal(2,LocalDungeonStoryLayers.CombatRooms(definition).Count());
        var quest=LocalQuestCatalog.Parse(12320,LocalGameplayRulesTests.MeetNpc
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","100001310\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n100000336 -1\n[/dungeon info]\n");
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        await using var f=await Seed("sky-tower-finale",room,quests:quests,dungeonId:definition.Id);
        f.Run=f.Run with {Definition=definition,Room=room,Gate=185,Visited=[(2,0)],InitializedRooms=[(2,0)]};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        ushort first=LocalDungeonNavigation.ActorBase(f.Run),removedActor=checked((ushort)(first+2));
        var removal=Report(removedActor,ushort.MaxValue,7);
        var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,removal)).Outcome!;
        Check.True(removed.Result==LocalDungeonCombatStatus.Accepted,removed.Reason??removed.Status);
        Check.Equal(0U,removed.ExperienceAward);Check.True(removed.Drops.IsEmpty);
        Check.True(!f.Run.DungeonCleared,"The movie removes a base actor before the final battle");
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12320].Remaining[0]);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=41})).Result);
        ushort layerFirst=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.Equal(first+3,(int)layerFirst);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(layer,f.Run.Room!);Check.True(!f.Run.InCinematicLayer&&!f.Run.ClearedRooms.Contains((2,0)));
        Check.True(f.Run.DeadActors.Contains(removedActor));
        Check.True(Enumerable.Range(0,5).All(index=>!f.Run.DeadActors.Contains(checked((ushort)(layerFirst+index)))));
        ushort boss=checked((ushort)(layerFirst+4));
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(boss,f.Account.Selected!.Id))).Result);
        var firstCleanup=Report(layerFirst,ushort.MaxValue,7);
        var deferred=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstCleanup)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Deferred,deferred.Result);
        Check.True(!f.Run.DungeonCleared);Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12320].Remaining[0]);
        await Kill(f,boss);
        for(int index=0;index<4;index++)
        {
            var cleanup=Report(checked((ushort)(layerFirst+index)),ushort.MaxValue,index%2==0?(byte)7:(byte)0);
            var cleaned=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!;
            Check.True(cleaned.Result==LocalDungeonCombatStatus.Accepted,cleaned.Reason??cleaned.Status);
            Check.True(cleaned.ExperienceAward==0&&cleaned.Drops.IsEmpty);
        }
        long revision=f.Assets.Revision;ulong experience=f.Account.Selected!.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstCleanup)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(f.Run.DungeonCleared);Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12320].Remaining[0]);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        var baseDeath=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,removedActor);
        Check.Equal(removedActor,baseDeath.CleanupBossActor);Check.Equal(0U,baseDeath.ExperienceAward);
        for(int index=0;index<5;index++)
        {
            ushort actor=checked((ushort)(layerFirst+index));
            Check.Equal(index==4?80U:0U,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,layer,actor).ExperienceAward);
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(cold.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,layer,actor)].Input)!;
            Check.Equal(100001310U,input.MapId);
        }
        Check.Equal(4U,LocalDungeonSettlementRules.RewardWeight(f.Account,cold,f.Run));
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,cold,quest,quests,f.Run,f.Account);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
        var cards=new CardRewards();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        Check.Equal(80UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play(),rewards:cards)).Result);
        Check.Equal(80UL,f.Account.Selected!.Gameplay.Progression.Experience);
    }

}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StormIntroductionSynthetic()
    {
        var quest=LocalQuestCatalog.Parse(12171,"[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n96 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100000548\n[/int data]\n[dungeon info]\n100000196 -1\n[/dungeon info]\n[pre required quest]\n12170\n[/pre required quest]\n");
        var previous=LocalQuestCatalog.Parse(12170,LocalGameplayRulesTests.MeetNpc);
        await StormIntroductionFlow(MainlineDungeonResourceTests.StormIntroductionDefinition(),new LocalGameplayRulesTests.QuestCatalog(quest,previous));
    }
    private sealed class StormIntroductionTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>182;
    }
    private sealed class StormIntroductionCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==182&&level>=96?[definition.Id]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==182&&id==definition.Id&&level>=96?definition:null;
    }
    internal static async Task StormIntroductionFlow(LocalDungeonDefinition definition,ILocalQuestCatalog quests,ILocalDungeonCatalog? catalog=null)
    {
        var quest=quests.Get(12171)!;var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(12170)!);
        await using var f=await Seed("storm-introduction",definition.Start,quests:fixtureQuests,dungeonId:definition.Id);
        var selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12170,1),
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12171,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        var navigation=new LocalDungeonExecutor(f.Store,new StormIntroductionTowns(),catalog??new StormIntroductionCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Navigate(new LocalDungeonSelectCommand(0))).Result);
        var enter=new LocalDungeonEnterCommand(definition.Id,true,12171);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Navigate(enter)).Result);long admissionRevision=f.Assets.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Navigate(enter)).Result);Check.Equal(admissionRevision,f.Assets.Revision);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        async Task ClearCurrent()
        {
            var room=f.Run.Room!;ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)if(room.Monsters[i].BlocksRoom)await Kill(f,checked((ushort)(first+i)));
        }
        await ClearCurrent();
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,0))).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        var middle=f.Run.Room!;ushort baseActor=LocalDungeonNavigation.ActorBase(f.Run);
        Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(new LocalDungeonMoveCommand(1,0){Layer=true,Sequence=21})).Result);
        Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(Guid.NewGuid(),21))).Result);
        Check.True(!(await Navigate(new LocalDungeonMoveCommand(1,0){Layer=true,Sequence=22})).Apply);
        for(int i=0;i<4;i++)await Kill(f,checked((ushort)(baseActor+i)));
        Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,21))).Result);
        await Sql(f,"CREATE TRIGGER storm_layer_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='storm layer rollback'");
        var finalBase=Death(checked((ushort)(baseActor+4)),f.Account.Selected!.Id);long before=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,finalBase)).Outcome!).Result);
        Check.Equal(before,f.Assets.Revision);Check.True(!f.Run.ClearedRooms.Contains((1,0))&&!f.Run.InCinematicLayer);
        await Sql(f,"DROP TRIGGER storm_layer_abort");
        await Kill(f,checked((ushort)(baseActor+4)));
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,21))).Result);
        ushort layerActor=LocalDungeonNavigation.SceneActorBase(f.Run);Check.Equal(baseActor+5,(int)layerActor);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(layerActor,f.Account.Selected.Id))).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(middle.CinematicLayer!,f.Run.Room!);Check.True(!f.Run.InCinematicLayer&&!f.Run.ClearedRooms.Contains((1,0)));
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);
        var firstLayer=Death(layerActor,f.Account.Selected.Id);
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstLayer)).Outcome!).Result);
        before=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,firstLayer)).Outcome!).Result);Check.Equal(before,f.Assets.Revision);
        for(int i=1;i<5;i++)await Kill(f,checked((ushort)(layerActor+i)));
        Check.True(f.Run.ClearedRooms.Contains((1,0))&&!f.Run.DungeonCleared);
        Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[12171].Remaining[0]);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(0,0))).Result);await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,0))).Result);await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(100000488U,f.Run.Room!.MapId);Check.Equal(layerActor,LocalDungeonNavigation.ActorBase(f.Run));
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(1,0){Layer=true,Sequence=23})).Result);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);await Navigate(new LocalDungeonLoadedCommand());
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run);Check.Equal(layerActor+5,(int)boss);
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
        await Kill(f,boss);Check.True(f.Run.DungeonCleared);Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12171].Remaining[0]);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        for(int i=0;i<5;i++)LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,middle.CinematicLayer!,checked((ushort)(layerActor+i)));
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,cold,quest,fixtureQuests,f.Run,f.Account);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }
}

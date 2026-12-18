using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task WeiyangStoryFlow(LocalDungeonDefinition definition,ILocalQuestCatalog quests,bool playerHit,bool firstRooms=false)
    {
        var quest=quests.Get(8720)!;
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(8719)!);
        var boss=definition.Rooms.Single(r=>r.X==6&&r.Y==1);
        await using var f=await Seed("weiyang-story",boss,quests:fixtureQuests);
        var selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
        {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8719,1),
            Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(8720,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        if(firstRooms)
        {
            // The reported second room is 400000713, not the later fleeing
            // movie room400000714. Exercise its real five-blocker boundary.
            var second=definition.Rooms.Single(r=>r.MapId==400000713);
            var third=definition.Rooms.Single(r=>r.MapId==400000712);
            Check.Equal(5,second.Monsters.Length);
            Check.True(second.CinematicDestroys.IsEmpty&&second.CinematicLayer is null);
            f.Run=f.Run with {Definition=definition,Room=definition.Start,Gate=246,RewardLevel=100,
                Phase=LocalDungeonPhase.Loading,Permissions=[400000186],InitializedRooms=[],Visited=[(0,1)]};
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<definition.Start.Monsters.Length;i++)
                Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,
                    Death(checked((ushort)(first+i)),selected.Id))).Outcome!).Result);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(second.X,second.Y))).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<second.Monsters.Length;i++)
            {
                Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(third.X,third.Y))).Result);
                var death=Death(checked((ushort)(first+i)),selected.Id);
                Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!).Result);
                long committedRevision=f.Assets.Revision;
                Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!).Result);
                Check.Equal(committedRevision,f.Assets.Revision);
            }
            var coldAssets=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
            for(int i=0;i<second.Monsters.Length;i++)
                Check.True(!LocalDungeonCombatRules.ReadCommittedDeath(f.Account,coldAssets,f.Run,second,
                    checked((ushort)(first+i))).ScriptedRemoval);
            Check.True(f.Run.ClearedRooms.Contains((second.X,second.Y))&&!f.Run.DungeonCleared);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(third.X,third.Y))).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(third.MapId,f.Run.Scene!.MapId);
            return;
        }
        var fleeing=definition.Rooms.Single(r=>r.MapId==400000714);
        Check.Equal(12,fleeing.CinematicDestroys.Length);
        Check.True(fleeing.CinematicDestroys.All(rule=>rule.Movie==400000066&&rule.TriggerIndex is null));
        f.Run=f.Run with {Definition=definition,Room=fleeing,Gate=246,RewardLevel=100,Phase=LocalDungeonPhase.Loading,
            Permissions=[400000186],InitializedRooms=[],Visited=[(4,1)]};
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        ushort fleeingBase=LocalDungeonNavigation.ActorBase(f.Run);
        foreach(var rule in fleeing.CinematicDestroys)
        {
            ushort actor=checked((ushort)(fleeingBase+rule.Index));
            var movieBody=Death(actor,ushort.MaxValue).CompleteBody.ToArray();movieBody[68]=7;
            var movieReport=new LocalDungeonDeathCommand(actor,ushort.MaxValue,movieBody.ToImmutableArray());
            var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,movieReport)).Outcome!;
            Check.True(removed.Result==LocalDungeonCombatStatus.Accepted,removed.Reason??removed.Status);
            Check.True(removed.ExperienceAward==0&&removed.Drops.IsEmpty&&!f.Run.DungeonCleared);
            long beforeReplay=f.Assets.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,movieReport)).Outcome!).Result);
            Check.Equal(beforeReplay,f.Assets.Revision);
        }
        Check.True(f.Run.ClearedRooms.Contains((4,1)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        var roof=await Navigate(new LocalDungeonMoveCommand(4,0));
        Check.True(roof.Result==LocalDungeonStatus.RoomStarted,roof.Reason??roof.Status);
        f.Run=f.Run with {Room=boss,Phase=LocalDungeonPhase.Loading,InitializedRooms=[],Visited=[(6,1)]};
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(!f.Run.DungeonCleared&&f.Run.ClearedRooms.Contains((6,1)),"Empty base stage may clear but cannot finish the story");
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is null);
        var layerEntry=await Navigate(new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=11});
        Check.True(layerEntry.Result==LocalDungeonStatus.RoomStarted,layerEntry.Reason??layerEntry.Status);
        ushort terminal=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.Equal(LocalDungeonNavigation.ActorBase(f.Run with {Room=boss.CinematicLayer}),terminal);
        ushort owner=playerHit?selected.Id:ushort.MaxValue;
        var raw=Death(terminal,owner,rows:playerHit?(byte)1:(byte)0).CompleteBody.ToArray();
        if(playerHit)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(31),0x0111);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(33),owner);
            BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(35),900);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(43),6);
        }
        raw[68+14*raw[30]]=7;
        var report=new LocalDungeonDeathCommand(terminal,owner,raw.ToImmutableArray());
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(LocalWeiyangStory.Loaded(f.Run));
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=12})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(5,1))).Result);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(terminal,f.Account.Selected.Id))).Outcome!).Result);
        if(playerHit)
        {
            foreach(var (offset,value) in new (int,byte)[]{(82,0),(33,(byte)(owner+1)),(31,0),(43,0)})
            {
                var invalid=raw.ToArray();invalid[offset]=value;
                Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,
                    report with {CompleteBody=invalid.ToImmutableArray()})).Outcome!).Result);
            }
        }
        await Sql(f,"CREATE TRIGGER weiyang_story_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='story rollback'");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.True(!f.Run.DeadActors.Contains(terminal)&&!f.Run.DungeonCleared);
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        await Sql(f,"DROP TRIGGER weiyang_story_abort");
        var completed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(completed.Result==LocalDungeonCombatStatus.Accepted,completed.Reason??completed.Status);
        Check.True(completed.ExperienceAward==0&&completed.Drops.IsEmpty&&f.Run.DungeonCleared);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        var receipt=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,boss.CinematicLayer!,terminal);
        Check.True(receipt.ScriptedRemoval&&receipt.DungeonCleared);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Quests,f.Run,f.Account);
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=12})).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=13})).Result);
        Check.Equal<ushort?>(terminal,LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run));
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(terminal,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }
}

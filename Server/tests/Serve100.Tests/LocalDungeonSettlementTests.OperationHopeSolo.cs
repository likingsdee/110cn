using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task OperationHopeSoloTransactions()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var catalogQuests=new LocalQuestCatalog(resources);
        catalogQuests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,catalogQuests);
        var rewards=new LocalOperationHopeRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        rewards.Prepare();
        await using var f=await Seed("operation-hope-solo");
        var towns=new LocalTownRoutes(resources);
        async Task Arrive(byte area,ushort x,ushort y)
        {
            var selected=f.Account.Selected!;
            var moved=selected with {Town=54,Area=area,X=x,Y=y,Revision=selected.Revision+1};
            using var arrival=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=moved},false,default);
            arrival.Commit();f.Account=arrival.Proposed;
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        var character=f.Account.Selected!;
        var initial=character with {Town=38,Area=1,X=450,Y=234,Level=100,Gameplay=character.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(5936,1).Add(6045,1)},
                Progression=character.Gameplay.Progression with {Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,initial,f.Assets,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        var intro=new LocalQuestsExecutor(f.Store,catalogQuests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor(),towns);
        async Task Quest(SessionCommand command,LocalGameplayStatus expected)
        {
            var result=(LocalGameplayOutcome)f.Apply(await intro.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(result.Result==expected,result.Reason??command.GetType().Name);
        }
        var gate=new LocalTownPoint(54,4,100,200,5);
        Check.True(!towns.AllowsPosition(f.Account.Selected!,gate));
        await Quest(new LocalQuestAcceptCommand(6170),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestTriggerCommand(6170,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(6170),LocalGameplayStatus.Completed);
        await Arrive(4,gate.X,gate.Y);
        Check.True(towns.AllowsPosition(f.Account.Selected!,gate));
        var entry=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,catalogQuests,true,
            planningIdentity:new(Guid.NewGuid(),26,402,Stopwatch.GetTimestamp()));
        var battle=new LocalDungeonCombatExecutor(f.Store,catalogQuests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            entry,true,operationHopeRewards:rewards);
        var result=new LocalDungeonSettlementExecutor(f.Store,f.Store,battle,operationHopeRewards:rewards);
        async Task<LocalDungeonOutcome> Move(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(command,f.Context,default)).Outcome!;
        async Task<LocalDungeonSettlementOutcome> Settle(SessionCommand command)
            =>(LocalDungeonSettlementOutcome)f.Apply(await result.ExecuteAsync(command,f.Context,default)).Outcome!;
        var handshake=await Move(new LocalOperationHopeSelectCommand());
        Check.True(handshake.Result==LocalDungeonStatus.OperationHopeSelected,handshake.Reason??"Operation Hope selector handshake failed");
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Move(new LocalDungeonSelectCommand(0))).Result);
        var enter=new LocalDungeonEnterCommand(8523,true,0){Difficulty=2};
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Move(enter)).Result);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Move(enter)).Result);
        Check.Equal((ushort)152,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)6171,LocalOperationHopeMission.Select(f.Run));
        Check.Equal(LocalDungeonStatus.Loaded,(await Move(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Move(new LocalDungeonMoveCommand(0,0))).Result);
        async Task<ushort> KillRoom()
        {
            var room=f.Run.Room!;
            ushort first=LocalDungeonNavigation.ActorBase(f.Run),boss=0;
            int marker=Array.FindIndex(room.Monsters.ToArray(),m=>LocalOperationHopeMarker.Known(f.Run,m.Code));
            LocalDungeonDeathCommand? exit=null;
            if(marker>=0)
            {
                ushort actor=checked((ushort)(first+marker));
                var source=Death(actor,ushort.MaxValue);
                exit=source with {CompleteBody=source.CompleteBody.SetItem(68,7)};
                var early=(LocalDungeonCombatOutcome)f.Apply(await battle.ExecuteAsync(exit,f.Context,default)).Outcome!;
                Check.Equal(LocalDungeonCombatStatus.Rejected,early.Result);
            }
            foreach(var (monster,index) in room.Monsters.Select((monster,index)=>(monster,index)))
            {
                if(!monster.BlocksRoom)continue;
                ushort actor=checked((ushort)(first+index));
                var effect=await battle.ExecuteAsync(Death(actor,f.Account.Selected!.Id),f.Context,default);
                var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
                Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??"Operation Hope kill failed");
                if(monster.Type==3)boss=actor;
            }
            Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));
            if(exit is not null)
            {
                var cleanup=(LocalDungeonCombatOutcome)f.Apply(await battle.ExecuteAsync(exit,f.Context,default)).Outcome!;
                Check.True(cleanup.Result==LocalDungeonCombatStatus.Accepted,cleanup.Reason??"Operation Hope marker did not exit");
                Check.True(cleanup.ExperienceAward==0&&cleanup.Drops.IsEmpty);
                Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,(ushort)exit.ActorKey).UnattributedDeath);
            }
            return boss;
        }
        foreach(var (x,y,fatigue) in new (byte X,byte Y,ushort Fatigue)[]
            {(0,0,152),(1,1,148),(1,0,148),(3,1,144),(3,0,144),(6,0,140),(7,0,140)})
        {
            await KillRoom();
            var move=new LocalDungeonMoveCommand(x,y);
            var moved=await Move(move);
            Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??"Operation Hope move failed");
            Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(LocalDungeonStatus.RoomReplay,(await Move(move)).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Move(new LocalDungeonLoadedCommand())).Result);
        }
        ushort boss=await KillRoom();
        Check.True(boss>0&&f.Run.DungeonCleared);
        Check.Equal(550059U,f.Run.Room!.MapId);
        Check.Equal((ushort)6171,LocalOperationHopeMission.ClearedMission(f.Account,f.Assets,f.Run)!.Id);
        var confirmed=await Settle(Confirmation(boss,f.Account.Selected!.Id));
        Check.True(confirmed.Result==LocalDungeonSettlementStatus.Entered,confirmed.Reason??"Operation Hope boss confirmation failed");
        var completed=await Settle(Play());
        Check.True(completed.Result==LocalDungeonSettlementStatus.Completed,completed.Reason??"Operation Hope result failed");
        Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Settle(new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Settle(new LocalDungeonCardLayoutCommand())).Result);
        var claim=await Settle(Free());
        Check.True(claim.Result==LocalDungeonSettlementStatus.FreeCard,claim.Reason??"Operation Hope claim failed");
        Check.Equal(60U,f.Assets.Items.Where(item=>item.Template.TemplateId==10307438).Aggregate(0U,(sum,item)=>sum+item.Count));
        long revision=f.Assets.Revision;
        await Settle(Free());
        Check.Equal(revision,f.Assets.Revision);
        var cold=await f.ColdStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var inventory=await cold.ReadAssetsAsync(restored,default);
        Check.Equal(revision,inventory.Revision);
        Check.Equal(60U,inventory.Items.Where(item=>item.Template.TemplateId==10307438).Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Equal(1,restored.Selected!.Gameplay.OperationHopeEntries!.DailyUsed);
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task EndingCinematicActualFlow()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var skills=new LocalSkillCatalog(resources);
        var items=new LocalPvfItemTemplates(resources);
        var dungeonIndex=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        foreach(var (id,dungeon,maze,baseMap) in new (ushort,uint,byte,uint)[]
        {
            (12391,100000623,0,100002318),(12401,100000629,0,100002508),
            (12109,291100422,2,292106643),(12319,100000336,4,100001302),
            (7996,291100317,9,292105261),(6032,291100319,10,59913),
            (6305,9610,0,655507),(12307,100000326,4,100001167),(12421,100002482,0,100003309)
        })
        {
            var definition=new LocalDungeonCinematicBindings(resources).Bind(LocalDungeonCatalog.ParseDefinition(dungeon,
                resources.ReadText(dungeonIndex[dungeon],1<<20),map=>resources.ReadText(maps[map],1<<20),
                code=>monsters.ContainsKey(code),maze,true,code=>aics.ContainsKey(code),new LocalMonsterObjectTypes(resources,monsters).Lookup)!);
            var quest=quests.Get(id)!;
            skills.Prepare([(byte)Math.Max(0,quest.Targets.FirstOrDefault()?.Job??quest.Job)]);
            items.Prepare(quest.Rewards.Select(x=>x.Template).Concat(quest.RewardRows.Select(x=>x.Item.Template)));
            await EndingCinematicFlow(definition,definition.Rooms.Single(r=>r.MapId==baseMap),quest,skills,items,quests);
        }
    }
    private static async Task EndingCinematicFlow(LocalDungeonDefinition definition,LocalDungeonRoom room,LocalQuestDefinition quest,
        ILocalSkillCatalog skills,ILocalItemTemplates items,ILocalQuestCatalog definitions)
    {
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest.Required.SelectMany(row=>row).Distinct()
            .Select(id=>definitions.Get(id)!).Append(quest).ToArray());
        var target=quest.Targets.FirstOrDefault();
        await using var f=await Seed("ending-cinematic",room,quests:new LocalGameplayRulesTests.QuestCatalog(quest),dungeonId:definition.Id,job:(byte)Math.Max(0,target?.Job??quest.Job));
        f.Quests=catalog;
        var selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
        {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=(byte)(Math.Max(0,target?.Grow??quest.Grow)|Math.Max(0,target?.Awakening??quest.GrowNumber)<<4)},
            Quests=f.Account.Selected.Gameplay.Quests with {Cleared=quest.Required.SelectMany(row=>row).Distinct().ToImmutableDictionary(id=>id,_=>(byte)1)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.True(LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,quest,catalog) is null,
            $"Ending {quest.Id} fixture qualification: {LocalQuestsRules.AcceptanceIssue(f.Account.Selected!,quest,catalog)}");
        f.Run=f.Run with {Definition=definition,Room=room,Gate=190,RewardLevel=100,
            Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,catalog,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        if(quest.Id==12421)
        {
            Check.True(!LocalDungeonCinematicClear.Mapped(room));
            Check.True(LocalDungeonCinematicClear.ScriptedEntry(room));
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=71})).Result);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            room=f.Run.Room!;Check.Equal(100003347U,room.MapId);
            Check.True(!f.Run.DungeonCleared);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        }
        else Check.True(LocalDungeonCinematicClear.Mapped(room),$"Missing clear mapping for {quest.Id}");
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        if(quest.Id==12421)
        {
            var movieActor=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report(first,ushort.MaxValue,7))).Outcome!;
            Check.True(movieActor.Result==LocalDungeonCombatStatus.Accepted,movieActor.Reason??"Movie group member rejected");
            Check.Equal(0U,movieActor.ExperienceAward);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        }
        var blocking=room.Monsters.Select((m,i)=>(m,i)).Where(x=>x.m.BlocksRoom).OrderByDescending(x=>x.m.Type).ToArray();
        foreach(var (_,index) in blocking.Take(Math.Max(0,blocking.Length-1)))await Kill(f,checked((ushort)(first+index)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run,f.Account));
        if(quest.Id==12391)
        {
            var boss=blocking.First(row=>row.m.Type==3);
            Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(checked((ushort)(first+boss.i)),f.Account.Selected.Id))).Result);
            Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=70})).Result);
            await Sql(f,"CREATE TRIGGER ending_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ending rollback'");
            long oldRevision=f.Assets.Revision;
            var aborted=await Combat(f,Death(checked((ushort)(first+blocking[^1].i)),f.Account.Selected.Id));
            Check.True(aborted.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)aborted.Outcome!).Result);
            Check.Equal(oldRevision,f.Assets.Revision);Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            await Sql(f,"DROP TRIGGER ending_abort");
        }
        LocalDungeonDeathCommand? terminal=null;
        if(blocking.Length==0)
        {
            f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        }
        else
        {
            ushort actor=checked((ushort)(first+blocking[^1].i));
            terminal=quest.Id==12421?Report(actor,ushort.MaxValue,7):Death(actor,f.Account.Selected.Id);
            var planned=await Combat(f,terminal);
            Check.True(planned.Prepared is not null,((LocalDungeonCombatOutcome?)planned.Outcome)?.Reason??$"No terminal for {quest.Id}");
            planned.Prepared!.Dispose();
            Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            f.Apply(await Combat(f,terminal));
        }
        if(room.X==definition.BossX&&room.Y==definition.BossY)Check.True(f.Run.DungeonCleared,$"No dungeon clear for {quest.Id}");
        if(quest.Id==7996)
        {
            Check.Equal(9,blocking.Length);
            Check.True(!f.Run.DeadActors.Contains(checked((ushort)(first+10))),"Invisible actor must survive the authored clear");
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,room,checked((ushort)(first+10)))));
        }
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        var key=terminal is null?LocalDungeonCombatRules.RoomKey(f.Run,room):LocalDungeonCombatRules.DeathKey(f.Run,room,(ushort)terminal.ActorKey);
        var receipt=f.Assets.Receipts[key];
        using(var input=JsonDocument.Parse(receipt.Input))Check.True(input.RootElement.GetProperty("Maps").EnumerateArray().Any(x=>x.GetUInt32()==(uint)quest.Data[0]),"The actual room receipt must own the target map fact");
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run,f.Account);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets with {Receipts=f.Assets.Receipts.Remove(key)},quest,catalog,f.Run,f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run with {RunId=Guid.NewGuid()},f.Account));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run with {Definition=definition with {ResourceHash=new('F',64)}},f.Account));
        var reset=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Quests=f.Account.Selected.Gameplay.Quests with
            {Active=f.Account.Selected.Gameplay.Quests.Active.SetItem(quest.Id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var advanced=LocalQuestsRules.ApplyClearedRoomToNewChild(f.Account,reset,f.Assets,quest,catalog,f.Run);
        Check.Equal(0U,advanced.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        long revision=f.Assets.Revision;
        if(terminal is not null)
        {
            var duplicate=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,terminal)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Replay,duplicate.Result);Check.Equal(revision,f.Assets.Revision);
        }
        if(quest.Id!=12421)
        {
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=72})).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        }
        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,catalog,f.Run,f.Account);
        if(room.X==definition.BossX&&room.Y==definition.BossY)
        {
            var boss=blocking.FirstOrDefault(row=>row.m.Type==3);
            ushort confirmation=boss.m is not null?checked((ushort)(first+boss.i)):
                LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)??throw new InvalidDataException($"Ending {quest.Id} has no native confirmation or synthetic settlement source");
            if(quest.Id==12391)Check.True(f.Pending.Current(f.Account,f.Run),"Movie loading must preserve the pending boss confirmation");
            var settlement=await Execute(f,quest.Id==12391?new LocalDungeonTryConfirmPendingCommand():Confirmation(confirmation,f.Account.Selected.Id));
            Check.True(settlement.Result==LocalDungeonSettlementStatus.Entered,$"Ending {quest.Id} settlement: {settlement.Reason}");
        }
        var executor=new LocalQuestsExecutor(f.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor(),skills:skills);
        var complete=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),f.Context,default);
        Check.True(complete.Prepared is not null,$"Ending quest {quest.Id} claim rejected: {((LocalGameplayOutcome?)complete.Outcome)?.Reason}");
        f.Apply(complete);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));
        Check.True(f.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id)!=0);
        if(f.Run.DungeonCleared)
        {
            var result=await Execute(f,Play(),rewards:new CardRewards());
            Check.True(result.Result==LocalDungeonSettlementStatus.Completed,$"Ending {quest.Id} result: {result.Reason}");
        }
        revision=f.Assets.Revision;ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
        f.Apply(await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),f.Context,default));
        Check.Equal(revision,f.Assets.Revision);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        cold=await f.ColdStoreAsync();
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);f.Run=LocalDungeonState.Empty;
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));
        Check.True(f.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id)!=0);
        Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.True(f.Assets.Receipts.ContainsKey("quest:"+quest.Id));
    }
}

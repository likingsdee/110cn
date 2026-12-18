using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    private static async Task NoireFlow()
    {
        var parent=Parent with {Id=3273,Grade="epic",Data=[5149,5150],Children=[5149,5150],DestinationDungeons=[239]};
        var medicine=Passive with {Id=5149,Parent=3273,Grade="sub",Kind=LocalQuestKind.Seeking,
            Data=[10165046,3],Materials=[new(10165046,3)],DestinationDungeons=[]};
        var terminal=Terminal with {Id=5150,Parent=3273,Grade="sub",Data=[70154],DestinationDungeons=[239]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(parent,medicine,terminal);
        Check.True(LocalQuestsRules.IsOrderedDungeonParent(parent,catalog));
        foreach(var invalid in new[]{medicine with {Data=[10165046,2]},medicine with {Materials=[new(10165046,2)]},
            medicine with {Parent=3492},medicine with {Kind=LocalQuestKind.MeetNpc}})
            Check.True(!LocalQuestMixedDungeonParents.Supported(parent,new LocalGameplayRulesTests.QuestCatalog(parent,invalid,terminal)));
        await using var f=await Fixture.Create("noire");f.Catalog=catalog;f.Run=LocalDungeonState.Empty;
        var item=Reward with {TemplateId=10165046,StackLimit=99};f.Items=id=>id==10165046?item:id==123?Reward:null;
        var clean=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,clean,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(parent.Id))));
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(medicine.Id))));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(medicine.Id)));
        Rejected(await f.Execute(new LocalQuestAcceptCommand(terminal.Id)));
        var stock=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(item,3,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,stock,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await Sql(f.Database,"CREATE TRIGGER noire_handin_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='handin rollback'");
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(medicine.Id)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER noire_handin_failure");}
        await f.Reload();Check.Equal(3U,f.Assets.Items.Single().Count);
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(medicine.Id))));
        Check.True(f.Assets.Items.IsEmpty);await f.Reconnect();
        f.Adopt(Commit(await f.Execute(new LocalQuestAcceptCommand(terminal.Id))));
        var start=new LocalDungeonRoom(0,0,70148,[]);var end=new LocalDungeonRoom(1,0,70154,[new(1,1,3)]);
        var definition=new LocalDungeonDefinition(239,1,0,1,0,start){Rooms=[start,end],ResourceHash=new('A',64),QuestConnections=[5150]};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,5,[239],definition)
            {RunId=Guid.NewGuid(),Room=start,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=[(0,0)]};
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected!,
            f.Assets with {Receipts=f.Assets.Receipts.Remove("quest:5149")},terminal,catalog,f.Run,f.Account));
        LocalQuestsRules.RequireDungeonChildAcceptance(f.Account.Selected!,f.Assets,terminal,catalog,f.Run,f.Account);
        Rejected(await f.Execute(new LocalQuestCompleteCommand(parent.Id)));
        f.LastRoom();await f.Kill();Guid run=f.Run.RunId;
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,parent,catalog));
        await Sql(f.Database,"CREATE TRIGGER noire_parent_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='parent rollback'");
        try{Rejected(await f.Execute(new LocalQuestCompleteCommand(parent.Id)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER noire_parent_failure");}
        await f.Reload();Check.True(!f.Assets.Receipts.ContainsKey("quest:3273")&&!f.Assets.Receipts.ContainsKey("quest:5150"));
        await f.Reconnect();f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(parent.Id))));
        Check.True(catalog.All.All(q=>f.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0));
        foreach(string key in new[]{"quest:3273","quest:5150"})
            Check.Equal(run,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts[key].Result)!.DungeonRunId);
        Check.Equal(Guid.Empty,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts["quest:5149"].Result)!.DungeonRunId);
        var before=f.Assets;await f.Reconnect();var replay=await f.Execute(new LocalQuestCompleteCommand(parent.Id));
        Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);
        Check.True(LocalItemRules.SameAssets(before,Outcome(replay).Assets!));
    }
}

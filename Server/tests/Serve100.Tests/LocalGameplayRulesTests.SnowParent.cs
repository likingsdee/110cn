using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task SnowParent(bool separateLast)
    {
        // Synthetic rewards, matching the two resource NPC targets and their order.
        var first=LocalQuestCatalog.Parse(3613,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","41\n[/int data]")+"[main quest]\n3286\n");
        var last=LocalQuestCatalog.Parse(3614,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","40\n[/int data]")+"[main quest]\n3286\n");
        var parent=LocalQuestCatalog.Parse(3286,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3613 3614\n[/int data]")) with {GoldAward=2268};
        var catalog=new QuestCatalog(parent,first,last){Award=0};await using var seeded=await Seed(separateLast?"SNOW2":"SNOW1",true);
        var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        static void Reject(CommandEffect effect,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
        {Check.True(effect.Prepared is null);Check.Equal(status,((LocalGameplayOutcome)effect.Outcome!).Result);}
        await Apply(new LocalQuestAcceptCommand(3286));Reject(await Execute(new LocalQuestAcceptCommand(3614)));
        await Apply(new LocalQuestAcceptCommand(3613));await Apply(new LocalQuestTriggerCommand(3613,0,0));
        await Apply(new LocalQuestCompleteCommand(3613));await Apply(new LocalQuestAcceptCommand(3614));
        Reject(await Execute(new LocalQuestCompleteCommand(3286)));
        Reject(await Execute(new LocalQuestTriggerCommand(3614,0,1)));
        await Apply(new LocalQuestTriggerCommand(3614,0,0));
        // Reload saved terminal progress without reaccepting or replaying the NPC callback.
        var reopened=await seeded.ReopenAsync();
        account=await reopened.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);assets=await reopened.ReadAssetsAsync(account,default);
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        var projection=LocalQuestsModule.ProjectionPackets(account.Selected!,assets,catalog).Single(p=>p.Opcode==561).Body;
        Check.Bytes([2,0,0,0,0xD6,0x0C,0,0,0,0,0x1E,0x0E,0,0,0,0],projection);
        var callback=await Execute(new LocalQuestTriggerCommand(3286,0,0));Check.True(callback.Prepared is null);
        Check.Equal(0U,((LocalGameplayOutcome)callback.Outcome!).Remaining);
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,
            assets with {Receipts=assets.Receipts.Remove("quest:3613")},parent,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,
            new QuestCatalog(parent,first with {Hash=new('B',64)},last)));
        foreach(var invalid in new[]{last with {Data=[41]},last with {Parent=3249},last with {Kind=LocalQuestKind.Seeking}})
            Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,invalid)));
        if(separateLast)await Apply(new LocalQuestCompleteCommand(3614));
        var before=assets;
        void Sql(string sql)
        {using var db=seeded.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        Sql("CREATE TRIGGER snow_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='snow rollback';");
        try{Reject(await Execute(new LocalQuestCompleteCommand(3286)),LocalGameplayStatus.PersistenceFailure);}
        finally{Sql("DROP TRIGGER snow_failure");}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await Apply(new LocalQuestCompleteCommand(3286));Check.Equal(2268L,assets.Gold-before.Gold);
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty);
        foreach(ushort id in new ushort[]{3286,3613,3614})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
        if(!separateLast)
        {
            Check.Equal(assets.Receipts["quest:3286"].Revision,assets.Receipts["quest:3614"].Revision);
            Check.Equal((ushort)3614,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:3286"].Result)!.TerminalQuestId);
        }
        var claimed=assets;var replay=await Execute(new LocalQuestCompleteCommand(3286));
        Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(claimed,await reopened.ReadAssetsAsync(account,default)));
    }
}

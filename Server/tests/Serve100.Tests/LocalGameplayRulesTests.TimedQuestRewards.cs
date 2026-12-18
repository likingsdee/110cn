using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static Task TimedQuestRewards()
    {
        var now=DateTimeOffset.UtcNow;
        var box=new LocalItemTemplate(490015982,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {PvfGiftItem=true,RelativeLifetimeSeconds=2592000};
        var sealedEquipment=new LocalItemTemplate(900100,LocalItemKind.Equipment,9,64,13,1,10,1,ushort.MaxValue,new('B',64))
            {PvfGiftItem=true,InitialSealed=true,ResourceExpiration=now.AddDays(7).ToUnixTimeSeconds(),RelativeLifetimeSeconds=2592000};
        var ordinary=new LocalItemTemplate(900101,LocalItemKind.Stackable,121,176,ushort.MaxValue,99,0,1,ushort.MaxValue,new('C',64));
        var quest=LocalQuestCatalog.Parse(8722,MeetNpc.Replace("1 90","1 10000")) with {Rewards=[new(box.TemplateId,1),new(sealedEquipment.TemplateId,1),new(ordinary.TemplateId,2)]};
        return TimedQuestTransaction(quest,[box,sealedEquipment,ordinary],now,
            new Dictionary<uint,(long? Expiry,byte Binding)>{[box.TemplateId]=(now.ToUnixTimeSeconds()+2592000,0),
                [sealedEquipment.TemplateId]=(now.AddDays(7).ToUnixTimeSeconds(),1),[ordinary.TemplateId]=(null,0)});
    }

    private static async Task WisdomProductQuest()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([8722]);
        var quest=catalog.Get(8722)!;
        Check.True(quest.UnsupportedReason is null);Check.Equal(LocalQuestKind.MeetNpc,quest.Kind);
        Check.Equal((byte)100,quest.MinimumLevel);Check.True(quest.Data.SequenceEqual(new[]{100000198}));
        Check.True(quest.Rewards.SequenceEqual(new[]{new LocalQuestItemRequirement(490015982,1)}));
        // Parse the same intact gift template used by the existing acquisition preheat.
        string path=resources.ReadIndex("stackable",1024*1024).Entries[490015982];
        var box=LocalPvfGiftItemTemplates.Parse(490015982,false,resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        Check.True(box.PvfGiftItem);Check.Equal(2592000U,box.RelativeLifetimeSeconds);Check.Equal(1U,box.StackLimit);
        var now=DateTimeOffset.UtcNow;
        await TimedQuestTransaction(quest,[box],now,new Dictionary<uint,(long? Expiry,byte Binding)>
            {[box.TemplateId]=(now.ToUnixTimeSeconds()+2592000,0)});
    }

    private static async Task TimedQuestTransaction(LocalQuestDefinition quest,LocalItemTemplate[] templates,DateTimeOffset now,
        Dictionary<uint,(long? Expiry,byte Binding)> expected)
    {
        await using var seeded=await Seed("TIMEQUEST",true);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var character=account.Selected! with {Level=100};
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var catalog=new QuestCatalog(quest){Award=0};var rewardTime=now;
        LocalQuestsExecutor Executor(ILocalAssetsStore? source=null,LocalItemTemplate[]? values=null)=>new(source??store,catalog,new ProgressionCatalog(),
            id=>(values??templates).SingleOrDefault(item=>item.TemplateId==id),new FoundationExecutor(),clock:()=>rewardTime);
        var executor=Executor();
        async Task Apply(SessionCommand command)
        {var outcome=Commit(await executor.ExecuteAsync(command,Context(account,assets),default));Check.True(outcome.Apply,outcome.Reason??outcome.Result.ToString());account=outcome.Account;assets=outcome.Assets!;}
        await Apply(new LocalQuestAcceptCommand(quest.Id));
        var early=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)early.Outcome!).Result);Check.True(early.Prepared is null);
        await Apply(new LocalQuestTriggerCommand(quest.Id,0,0));
        var before=assets;long revision=account.Selected!.Revision;
        var expired=templates.Select(t=>t.TemplateId==templates[0].TemplateId?t with {ResourceExpiration=now.ToUnixTimeSeconds()-1}:t).ToArray();
        var rejected=await Executor(values:expired).ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)rejected.Outcome!).Result);Check.True(rejected.Prepared is null);
        var discarded=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
        Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        void Sql(string sql)
        {using var db=seeded.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();}
        Sql("CREATE TRIGGER timed_quest_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='timed quest rollback';");
        try
        {
            var failure=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
            Check.True(failure.Prepared is null);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failure.Outcome!).Result);
        }
        finally{Sql("DROP TRIGGER timed_quest_failure");}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var unchanged=(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!;
        Check.Equal(revision,unchanged.Revision);Check.True(unchanged.Gameplay.Quests.Active.ContainsKey(quest.Id));
        Check.True(!unchanged.Gameplay.Quests.Cleared.ContainsKey(quest.Id));
        await Apply(new LocalQuestCompleteCommand(quest.Id));
        Check.Equal(templates.Length,assets.Items.Length);
        foreach(var row in assets.Items)
        {
            var fields=expected[row.Template.TemplateId];
            Check.Equal(fields.Expiry,row.Attributes.ExpiresAt);Check.Equal(fields.Binding,row.Attributes.Binding);
            Check.Equal(checked((int)(fields.Expiry??0)),BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
            Check.Equal(fields.Binding,row.Raw119[13]);Check.True(LocalItemRules.SupportedNew(row));
        }
        var receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:"+quest.Id].Result)!;
        foreach(var grant in receipt.Rewards)Check.Equal(expected[grant.Template.TemplateId].Expiry,grant.Attributes.ExpiresAt);
        Check.Equal((byte)1,account.Selected!.Gameplay.Quests.Cleared[quest.Id]);Check.True(account.Selected.Gameplay.Quests.Active.IsEmpty);
        var committed=assets;var prior=account;rewardTime=now.AddDays(2);
        var retry=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
        Check.True(retry.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)retry.Outcome!).Result);
        var reopened=await seeded.ReopenAsync();await reopened.InitializeLocalEntryAsync(default);
        using(var write=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await reopened.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        assets=await reopened.ReadAssetsAsync(account,default);executor=Executor(reopened);
        var stale=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(prior,committed),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);
        retry=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),Context(account,assets),default);
        Check.True(retry.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)retry.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(committed,await reopened.ReadAssetsAsync(account,default)));
    }
}

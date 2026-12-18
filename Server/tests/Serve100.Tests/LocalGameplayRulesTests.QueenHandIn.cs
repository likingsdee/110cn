using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static Task QueenHandInResources()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(p);catalog.Prepare([3249,3609,3610,3286,3613,3614,3698,3758,3759,3699,3760,3761,3729,3762,3763,3736,3764,3765,3830,3831,3832,3851,3852,3853]);
        var parent=catalog.Get(3249)!;
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        Check.Equal((byte)35,parent.MinimumLevel);
        Check.True(parent.Required.Single().SequenceEqual(new ushort[]{3248}));
        Check.True(catalog.All.All(q=>q.UnsupportedReason is null));
        var snow=catalog.Get(3286)!;Check.True(LocalQuestTownHandInParent.Supported(snow,catalog));
        Check.Equal((byte)40,snow.MinimumLevel);Check.True(snow.Required.Single().SequenceEqual(new ushort[]{3285}));
        Check.True(catalog.Get(3613)!.Data.SequenceEqual(new[]{41}));Check.True(catalog.Get(3614)!.Data.SequenceEqual(new[]{40}));
        var slough=catalog.Get(3698)!;Check.True(LocalQuestTownHandInParent.Supported(slough,catalog));
        Check.Equal((byte)81,slough.MinimumLevel);Check.True(slough.Required.Single().SequenceEqual(new ushort[]{3697}));
        Check.True(catalog.Get(3758)!.Data.SequenceEqual(new[]{59}));Check.True(catalog.Get(3759)!.Data.SequenceEqual(new[]{78,50,50}));
        var slough04=catalog.Get(3699)!;Check.True(LocalQuestTownHandInParent.Supported(slough04,catalog));
        Check.Equal((byte)81,slough04.MinimumLevel);Check.True(slough04.Required.Single().SequenceEqual(new ushort[]{3698}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3760)!.Kind);Check.True(catalog.Get(3760)!.Data.SequenceEqual(new[]{76}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3761)!.Kind);Check.True(catalog.Get(3761)!.Data.SequenceEqual(new[]{77}));
        Check.True(!slough04.RewardRows.IsEmpty);
        var research=catalog.Get(3729)!;Check.True(LocalQuestTownHandInParent.Supported(research,catalog));
        Check.Equal((byte)81,research.MinimumLevel);Check.True(research.Required.Single().SequenceEqual(new ushort[]{3710}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3762)!.Kind);Check.True(catalog.Get(3762)!.Data.SequenceEqual(new[]{79}));
        Check.Equal(LocalQuestKind.SeekAndMeetNpc,catalog.Get(3763)!.Kind);
        Check.True(catalog.Get(3763)!.Data.SequenceEqual(new[]{3033,200,3034,200,3035,200,3036,200,79}));
        Check.Equal(1,research.RewardRows.Length);Check.Equal(10164775u,research.RewardRows[0].Item.Template);
        var transfer=catalog.Get(3736)!;Check.True(LocalQuestTownHandInParent.Supported(transfer,catalog));
        Check.Equal((byte)82,transfer.MinimumLevel);Check.True(transfer.Required.Single().SequenceEqual(new ushort[]{3735}));
        Check.Equal(LocalQuestKind.SeekAndMeetNpc,catalog.Get(3764)!.Kind);Check.True(catalog.Get(3764)!.Data.SequenceEqual(new[]{10164801,50,136}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3765)!.Kind);Check.True(catalog.Get(3765)!.Data.SequenceEqual(new[]{76}));
        // I-0118: 3830「为了前往寂静城」：3831 见皇女艾丽婕(133)，3832 到达克洛诺斯岛
        // 临时机场的纳维罗·尤尔根(344)范围；到达后由父任务白名单确认并联合完成。
        var silent=catalog.Get(3830)!;Check.True(LocalQuestTownHandInParent.Supported(silent,catalog));
        Check.Equal((byte)85,silent.MinimumLevel);Check.True(silent.Required.Single().SequenceEqual(new ushort[]{3779}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3831)!.Kind);Check.True(catalog.Get(3831)!.Data.SequenceEqual(new[]{133}));
        Check.Equal(LocalQuestKind.ReachRange,catalog.Get(3832)!.Kind);Check.True(catalog.Get(3832)!.Data.SequenceEqual(new[]{344,200,200}));
        Check.True(LocalQuestChildNpcRanges.Supported(catalog.Get(3832)));
        var silentRange=catalog.Get(3832)!.NpcRangeTarget!;
        Check.Equal((ushort)344,silentRange.NpcId);Check.Equal((ushort)22,silentRange.Town);
        Check.Equal((ushort)1,silentRange.Area);Check.Equal((ushort)681,silentRange.X);Check.Equal((ushort)241,silentRange.Y);
        // I-0121: 3851「能源熔炉」：3852 在副本 193 清图 70486 完成，3853 回城找梅丽(347)；
        // 父任务由白名单确认后与末子 3853 联合完成。
        var furnace=catalog.Get(3851)!;Check.True(LocalQuestTownHandInParent.Supported(furnace,catalog));
        Check.Equal((byte)85,furnace.MinimumLevel);Check.True(furnace.Required.Single().SequenceEqual(new ushort[]{3850}));
        Check.True(furnace.DestinationDungeons.SequenceEqual(new[]{193}));
        Check.Equal(LocalQuestKind.ClearMap,catalog.Get(3852)!.Kind);
        Check.True(catalog.Get(3852)!.Data.SequenceEqual(new[]{70486}));
        Check.True(catalog.Get(3852)!.DestinationDungeons.SequenceEqual(new[]{193}));
        Check.Equal(LocalQuestKind.MeetNpc,catalog.Get(3853)!.Kind);
        Check.True(catalog.Get(3853)!.Data.SequenceEqual(new[]{347}));
        return Task.CompletedTask;
    }

    private static async Task QueenHandIn(bool separateLast)
    {
        // Synthetic rewards and level policy; objective shape matches the resource chain.
        var first=LocalQuestCatalog.Parse(3609,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","303\n[/int data]")
            +"[main quest]\n3249\n");
        var last=LocalQuestCatalog.Parse(3610,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","seek n meet npc")
            .Replace("100\n[/int data]","10164786 1 303\n[/int data]")+"[main quest]\n3249\n");
        var parent=LocalQuestCatalog.Parse(3249,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3609 3610\n[/int data]")) with {GoldAward=1872};
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        var letter=new LocalItemTemplate(10164786,LocalItemKind.Stackable,121,176,ushort.MaxValue,99,0,1,1,new('A',64));
        await using var seeded=await Seed(separateLast?"QUEEN2":"QUEEN1",true);var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),id=>id==10164786?letter:null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var outcome=Commit(await Execute(command));Check.True(outcome.Result!=LocalGameplayStatus.Rejected,outcome.Reason??"Quest command rejected");account=outcome.Account;assets=outcome.Assets!;}
        static void Reject(CommandEffect e,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
        {Check.True(e.Prepared is null);Check.Equal(status,((LocalGameplayOutcome)e.Outcome!).Result);}
        void Sql(string sql)
        {using var db=seeded.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        await Apply(new LocalQuestAcceptCommand(3249));
        Reject(await Execute(new LocalQuestAcceptCommand(3610)));
        await Apply(new LocalQuestAcceptCommand(3609));await Apply(new LocalQuestTriggerCommand(3609,0,0));
        await Apply(new LocalQuestCompleteCommand(3609));await Apply(new LocalQuestAcceptCommand(3610));
        Reject(await Execute(new LocalQuestCompleteCommand(3249)));
        Reject(await Execute(new LocalQuestTriggerCommand(3610,0x20,0){HasExplicitTrigger=true}));
        var granted=LocalAssetsRules.PlanChange(account,assets,[],[new(letter,1,new(0,0))],new());
        using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,granted,default))
        {w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
        Reject(await Execute(new LocalQuestCompleteCommand(3249))); // Material alone is not the NPC fact.
        Reject(await Execute(new LocalQuestTriggerCommand(3610,0x20,1){HasExplicitTrigger=true}));
        await Apply(new LocalQuestTriggerCommand(3610,0x20,0){HasExplicitTrigger=true});
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,last,catalog));
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        var projection=LocalQuestsModule.ProjectionPackets(account.Selected!,assets,catalog).Single(p=>p.Opcode==561).Body;
        Check.True(projection.SequenceEqual(new byte[]{2,0,0,0,0xB1,0x0C,0,0,0,0,0x1A,0x0E,0,0,0,0}));
        var confirm=await Execute(new LocalQuestTriggerCommand(3249,0,0));Check.True(confirm.Prepared is null);
        Check.Equal(0U,((LocalGameplayOutcome)confirm.Outcome!).Remaining);
        foreach(var invalid in new[]{assets with {Items=[]},assets with {Receipts=assets.Receipts.Remove("quest:3609")}})
            Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,invalid,parent,catalog));
        var stale=new QuestCatalog(parent,first with {Hash=new('B',64)},last);
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,stale));
        Check.True(!LocalQuestTownHandInParent.Supported(parent with {Id=3250},catalog));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Data=[10164786,2,303]})));
        if(separateLast)await Apply(new LocalQuestCompleteCommand(3610));
        var before=assets;var revision=account.Selected!.Revision;
        var discarded=await Execute(new LocalQuestCompleteCommand(3249));Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Sql("CREATE TRIGGER queen_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='queen rollback';");
        try{Reject(await Execute(new LocalQuestCompleteCommand(3249)),LocalGameplayStatus.PersistenceFailure);}
        finally{Sql("DROP TRIGGER queen_failure");}
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        Check.Equal(revision,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision);
        await Apply(new LocalQuestCompleteCommand(3249));
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty);Check.Equal(1872L,assets.Gold-before.Gold);
        Check.True(assets.Items.All(i=>i.Template.TemplateId!=10164786));
        foreach(ushort id in new ushort[]{3249,3609,3610})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
        if(!separateLast)
        {
            Check.Equal(assets.Receipts["quest:3249"].Revision,assets.Receipts["quest:3610"].Revision);
            Check.Equal((ushort)3610,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:3249"].Result)!.TerminalQuestId);
            Check.Equal((ushort)3249,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:3610"].Result)!.ParentQuestId);
        }
        var committed=assets;var old=account;
        var reopened=await seeded.ReopenAsync();await reopened.InitializeLocalEntryAsync(default);
        using(var w=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
        using(var w=await reopened.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {w.Commit();account=w.Proposed;}
        assets=await reopened.ReadAssetsAsync(account,default);
        Reject(await executor.ExecuteAsync(new LocalQuestCompleteCommand(3249),Context(old,committed),default),LocalGameplayStatus.LeaseLost);
        executor=new LocalQuestsExecutor(reopened,catalog,new ProgressionCatalog(),id=>id==10164786?letter:null,new FoundationExecutor());
        foreach(ushort id in new ushort[]{3249,3610})
        {var replay=await Execute(new LocalQuestCompleteCommand(id));Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,((LocalGameplayOutcome)replay.Outcome!).Result);}
        Check.True(LocalItemRules.SameAssets(committed,await reopened.ReadAssetsAsync(account,default)));
    }
}

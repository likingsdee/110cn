using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 3830「为了前往寂静城」：parent QuestClear(2) -> 3831 在宫殿见皇女艾丽婕(133)、
    // 3832 到达克洛诺斯岛临时机场的纳维罗·尤尔根(344)范围。客户端到达后只发父任务
    // trigger=0 确认，不投影完成按钮；白名单确认后 Remaining 归零才会继续完成。
    private static async Task SilentCityParent()
    {
        var first=LocalQuestCatalog.Parse(3831,MeetNpc.Replace("[normal]","[sub]")
            .Replace("100\n[/int data]","133\n[/int data]")+"[main quest]\n3830\n");
        var last=LocalQuestCatalog.Parse(3832,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","reach the range")
            .Replace("[sub type]\n-1","[sub type]\n0").Replace("100\n[/int data]","344 200 200\n[/int data]")+"[main quest]\n3830\n") with
        {
            NpcRangeTarget=new(344,22,1,681,241,new('A',64)),ChildRangeBinding=new(3830,new('B',64),3831)
        };
        var parent=LocalQuestCatalog.Parse(3830,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3831 3832\n[/int data]"));
        last=last with {ChildRangeBinding=last.ChildRangeBinding! with {ParentHash=parent.Hash}};
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        await using var seeded=await Seed("SILENTCITY",true);var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        await Apply(new LocalQuestAcceptCommand(3830));
        Check.Equal(2U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        await Apply(new LocalQuestAcceptCommand(3831));await Apply(new LocalQuestTriggerCommand(3831,0,0));
        await Apply(new LocalQuestCompleteCommand(3831));
        await Apply(new LocalQuestAcceptCommand(3832));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,catalog));
        // 到场事实只能由已保存的城镇移动提交产生：motion 再 +1 revision，存储层复验目标几何后附加 arrival。
        var previous=account.Selected!;
        var motion=previous with {Town=22,Area=1,X=681,Y=241,Revision=checked(previous.Revision+1)};
        var selected=LocalQuestTownRange.RevalidateSavedDestination(previous,motion,[last]);
        Check.True(LocalQuestTownRange.HasArrival(selected.Gameplay.Quests.Active[3832],last));
        using(var w=await store.PrepareTownArrivalAsync(account,account with {Selected=selected},[last],default))
        {w.Commit();account=w.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,last,catalog));
        Check.True(LocalQuestTownHandInParent.Ready(account.Selected!,assets,parent,catalog));
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,
            assets with {Receipts=assets.Receipts.Remove("quest:3831")},parent,catalog));
        var confirm=await Execute(new LocalQuestTriggerCommand(3830,0,0));
        Check.True(confirm.Prepared is null);
        Check.Equal(0U,((LocalGameplayOutcome)confirm.Outcome!).Remaining);
        await Apply(new LocalQuestCompleteCommand(3830));
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty,string.Join(",",account.Selected.Gameplay.Quests.Active.Keys));
        foreach(ushort id in new ushort[]{3830,3831,3832})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        Check.Equal((ushort)3832,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:3830"].Result)!.TerminalQuestId);
        Check.Equal((ushort)3830,JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(assets.Receipts["quest:3832"].Result)!.ParentQuestId);
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Data=[344,50,50]})));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Kind=LocalQuestKind.MeetNpc})));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first with {Data=[56]},last)));
        var replay=Commit(await Execute(new LocalQuestCompleteCommand(3830)));
        Check.Equal(LocalGameplayStatus.Completed,replay.Result);
    }
}

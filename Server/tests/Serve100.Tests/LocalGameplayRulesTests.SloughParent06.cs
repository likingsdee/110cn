using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 3736「转交魔刹石」：parent QuestClear(2) -> 3764 把50个研究用魔刹石交给
    // 贝伦·博内哥特(136)、3765 拜访尼贝尔(76)。客户端在尼贝尔处先发父任务 trigger=0，
    // 服务端白名单确认后才继续父任务完成；缺白名单会卡在“点完成没反应”。
    private static async Task SloughParent06()
    {
        var first=LocalQuestCatalog.Parse(3764,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","seek n meet npc")
            .Replace("100\n[/int data]","10164801 50 136\n[/int data]")+"[main quest]\n3736\n");
        var last=LocalQuestCatalog.Parse(3765,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","76\n[/int data]")+"[main quest]\n3736\n");
        var parent=LocalQuestCatalog.Parse(3736,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3764 3765\n[/int data]"));
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,999,0,1,1,new('A',64));
        await using var seeded=await Seed("SLOUGH6",true);var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),
            id=>id==10164801?Template(id):null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        await Apply(new LocalQuestAcceptCommand(3736));
        await Apply(new LocalQuestAcceptCommand(3764));
        var grants=new[]{new LocalAssetGrant(Template(10164801),50,new(0,0))}.ToImmutableArray();
        var change=LocalAssetsRules.PlanChange(account,assets,[],grants,new());
        using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,change,default))
        {w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
        await Apply(new LocalQuestTriggerCommand(3764,0,0));await Apply(new LocalQuestCompleteCommand(3764));
        await Apply(new LocalQuestAcceptCommand(3765));await Apply(new LocalQuestTriggerCommand(3765,0,0));
        // 父任务 trigger 先走白名单确认；确认后 Ready 才允许客户端继续完成。
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,last,catalog));
        Check.True(LocalQuestTownHandInParent.Ready(account.Selected!,assets,parent,catalog));
        await Apply(new LocalQuestTriggerCommand(3736,0,0));
        await Apply(new LocalQuestCompleteCommand(3736));
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty);
        foreach(ushort id in new ushort[]{3736,3764,3765})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
        Check.True(!LocalQuestTownHandInParent.Supported(parent with {Data=[3764]},new QuestCatalog(parent,first,last)));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first with {Data=[10164801,49,136]},last)));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Data=[77]})));
        var replay=Commit(await Execute(new LocalQuestCompleteCommand(3736)));
        Check.Equal(LocalGameplayStatus.Completed,replay.Result);
    }
}

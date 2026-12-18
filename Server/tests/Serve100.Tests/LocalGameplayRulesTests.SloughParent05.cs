using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 3729「危险的研究」：parent QuestClear(2) -> 3762 拜访马蒂亚斯(79)、
    // 3763 交 4 种晶块各200给马蒂亚斯。客户端在 NPC 处只发 trigger=0x10 交付确认，
    // 父任务完成时联合结算并扣除材料、发放父任务奖励物品。
    private static async Task SloughParent05()
    {
        var first=LocalQuestCatalog.Parse(3762,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","79\n[/int data]")+"[main quest]\n3729\n");
        var last=LocalQuestCatalog.Parse(3763,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","seek n meet npc")
            .Replace("100\n[/int data]","3033 200 3034 200 3035 200 3036 200 79\n[/int data]")+"[main quest]\n3729\n");
        var parent=LocalQuestCatalog.Parse(3729,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3762 3763\n[/int data]")) with
        {
            RewardRows=[new LocalQuestRewardRow(new(10164775,1),-1,-1)]
        };
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,999,0,1,1,new('A',64));
        await using var seeded=await Seed("SLOUGH5",true);var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),
            id=>id is 3033 or 3034 or 3035 or 3036 or 10164775?Template(id):null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        static void Reject(CommandEffect effect,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
        {Check.True(effect.Prepared is null);Check.Equal(status,((LocalGameplayOutcome)effect.Outcome!).Result);}
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        await Apply(new LocalQuestAcceptCommand(3729));
        await Apply(new LocalQuestAcceptCommand(3762));await Apply(new LocalQuestTriggerCommand(3762,0,0));
        await Apply(new LocalQuestCompleteCommand(3762));await Apply(new LocalQuestAcceptCommand(3763));
        // 材料未持有时客户端 0x10 交付确认必须被拒。
        Reject(await Execute(new LocalQuestTriggerCommand(3763,0x10,0){HasExplicitTrigger=true}));
        var grants=new[]{3033u,3034u,3035u,3036u}.Select(t=>new LocalAssetGrant(Template(t),200,new(0,0))).ToImmutableArray();
        var change=LocalAssetsRules.PlanChange(account,assets,[],grants,new());
        using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,change,default))
        {w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
        await Apply(new LocalQuestTriggerCommand(3763,0x10,0){HasExplicitTrigger=true});
        Check.True(account.Selected!.Gameplay.Quests.Active[3763].NpcMet);
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,last,catalog));
        Check.True(LocalQuestTownHandInParent.Ready(account.Selected!,assets,parent,catalog));
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Data=[3033,200,79]})));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Kind=LocalQuestKind.MeetNpc})));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first with {Data=[76]},last)));
        await Apply(new LocalQuestCompleteCommand(3729));
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty);
        foreach(ushort id in new ushort[]{3729,3762,3763})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
        foreach(uint template in new uint[]{3033,3034,3035,3036})
            Check.Equal(0L,assets.Items.Where(i=>i.Template.TemplateId==template).Sum(i=>(long)i.Count));
        Check.Equal(1L,assets.Items.Where(i=>i.Template.TemplateId==10164775).Sum(i=>(long)i.Count));
        var replay=Commit(await Execute(new LocalQuestCompleteCommand(3729)));
        Check.Equal(LocalGameplayStatus.Completed,replay.Result);
        Check.Equal(1L,assets.Items.Where(i=>i.Template.TemplateId==10164775).Sum(i=>(long)i.Count));
    }
}

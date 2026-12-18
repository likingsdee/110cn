using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 3699「斯曼工业基地的人们」：parent QuestClear(2) -> 3760 拜访尼贝尔(76)、
    // 3761 拜访佩拉·维恩(77)。父任务带按职业/成长档的奖励行，完成时随联合事务发放。
    private static async Task SloughParent04()
    {
        var first=LocalQuestCatalog.Parse(3760,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","76\n[/int data]")+"[main quest]\n3699\n");
        var last=LocalQuestCatalog.Parse(3761,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","77\n[/int data]")+"[main quest]\n3699\n");
        var parent=LocalQuestCatalog.Parse(3699,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3760 3761\n[/int data]")) with
        {
            RewardRows=[new LocalQuestRewardRow(new(101030269,1),-1,-1)]
        };
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        var reward=new LocalItemTemplate(101030269,LocalItemKind.Stackable,121,176,ushort.MaxValue,99,0,1,1,new('A',64));
        await using var seeded=await Seed("SLOUGH4",true);var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),id=>id==101030269?reward:null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        static void Reject(CommandEffect effect,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
        {Check.True(effect.Prepared is null);Check.Equal(status,((LocalGameplayOutcome)effect.Outcome!).Result);}
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        await Apply(new LocalQuestAcceptCommand(3699));
        await Apply(new LocalQuestAcceptCommand(3760));await Apply(new LocalQuestTriggerCommand(3760,0,0));
        await Apply(new LocalQuestCompleteCommand(3760));await Apply(new LocalQuestAcceptCommand(3761));
        Reject(await Execute(new LocalQuestCompleteCommand(3699)));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,catalog));
        await Apply(new LocalQuestTriggerCommand(3761,0,0));
        Check.True(LocalQuestTownHandInParent.Ready(account.Selected!,assets,parent,catalog));
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        var projection=LocalQuestsModule.ProjectionPackets(account.Selected!,assets,catalog).Single(p=>p.Opcode==561).Body;
        Check.Bytes([2,0,0,0,0x73,0x0E,0,0,0,0,0xB1,0x0E,0,0,0,0],projection);
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,
            assets with {Receipts=assets.Receipts.Remove("quest:3760")},parent,catalog));
        foreach(var invalid in new[]{last with {Data=[76]},last with {Parent=3698},last with {Kind=LocalQuestKind.ReachRange}})
            Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,invalid)));
        var rewardCount=assets.Items.Sum(i=>(long)i.Count);
        await Apply(new LocalQuestCompleteCommand(3699));
        Check.True(account.Selected!.Gameplay.Quests.Active.IsEmpty);
        foreach(ushort id in new ushort[]{3699,3760,3761})Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[id]);
        Check.Equal(rewardCount+1,assets.Items.Sum(i=>(long)i.Count));
        var replay=Commit(await Execute(new LocalQuestCompleteCommand(3699)));
        Check.Equal(LocalGameplayStatus.Completed,replay.Result);
        Check.Equal(rewardCount+1,assets.Items.Sum(i=>(long)i.Count));
    }
}

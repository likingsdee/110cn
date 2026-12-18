using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class SloughScene:ILocalTownRoutes
    {
        public bool HasNpc(LocalCharacter c,LocalQuestNpcRangeTarget target)=>c.Town==target.Town&&c.Area==target.Area;
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }

    private static async Task SloughParent(bool separateLast)
    {
        var first=LocalQuestCatalog.Parse(3758,MeetNpc.Replace("[normal]","[sub]").Replace("100\n[/int data]","59\n[/int data]")+"[main quest]\n3698\n");
        var last=LocalQuestCatalog.Parse(3759,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","reach the range")
            .Replace("[sub type]\n-1","[sub type]\n0").Replace("100\n[/int data]","78 50 50\n[/int data]")+"[main quest]\n3698\n") with
        {
            NpcRangeTarget=new(78,14,1,1397,210,new('A',64)),ChildRangeBinding=new(3698,new('B',64),3758)
        };
        var parent=LocalQuestCatalog.Parse(3698,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3758 3759\n[/int data]")) with {GoldAward=6768};
        last=last with {ChildRangeBinding=last.ChildRangeBinding! with {ParentHash=parent.Hash}};
        var catalog=new QuestCatalog(parent,first,last){Award=0};await using var seeded=await Seed(separateLast?"SLOUGH2":"SLOUGH1",true);
        var store=seeded.Store;var account=seeded.Account;
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task<CommandEffect> Execute(SessionCommand command)=>await executor.ExecuteAsync(command,Context(account,assets),default);
        async Task Apply(SessionCommand command)
        {var result=Commit(await Execute(command));Check.True(result.Result!=LocalGameplayStatus.Rejected,result.Reason??"Quest rejected");account=result.Account;assets=result.Assets!;}
        await Apply(new LocalQuestAcceptCommand(3698));
        await Apply(new LocalQuestAcceptCommand(3758));await Apply(new LocalQuestTriggerCommand(3758,0,0));
        await Apply(new LocalQuestCompleteCommand(3758));await Apply(new LocalQuestAcceptCommand(3759));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,catalog));
        var moved=account.Selected! with {Town=14,Area=1,X=1397,Y=210};
        var arrived=LocalQuestTownRange.Advance(account.Selected!,moved,[last],new SloughScene());
        Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[3759],last));
        account=account with {Selected=arrived};
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        Check.Equal(0U,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        var projection=LocalQuestsModule.ProjectionPackets(account.Selected!,assets,catalog).Single(p=>p.Opcode==561).Body;
        Check.Bytes([2,0,0,0,0x72,0x0E,0,0,0,0,0xAF,0x0E,0,0,0,0],projection);
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,
            assets with {Receipts=assets.Receipts.Remove("quest:3758")},parent,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,
            new QuestCatalog(parent,first with {Hash=new('B',64)},last)));
        foreach(var invalid in new[]{last with {Data=[59,50,50]},last with {Parent=3670},last with {Kind=LocalQuestKind.MeetNpc}})
            Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,invalid)));
        Check.Equal(last,LocalQuestTownHandInParent.RequireCompleted(account.Selected!,assets,parent,catalog));
    }
}

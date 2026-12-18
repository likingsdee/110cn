using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // I-0121：3851「能源熔炉」= 副本首子 3852（副本 193 清图 70486，已在副本里完成，
    // 回执带 run id + room-clear 收据）+ 城镇末子 3853（回城找梅丽 347 的 MeetNpc）。
    // 客户端在梅丽处只发父任务 trigger=0 确认；白名单确认后 Remaining 归零，客户端才会
    // 继续发父任务完成，服务端在同一事务里联合完成 3853+3851。
    private static async Task EnergyFurnaceParent()
    {
        var parent=LocalQuestCatalog.Parse(3851,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3852 3853\n[/int data]")
            +"[dungeon info]\n193 -1\n[/dungeon info]\n");
        var first=LocalQuestCatalog.Parse(3852,MeetNpc.Replace("[normal]","[sub]").Replace("meet npc","clear map")
            .Replace("100\n[/int data]","70486\n[/int data]")+"[dungeon info]\n193 -1\n[/dungeon info]\n[main quest]\n3851\n");
        var last=LocalQuestCatalog.Parse(3853,MeetNpc.Replace("[normal]","[sub]")
            .Replace("100\n[/int data]","347\n[/int data]")+"[main quest]\n3851\n");
        var catalog=new QuestCatalog(parent,first,last){Award=0};
        Check.True(LocalQuestTownHandInParent.Supported(parent,catalog));
        Check.True(first.DestinationDungeons.SequenceEqual(new[]{193}));
        Check.True(first.Data.SequenceEqual(new[]{70486}));
        Check.True(!LocalQuestTownHandInParent.Supported(parent with {Data=[3852]},catalog));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first with {DestinationDungeons=[194]},last)));
        Check.True(!LocalQuestTownHandInParent.Supported(parent,new QuestCatalog(parent,first,last with {Data=[348]})));

        await using var seeded=await Seed("ENERGYFURNACE",true);
        var account=seeded.Account;var store=seeded.Store;
        var baseCharacter=account.Selected!;
        var assets=await store.ReadAssetsAsync(account,default);
        assets=assets with {Revision=assets.Revision+1};
        var runId=Guid.NewGuid();
        var deathKey="dungeon-death:"+runId.ToString("N")+":1:3:2:924";
        var deathInput="{\"RunId\":\""+runId+"\",\"Dungeon\":193,\"Maps\":[70458,70485,70486]}";
        var deathResult="{\"RoomCleared\":true}";
        var childInput=JsonSerializer.Serialize(new LocalQuestCompleteCommand(3852));
        var childResult=JsonSerializer.Serialize(new LocalQuestCompletionReceipt(3852,first.Hash,0,85,0,0,[])
            {DungeonRunId=runId});
        assets=assets with {Receipts=assets.Receipts
            .SetItem("quest:3852",new LocalRewardReceipt("quest:3852",childInput,childResult,assets.Revision))
            .SetItem(deathKey,new LocalRewardReceipt(deathKey,deathInput,deathResult,assets.Revision))};
        var character=baseCharacter with {Gameplay=baseCharacter.Gameplay with {Quests=baseCharacter.Gameplay.Quests with
        {
            Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(3851,new LocalActiveQuest(parent.Hash,[1],ImmutableHashSet<string>.Empty))
                .Add(3853,new LocalActiveQuest(last.Hash,[0],ImmutableHashSet<string>.Empty,NpcMet:true)),
            Cleared=baseCharacter.Gameplay.Quests.Cleared.Add(3852,1)
        }}};
        LocalQuestDefinition? terminal=null;string? error=null;
        try{terminal=LocalQuestTownHandInParent.RequireCompleted(character,assets,parent,catalog);}
        catch(InvalidDataException ex){error=ex.Message;}
        Check.True(error is null,error??"");
        Check.Equal(last,terminal);
        Check.Equal(0U,LocalQuestsRules.Remaining(character,assets,parent,catalog));
        // 缺该 run 的房间清空死亡收据时不能凭 quest: 回执放行。
        Check.Throws<InvalidDataException>(()=>LocalQuestTownHandInParent.RequireCompleted(character,
            assets with {Receipts=assets.Receipts.Remove(deathKey)},parent,catalog));
        // 客户端在梅丽处只发父任务 trigger=0 确认；这一步不应抛异常。
        Check.True(ReferenceEquals(character,LocalQuestsRules.Trigger(character,assets,parent,0,0,catalog)));
    }
}

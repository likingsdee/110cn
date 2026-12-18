using System.Text.Json;

namespace Serve100.Game;

// Native subtype-2 completion addresses the parent of its last child.
// Keep these town completions bound to the confirmed resource chains.
public static class LocalQuestTownHandInParent
{
    // I-0095: the "first child is MeetNpc without materials" shape used to live in the common
    // prefix. 3617 and 3729 start with a SeekAndMeetNpc hand-in child, so the shape check moved
    // into the 3249/3286 branches where it actually belongs. The shared prefix keeps only the
    // chain shape (parent/sub bounds, single data row sequence, two children).
    public static bool Supported(LocalQuestDefinition q,ILocalQuestCatalog catalog)=>DungeonThenTown(q,catalog)||(q.Parent==0&&q.Grade=="epic"&&q.Kind==LocalQuestKind.QuestClear&&q.Subtype==2
        &&q.UnsupportedReason is null&&q.Materials.IsEmpty&&q.AwakeningAward is null&&q.DestinationDungeons.IsEmpty
        &&q.Children.Length==2&&q.Data.SequenceEqual(q.Children.Select(id=>(int)id))
        &&catalog.Get(q.Children[0]) is {} first&&Child(first,q.Id)
        &&catalog.Get(q.Children[1]) is {} last&&Child(last,q.Id)
        &&(q.Id==3249&&q.Children.SequenceEqual(new ushort[]{3609,3610})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Materials.IsEmpty&&first.Data.SequenceEqual(new[]{303})
            &&last.Kind==LocalQuestKind.SeekAndMeetNpc&&last.Data.SequenceEqual(new[]{10164786,1,303})
            &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164786,1)})
            ||q.Id==3286&&q.Children.SequenceEqual(new ushort[]{3613,3614})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Materials.IsEmpty&&first.Data.SequenceEqual(new[]{41})
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{40})&&last.Materials.IsEmpty
            // I-0102: 3670 identity exposed. Meet Iris (126) then Seria (28), both plain MeetNpc.
            ||q.Id==3670&&q.Children.SequenceEqual(new ushort[]{3694,3695})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{126})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{28})&&last.Materials.IsEmpty
            // I-0095: 3617 go to Shonan. Hand 3150x50 + 3020x30 to Kargon, then deliver
            // Aganzo's letter (10164779) to Noyu (122). The client only fires trigger 0/0x20,
            // so the parent has to be projected as completable from this whitelist.
            ||q.Id==3617&&q.Children.SequenceEqual(new ushort[]{3680,3681})
            &&first.Kind==LocalQuestKind.SeekAndMeetNpc&&first.Data.SequenceEqual(new[]{3150,50,3020,30,11})
            &&first.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(3150,50),new LocalQuestItemRequirement(3020,30)})
            &&last.Kind==LocalQuestKind.SeekAndMeetNpc&&last.Data.SequenceEqual(new[]{10164779,1,122})
            &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164779,1)})
            // I-0103: 3698 go to Sman industrial base. Nibel (59), then reach range (78,50,50).
            // 3759 is a legal subtype=0 ReachRange child, admitted by Child below.
            ||q.Id==3698&&q.Children.SequenceEqual(new ushort[]{3758,3759})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{59})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.ReachRange&&last.Data.SequenceEqual(new[]{78,50,50})&&last.Materials.IsEmpty
            // I-0104: 3699 people of Sman. Nibel (76) then Pera Vien (77), both MeetNpc.
            // The parent carries job/growth tiered reward rows handled by the shared transaction.
            ||q.Id==3699&&q.Children.SequenceEqual(new ushort[]{3760,3761})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{76})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{77})&&last.Materials.IsEmpty
            // I-0105: 3729 dangerous research. Visit Mathias (79) then hand in four cube types
            // x200 each. The client only fires trigger=0x10 at the NPC, so the parent completion
            // settles and debits the materials from the same transaction.
            ||q.Id==3729&&q.Children.SequenceEqual(new ushort[]{3762,3763})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{79})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.SeekAndMeetNpc&&last.Data.SequenceEqual(new[]{3033,200,3034,200,3035,200,3036,200,79})
            &&last.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(3033,200),new LocalQuestItemRequirement(3034,200),new LocalQuestItemRequirement(3035,200),new LocalQuestItemRequirement(3036,200)})
            // 3736「转交魔刹石」：先把50个研究用魔刹石交给贝伦·博内哥特(136)，
            // 再拜访尼贝尔(76)。客户端在尼贝尔处先发父任务 trigger=0 确认，
            // 白名单通过后才会继续发父任务完成；缺这条会卡在“点完成没反应”。
            ||q.Id==3736&&q.Children.SequenceEqual(new ushort[]{3764,3765})
            &&first.Kind==LocalQuestKind.SeekAndMeetNpc&&first.Data.SequenceEqual(new[]{10164801,50,136})
            &&first.Materials.SequenceEqual(new[]{new LocalQuestItemRequirement(10164801,50)})
            &&last.Kind==LocalQuestKind.MeetNpc&&last.Data.SequenceEqual(new[]{76})&&last.Materials.IsEmpty
            // I-0118: 3830「为了前往寂静城」：先在宫殿见皇女艾丽婕(133)，再到达克洛诺斯岛
            // 临时机场的纳维罗·尤尔根(344)范围。客户端到达后只发父任务 trigger=0 确认，
            // 不投影完成按钮、也不发子任务完成；白名单把父任务 Remaining 归零后才会继续完成。
            ||q.Id==3830&&q.Children.SequenceEqual(new ushort[]{3831,3832})
            &&first.Kind==LocalQuestKind.MeetNpc&&first.Data.SequenceEqual(new[]{133})&&first.Materials.IsEmpty
            &&last.Kind==LocalQuestKind.ReachRange&&last.Subtype==0&&last.Data.SequenceEqual(new[]{344,200,200})&&last.Materials.IsEmpty));

    // I-0121：3851「能源熔炉」是“副本首子 + 城镇末子”的混合链——3852 是在副本 193
    // 里清图（ClearMap 70486）完成的子任务，3853 是回城找梅丽(347)的 MeetNpc 末子。
    // 客户端在梅丽处只发父任务 trigger=0 确认；白名单把父任务 Remaining 归零后，
    // 客户端才会继续发父任务完成，服务端在同一事务里联合完成 3853+3851。
    private static bool DungeonThenTown(LocalQuestDefinition q,ILocalQuestCatalog catalog)
        =>q.Id==3851&&q.Parent==0&&q.Grade=="epic"&&q.Kind==LocalQuestKind.QuestClear&&q.Subtype==2
            &&q.UnsupportedReason is null&&q.Materials.IsEmpty&&q.AwakeningAward is null&&q.DestinationDungeons.SequenceEqual(new[]{193})
            &&q.Children.Length==2&&q.Data.SequenceEqual(q.Children.Select(id=>(int)id))
            &&q.Children.SequenceEqual(new ushort[]{3852,3853})
            &&catalog.Get(3852) is {Parent:3851,Grade:"sub",Kind:LocalQuestKind.ClearMap,Subtype:-1} first
            &&first.Materials.IsEmpty&&first.AwakeningAward is null&&first.UnsupportedReason is null
            &&first.Data.SequenceEqual(new[]{70486})&&first.DestinationDungeons.SequenceEqual(new[]{193})
            &&catalog.Get(3853) is {Parent:3851,Grade:"sub",Kind:LocalQuestKind.MeetNpc,Subtype:-1} last
            &&last.Materials.IsEmpty&&last.AwakeningAward is null&&last.UnsupportedReason is null
            &&last.Data.SequenceEqual(new[]{347})&&last.DestinationDungeons.IsEmpty;

    // 3759 是 3698 的第二个子任务、3832 是 3830 的第二个子任务：ReachRange subtype=0
    // （到达 NPC 范围），其余城镇交任务子目标仍必须是普通 subtype=-1。
    private static bool Child(LocalQuestDefinition q,ushort parent)=>q.Parent==parent&&q.Grade=="sub"
        &&(q.Subtype==-1||q.Id==3759&&q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0
            ||q.Id==3832&&q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0)
        &&q.UnsupportedReason is null&&q.AwakeningAward is null&&q.DestinationDungeons.IsEmpty;

    public static bool Ready(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        try{RequireCompleted(c,assets,q,catalog);return true;}
        catch(InvalidDataException){return false;}
    }

    public static LocalQuestDefinition? RequireCompleted(LocalCharacter c,LocalAssetsSnapshot assets,
        LocalQuestDefinition q,ILocalQuestCatalog catalog)
    {
        if(DungeonThenTown(q,catalog))
        {
            if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var chain))
                throw new InvalidDataException("Town hand-in parent has no supported active chain");
            LocalQuestsRules.ValidateActive(q,chain);
            var dungeonChild=catalog.Get(q.Children[0])!;var townLast=catalog.Get(q.Children[1])!;
            RequireDungeonReceipt(c,assets,dungeonChild);
            if(c.Gameplay.Quests.Cleared.GetValueOrDefault(townLast.Id)!=0)
            {RequireReceipt(c,assets,townLast);return null;}
            if(LocalQuestsRules.AcceptanceIssue(c,townLast,catalog) is {} townIssue)throw new InvalidDataException(townIssue);
            if(LocalQuestsRules.Remaining(c,assets,townLast,catalog)!=0)
                throw new InvalidDataException("Town hand-in terminal objective is not complete");
            return townLast;
        }
        if(!Supported(q,catalog)||!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))
            throw new InvalidDataException("Town hand-in parent has no supported active chain");
        LocalQuestsRules.ValidateActive(q,active);
        RequireReceipt(c,assets,catalog.Get(q.Children[0])!);
        var last=catalog.Get(q.Children[^1])!;
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(last.Id)!=0)
        {RequireReceipt(c,assets,last);return null;}
        if(LocalQuestsRules.AcceptanceIssue(c,last,catalog) is {} issue)throw new InvalidDataException(issue);
        if(LocalQuestsRules.Remaining(c,assets,last,catalog)!=0)
            throw new InvalidDataException("Town hand-in terminal objective is not complete");
        return last;
    }

    private static void RequireReceipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        if(LocalQuestsRules.ChildCompletion(c,assets,child) is not {DungeonRunId:var run}||run!=Guid.Empty)
            throw new InvalidDataException("Town hand-in child has no matching permanent completion receipt");
    }

    // 副本首子（如 3852 ClearMap 70486）的完成回执必须带 run id，并且该 run 里存在
    // 命中子目标 map 的已提交房间清空死亡收据，证明它是副本清图推进而不是客户端伪造。
    private static void RequireDungeonReceipt(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition child)
    {
        var receipt=LocalQuestsRules.ChildCompletion(c,assets,child);
        if(receipt is null||receipt.DungeonRunId==Guid.Empty||child.Kind!=LocalQuestKind.ClearMap
            ||child.Data.Length!=1||child.DestinationDungeons.Length!=1)
            throw new InvalidDataException("Town hand-in dungeon child has no matching run completion source");
        Guid runId=receipt.DungeonRunId;
        string prefix="dungeon-death:"+runId.ToString("N")+":";
        uint dungeon=checked((uint)child.DestinationDungeons[0]),map=checked((uint)child.Data[0]);
        foreach(var pair in assets.Receipts)
        {
            if(!pair.Key.StartsWith(prefix,StringComparison.Ordinal))continue;
            try
            {
                using var input=JsonDocument.Parse(pair.Value.Input);
                var root=input.RootElement;
                if(!root.TryGetProperty("RunId",out var gotRun)||gotRun.ValueKind!=JsonValueKind.String
                    ||gotRun.GetGuid()!=runId)continue;
                if(!root.TryGetProperty("Dungeon",out var gotDungeon)||gotDungeon.ValueKind!=JsonValueKind.Number
                    ||gotDungeon.GetUInt32()!=dungeon)continue;
                if(!root.TryGetProperty("Maps",out var maps)||maps.ValueKind!=JsonValueKind.Array
                    ||!maps.EnumerateArray().Any(e=>e.ValueKind==JsonValueKind.Number&&e.GetUInt32()==map))continue;
                using var result=JsonDocument.Parse(pair.Value.Result);
                if(!result.RootElement.TryGetProperty("RoomCleared",out var cleared)
                    ||cleared.ValueKind!=JsonValueKind.True)continue;
                return;
            }
            catch(JsonException){ }
        }
        throw new InvalidDataException("Town hand-in dungeon child lacks its committed room clear source");
    }
}

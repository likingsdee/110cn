using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string AsuraProgressPolicy="110cn-asura-mainline-slots/v1";
    private sealed record GiftProgressionCatalog(LocalQuestCatalog Quests,ImmutableArray<LocalQuestTicketDefinition> Tickets);
    private static GiftProgressionCatalog PrepareGiftProgression(PvfResourceProvider resources)
    {
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var index=resources.ReadIndex("stackable",resources.BudgetPolicy.MaxListBytes).Entries;
        var tickets=ImmutableArray.CreateBuilder<LocalQuestTicketDefinition>();
        foreach(var (id,targets) in new (uint Id,uint[] Targets)[]{(490016730,[674,649]),(490016731,[675,650]),(490016732,[2635,2636])})
        {
            string path=index[id];
            var ticket=LocalQuestTicketResources.Parse(id,resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes),resources.ReadRawSha256Cached(path),true);
            if(ticket.Kind!=LocalQuestTicketKind.AnyQuest||ticket.NativeAction!=130||!ticket.Arguments.SequenceEqual(targets)
                ||ticket.UnsupportedReason is not null||targets.Any(q=>!quests.TicketQuests.Any(row=>row.Id==q&&row.EquipmentSlotQuest)))
                throw new InvalidDataException("Gift slot completion requires the exact target PVF coupon and quest contracts");
            tickets.Add(ticket);
        }
        return new(quests,tickets.ToImmutable());
    }
    private sealed class GiftSlotSkills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>throw new InvalidDataException("Equipment-slot completion attempted an unrelated skill mutation");
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>throw new InvalidDataException("Equipment-slot completion attempted a skill reset");
    }
    private static LocalCharacter CompleteGiftProgression(LocalCharacter before,GiftProgressionCatalog catalog,CancellationToken token)
    {
        if(before.Job!=0||before.Level!=110||!before.Gameplay.Initialized||before.Gameplay.Progression.GrowType!=0x34)
            throw new InvalidDataException("Gift progression is limited to an initialized level110 third-awakened Asura");
        var chapter=LocalPastQuestsRules.FindClient110Chapter("all_110_done")??throw new InvalidDataException("Official110 chapter completion policy is absent");
        var next=LocalPastQuestsRules.AdvanceToChapter(before,catalog.Quests.PastQuests,chapter.StopAtQuestId,token);
        foreach(var ticket in catalog.Tickets)
        {
            if(ticket.Arguments.All(id=>next.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)id)!=0))continue;
            var result=LocalQuestTicketRules.Complete(next,ticket,catalog.Quests.TicketQuests,new GiftSlotSkills(),token);
            if(result.Gold!=0||!result.Titles.IsEmpty||!result.FunctionalItems.IsEmpty||result.Completed.Any(id=>!ticket.Arguments.Contains(id)))
                throw new InvalidDataException("Gift equipment-slot coupon produced an unrelated reward or quest");
            next=result.Character;
        }
        if(LocalEquipmentSlotRules.UnlockMask(next.Gameplay.Quests)!=0x13||next.Gameplay.Quests.Cleared.GetValueOrDefault(chapter.StopAtQuestId)==0)
            throw new InvalidDataException("Gift progression did not reach the real110 mainline endpoint and all three equipment slots");
        foreach(var (id,flag) in before.Gameplay.Quests.Cleared.Where(p=>p.Value!=0))
            if(next.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=flag)
                throw new InvalidDataException("Official chapter completion would overwrite a saved quest answer; retain the original progress for review");
        foreach(var (id,activeQuest) in before.Gameplay.Quests.Active)
            if(activeQuest.Answer is {} answer&&next.Gameplay.Quests.Cleared.GetValueOrDefault(id) is byte flag&&flag!=0&&flag!=answer+1)
                throw new InvalidDataException("Official chapter completion would overwrite an active quest answer; retain the original progress for review");
        var allowed=catalog.Quests.PastQuests.Select(q=>q.Id).Concat(LocalQuestsRules.Client110Level100PrerequisiteQuests)
            .Concat(catalog.Tickets.SelectMany(t=>t.Arguments.Select(id=>(ushort)id))).ToHashSet();
        foreach(var id in next.Gameplay.Quests.Cleared.Where(p=>p.Value!=0&&before.Gameplay.Quests.Cleared.GetValueOrDefault(p.Key)==0).Select(p=>p.Key))
            if(!allowed.Contains(id))throw new InvalidDataException("Chapter completion introduced a quest outside its prepared mainline or slot scope");
        // Chapter cleanup may also remove stale completed side quests. Keep those unrelated active rows.
        var active=before.Gameplay.Quests.Active.RemoveRange(before.Gameplay.Quests.Active.Keys.Where(id=>allowed.Contains(id)&&next.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0));
        next=next with {Gameplay=next.Gameplay with {Quests=next.Gameplay.Quests with {Active=active}}};
        if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(before.Gameplay),JsonSerializer.SerializeToNode(next.Gameplay with {Quests=before.Gameplay.Quests})))
            throw new InvalidDataException("Gift progression cannot change skills, points, assets or unrelated gameplay");
        return next;
    }
    private static byte[] PatchGiftProgressionJson(Row row,GiftProgressionCatalog catalog,CancellationToken token)
    {
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(row,"gameplay_json"))??throw new InvalidDataException("Gift gameplay is absent");
        var before=new LocalCharacter((ushort)Number(row,"id"),(byte)Number(row,"storage_slot"),Convert.ToString(Value(Field(row,"name")))!,
            (byte)Number(row,"job"),(byte)Number(row,"level"),(uint)Number(row,"created"),Number(row,"revision"),
            JsonSerializer.Deserialize<LocalCharacterStats>(Blob(row,"stats_json"))!,0,0,0,0,0,0,Utf8(row,"resource_hash")){Gameplay=profile};
        var next=CompleteGiftProgression(before,catalog,token).Gameplay.Quests;
        var json=JsonNode.Parse(Blob(row,"gameplay_json"))!.AsObject();var original=json.DeepClone();
        var quests=json["Quests"] as JsonObject;
        if(quests is null){quests=JsonSerializer.SerializeToNode(profile.Quests)!.AsObject();json["Quests"]=quests;}
        var cleared=quests["Cleared"] as JsonObject??new JsonObject();if(quests["Cleared"] is null)quests["Cleared"]=cleared;
        foreach(var (id,flag) in next.Cleared)
            if(profile.Quests.Cleared.GetValueOrDefault(id)!=flag)cleared[id.ToString(System.Globalization.CultureInfo.InvariantCulture)]=flag;
        if(quests["Active"] is JsonObject active)
            foreach(var id in profile.Quests.Active.Keys.Except(next.Active.Keys))active.Remove(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(JsonNode.DeepEquals(original,json))return Blob(row,"gameplay_json");
        return JsonSerializer.SerializeToUtf8Bytes(json);
    }
}

using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalExpertJobRules
{
    public static byte EnrollmentJob(ushort id)=>id switch {2702=>1,2708=>2,2710=>3,2712=>4,_=>0};
    public static bool IsProfessionQuest(ushort id)=>EnrollmentJob(id)!=0
        ||id is 11007 or 11019 or 11009 or 11013 or 11014 or 11015 or 11016 or 11017 or 11018 or 10020 or 10021;

    public static string QuestCompletionKey(LocalGameplayProfile profile,ushort id)
        =>profile.ExpertJobGiveUpCount!=0&&IsProfessionQuest(id)
            ?FormattableString.Invariant($"quest:{id}:expert:{profile.ExpertJobGiveUpCount}")
            :LocalDailyQuestRules.StandardCompletionKey(profile.Quests,id);
    public static bool Same(LocalExpertJobState? left,LocalExpertJobState? right)
        =>ReferenceEquals(left,right)||left is not null&&right is not null&&left.Job==right.Job&&left.Level==right.Level
            &&left.Experience==right.Experience&&left.Durability==right.Durability&&left.MachineLevel==right.MachineLevel&&left.Recipes is not null&&right.Recipes is not null&&left.Recipes.SetEquals(right.Recipes);
    public static void Validate(LocalExpertJobState? state)
    {
        if(state is not null&&(state.Job is <1 or >4||state.Level is <1 or >11||state.MachineLevel is <1 or >11||state.Recipes is null
            ||state.Recipes.Count>4096||state.Recipes.Contains(0)))
            throw new InvalidDataException("Invalid durable expert-job state");
    }
    public static string? AcceptanceIssue(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(quest.ExpertJobAward==0)return null;
        if(quest.ExpertJobAward!=EnrollmentJob(quest.Id)||quest.ExpertJobInitialState is not {Level:1,Experience:0} state
            ||state.Job!=quest.ExpertJobAward||state.Recipes is null)
            return "Expert-job enrollment has no frozen initial state";
        if(character.Gameplay.ExpertJob is not null)return "Character already has an expert job";
        if(character.Level<20)return "Expert-job enrollment requires level20";
        if(character.Gameplay.Quests.Active.Keys.Any(id=>id!=quest.Id&&EnrollmentJob(id)!=0)
            ||character.Gameplay.Quests.Cleared.Any(pair=>pair.Value!=0&&EnrollmentJob(pair.Key)!=0))
            return "Another expert-job enrollment is active or cleared";
        return null;
    }
    public static void ValidateCompletion(LocalCharacter character,LocalQuestDefinition quest,LocalQuestCompletionReceipt receipt)
    {
        if(quest.ExpertJobAward==0)
        {
            if(receipt.ExpertJob is not null)throw new InvalidDataException("Ordinary quest receipt contains an expert-job award");
            return;
        }
        // Later production may advance level, durability and recipes; replay only
        // checks the immutable enrollment award and current profession identity.
        if(character.Gameplay.ExpertJob?.Job!=quest.ExpertJobAward||!Same(receipt.ExpertJob,quest.ExpertJobInitialState))
            throw new InvalidDataException("Expert-job receipt does not match the saved profession and enrollment award");
    }
    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,bool expertJobOperation=false)
    {
        var previous=account.Selected!;var old=previous.Gameplay.ExpertJob;var state=character.Gameplay.ExpertJob;
        Validate(state);
        if(expertJobOperation)return; // Only the dedicated writer sets this after replaying its full typed proof.
        if(previous.Gameplay.ExpertJobGiveUpCount!=character.Gameplay.ExpertJobGiveUpCount)
            throw new InvalidDataException("Expert-job give-up count requires a dedicated operation proof");
        if(Same(old,state))return;
        if(old is not null||state is not {Level:1,Experience:0,MachineLevel:1}||previous.Level<20)
            throw new InvalidDataException("Expert-job changes require enrollment or a dedicated operation proof");
        ushort skill=LocalExpertJobSkills.SkillId(state.Job);
        if(!LocalSkillStyles.Page(character.Gameplay,0).Skills.Any(row=>row.Id==skill)
            ||!LocalSkillStyles.Page(character.Gameplay,1).Skills.Any(row=>row.Id==skill))
            throw new InvalidDataException("Expert-job enrollment requires its skill on both ordinary pages");
        ushort id=state.Job switch {1=>2702,2=>2708,3=>2710,4=>2712,_=>0};
        string key=QuestCompletionKey(previous.Gameplay,id);
        if(!previous.Gameplay.Quests.Active.TryGetValue(id,out var active)||previous.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0
            ||character.Gameplay.Quests.Active.ContainsKey(id)||character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=1
            ||previous.Gameplay.Quests.Active.Keys.Any(other=>other!=id&&EnrollmentJob(other)!=0)
            ||previous.Gameplay.Quests.Cleared.Any(pair=>EnrollmentJob(pair.Key)!=0&&pair.Value!=0)
            ||before.Receipts.ContainsKey(key)||!next.Receipts.TryGetValue(key,out var receipt))
            throw new InvalidDataException("Expert-job enrollment requires its active objective and new completion receipt");
        LocalQuestCompletionReceipt frozen;
        LocalQuestCompleteCommand input;
        try
        {
            frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)??throw new InvalidDataException("Missing enrollment result");
            input=JsonSerializer.Deserialize<LocalQuestCompleteCommand>(receipt.Input)??throw new InvalidDataException("Missing enrollment input");
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid enrollment receipt",ex);}
        if(input.Id!=id||input.Selection!=ushort.MaxValue||input.Multiplier!=1||input.Tail!=ushort.MaxValue
            ||frozen.QuestId!=id||frozen.ObjectiveHash!=active.ObjectiveHash||!Same(frozen.ExpertJob,state)
            ||frozen.Rewards.IsDefault||!frozen.Rewards.IsEmpty||frozen.DungeonRunId!=Guid.Empty)
            throw new InvalidDataException("Expert-job enrollment receipt differs from its frozen objective");
        var materials=LocalItemRules.All(before).Where(item=>item.Location==0&&item.Template.TemplateId==3037).OrderBy(item=>item.Slot);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint left=100;
        foreach(var item in materials)
        {
            uint take=Math.Min(left,item.Count);if(take!=0)debits.Add(new(item.InstanceId,take,item));left-=take;if(left==0)break;
        }
        if(left!=0)throw new InvalidDataException("Expert-job enrollment requires100 clear cubes");
        var expected=LocalAssetsRules.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:frozen.GoldAward),
            new(key,receipt.Input,receipt.Result),character);
        if(!LocalItemRules.SameAssets(expected,next))throw new InvalidDataException("Expert-job enrollment must atomically pay exactly its materials and retain other assets");
    }
}

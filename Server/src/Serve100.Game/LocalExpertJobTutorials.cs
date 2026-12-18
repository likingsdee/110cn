using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalExpertJobTutorialCatalog
{
    LocalQuestDefinition? FindTutorial(ushort id);
}
public sealed record LocalExpertJobTutorialCredit(ushort QuestId,string ObjectiveHash,byte Job,uint GiveUpCount,
    string Acceptance,ushort Character,LocalExpertJobOperation Operation,bool Shop);

public static class LocalExpertJobTutorialRules
{
    public static byte Job(ushort id)=>id switch
    {
        11007 or 11019 or 11009=>1,11013 or 11014 or 11015=>2,
        10020 or 10021=>3,11016 or 11017 or 11018=>4,_=>0
    };
    public static bool DialogueOrCollection(ushort id)=>id is 11007 or 11019 or 11013 or 11014 or 11016 or 11017 or 10020;
    public static bool Teaching(ushort id)=>id is 11009 or 11015 or 11018 or 10021;
    public static ushort TeachingQuest(byte job)=>job switch {1=>11009,2=>11015,3=>10021,4=>11018,_=>0};
    public static string? Eligibility(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(quest.ExpertTutorialJob==0)return null;
        if(quest.ExpertTutorialJob!=Job(quest.Id))return "Profession tutorial has no matching qualification";
        return character.Gameplay.ExpertJob?.Job==quest.ExpertTutorialJob?null:"Profession tutorial requires its enrolled profession";
    }
    private const string Accepted="expert-accept:",Fact="expert-tutorial:";
    private static bool Matches(byte job,LocalExpertJobOperation operation,bool shop)=>job switch
    {
        1=>operation==LocalExpertJobOperation.Enchant,
        2 or 4=>!shop&&operation==LocalExpertJobOperation.Craft,
        3=>!shop&&operation==LocalExpertJobOperation.Disassemble,
        _=>false
    };
    // Called inside the authoritative operation plan, before its full transaction
    // proof is frozen. Failed attempts and unrelated profession actions are inert.
    public static (LocalCharacter Character,LocalExpertJobResult Result) Advance(LocalCharacter character,
        ILocalExpertJobCatalog catalog,LocalExpertJobOperation operation,LocalExpertJobResult result,string receiptKey,bool shop=false)
    {
        byte job=character.Gameplay.ExpertJob?.Job??0;ushort id=TeachingQuest(job);
        if(result.Successes==0||!Matches(job,operation,shop)||catalog is not ILocalExpertJobTutorialCatalog directory
            ||directory.FindTutorial(id) is not {Kind:LocalQuestKind.ExpertTutorial,UnsupportedReason:null} quest
            ||quest.ExpertTutorialJob!=job||!character.Gameplay.Quests.Active.TryGetValue(id,out var active))return(character,result);
        try{LocalQuestsRules.ValidateActive(quest,active);}catch(InvalidDataException){return(character,result);}
        // Already credited goals do not accumulate action facts or get rebound.
        if(active.Remaining[0]==0&&active.Receipts.Any(key=>key.StartsWith(Fact,StringComparison.Ordinal)))return(character,result);
        var acceptances=active.Receipts.Where(key=>key.StartsWith(Accepted,StringComparison.Ordinal)).ToArray();
        if(acceptances.Length>1)throw new InvalidDataException("Profession tutorial has ambiguous acceptance identity");
        // Old in-flight states retain their hash/count. Only a new real success
        // binds a deterministic identity in the same operation transaction.
        string acceptance=acceptances.SingleOrDefault()??FormattableString.Invariant($"{Accepted}legacy:{character.Id}:{id}:{character.Gameplay.ExpertJobGiveUpCount}:{character.Revision}");
        var credit=new LocalExpertJobTutorialCredit(id,quest.Hash,job,character.Gameplay.ExpertJobGiveUpCount,acceptance,character.Id,operation,shop);
        active=active with {Remaining=[0],Receipts=active.Receipts.Add(acceptance).Add(Fact+receiptKey)};
        var next=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(id,active)}}};
        return(next,result with {Tutorial=credit});
    }
    public static void RequireCompleted(LocalCharacter character,LocalAssetsSnapshot assets,LocalQuestDefinition quest)
    {
        if(!Teaching(quest.Id)||quest.Kind!=LocalQuestKind.ExpertTutorial||Eligibility(character,quest) is not null
            ||!character.Gameplay.Quests.Active.TryGetValue(quest.Id,out var active))
            throw new InvalidDataException("Profession tutorial is not active for its profession");
        LocalQuestsRules.ValidateActive(quest,active);
        string[] acceptances=active.Receipts.Where(key=>key.StartsWith(Accepted,StringComparison.Ordinal)).ToArray();
        if(active.Remaining[0]!=0||acceptances.Length!=1)throw new InvalidDataException("Profession tutorial needs a new successful action");
        foreach(string reference in active.Receipts.Where(key=>key.StartsWith(Fact,StringComparison.Ordinal)))
        {
            string key=reference[Fact.Length..];
            if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision)continue;
            try
            {
                var outcome=JsonSerializer.Deserialize<LocalExpertJobResult>(receipt.Result);
                var input=JsonSerializer.Deserialize<ActionInput>(receipt.Input);var credit=outcome?.Tutorial;
                if(outcome is not {Successes:>0}||credit is null||input?.Request is not {} request||credit.QuestId!=quest.Id
                    ||credit.ObjectiveHash!=quest.Hash||credit.Job!=quest.ExpertTutorialJob||credit.Character!=character.Id
                    ||credit.GiveUpCount!=character.Gameplay.ExpertJobGiveUpCount||credit.Acceptance!=acceptances[0]
                    ||!Matches(credit.Job,credit.Operation,credit.Shop)||request.Operation!=credit.Operation
                    ||request.Count is 0 or >100||request.Owner!=0&&request.Owner!=character.Id)continue;
                string[] parts=key.Split(':');
                if(parts.Length<6||parts[0]!=(credit.Shop?"expert-tutorial-shop":"expert-job")
                    ||!ushort.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out ushort owner)||owner!=character.Id
                    ||!long.TryParse(parts[4],NumberStyles.None,CultureInfo.InvariantCulture,out long before)||before!=receipt.Revision-1)continue;
                return;
            }
            catch(JsonException){ /* An old or unrelated receipt is not a successful tutorial action. */ }
        }
        throw new InvalidDataException("Profession tutorial has no durable success for this acceptance");
    }
    private sealed record ActionInput(LocalExpertJobCommand Request);
}

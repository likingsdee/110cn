using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalQuestAnswerCommand(ushort Id,byte Answer) : SessionCommand;

// Question answers are choices, never client-authored progress increments. The
// existing active quest owns the choice; ordinary C34 owns its reward transaction.
public static class LocalQuestQuestions
{
    public static bool Supported(LocalQuestDefinition q)=>q.Kind==LocalQuestKind.Question
        &&q.UnsupportedReason is null&&q.Subtype==-1
        &&q.DestinationDungeons.IsEmpty&&q.Children.IsEmpty
        &&(q.Grade=="epic"&&q.Data.SequenceEqual(new[]{331})
            &&q.QuestionChoices==(q.Id==3868?3:q.Id==3869?2:0)&&q.QuestionChoices>0
            &&q.NpcRangeTarget is {NpcId:331,Town:22,Area:3,X:1369,Y:223} target
            &&target.ResourceHash.Length==64&&target.ResourceHash.All(Uri.IsHexDigit)
            ||q.Client110Verified&&q.Data.Length==1&&q.Data[0]>0
            &&q.QuestionChoices>0
            &&q.NpcRangeTarget is {} target110&&target110.NpcId==(uint)q.Data[0]
            &&target110.ResourceHash.Length==64&&target110.ResourceHash.All(Uri.IsHexDigit));

    private static string AnswerKey(LocalQuestDefinition q,ushort answer)=>$"question-answer:{q.Id}:{q.Hash}:{answer}";
    public static void ValidateActive(LocalQuestDefinition q,LocalActiveQuest active)
    {
        if(!Supported(q)||active.ObjectiveHash!=q.Hash||active.Remaining.IsDefault||active.Remaining.Length!=1||active.Receipts is null
            ||active.Answer is {} answer&&(answer>=q.QuestionChoices||active.Remaining[0]!=0
                ||active.Receipts.Count!=1||!active.Receipts.Contains(AnswerKey(q,answer)))
            ||active.Answer is null&&(active.Remaining[0]!=1||active.Receipts.Count!=0)||active.NpcMet||active.UsedItemCount!=0)
            throw new InvalidDataException("Question state has no matching frozen choice fact");
    }
    public static uint Projection(LocalQuestDefinition q,LocalActiveQuest active)
    {ValidateActive(q,active);return active.Remaining[0];}

    public static byte RequireAnswered(LocalCharacter c,LocalQuestDefinition q)
    {
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Question is not active");
        ValidateActive(q,active);
        return active.Answer is {} answer?checked((byte)answer):throw new InvalidDataException("Question has not been answered");
    }
    public static void RequireScene(LocalCharacter c,LocalQuestDefinition q,ILocalTownRoutes? towns)
    {
        if(!Supported(q))
            throw new InvalidDataException("Question NPC is absent from the current saved town scene");
        var target=q.NpcRangeTarget!;
        bool atScene=towns?.HasNpc(c,target)==true
            ||target.Client110Dynamic&&(target.Town==0||c.Town==target.Town&&c.Area==target.Area&&towns?.AllowsPosition(c,LocalTownRules.Point(c))==true);
        if(!atScene)
            throw new InvalidDataException("Question NPC is absent from the current saved town scene");
    }
    public static void ValidateCompletion(LocalCharacter c,LocalQuestDefinition q,LocalQuestCompletionReceipt receipt)
    {
        if(q.Kind!=LocalQuestKind.Question)
        {if(receipt.QuestionAnswer is not null)throw new InvalidDataException("Non-question receipt contains an answer");return;}
        if(!Supported(q)||receipt.QuestId!=q.Id||receipt.ObjectiveHash!=q.Hash
            ||receipt.QuestionAnswer is not {} answer||answer>=q.QuestionChoices
            ||c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=answer+1||c.Gameplay.Quests.Active.ContainsKey(q.Id))
            throw new InvalidDataException("Completed question differs from its permanent answer receipt");
    }
    public static LocalCharacter Answer(LocalCharacter c,LocalAssetsSnapshot assets,LocalQuestDefinition q,byte answer,
        ILocalQuestCatalog quests,ILocalTownRoutes? towns)
    {
        if(!Supported(q)||answer>=q.QuestionChoices)throw new InvalidDataException("Question answer is outside its frozen choices");
        if(c.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0)
        {
            string key="quest:"+q.Id;
            if(!assets.Receipts.TryGetValue(key,out var stored)||stored.Key!=key||stored.Revision<=0||stored.Revision>assets.Revision
                ||stored.Input!=JsonSerializer.Serialize(new LocalQuestCompleteCommand(q.Id)))
                throw new InvalidDataException("Completed question has no permanent reward receipt");
            LocalQuestCompletionReceipt receipt;
            try{receipt=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(stored.Result)??throw new InvalidDataException("Question receipt is missing");}
            catch(JsonException ex){throw new InvalidDataException("Question receipt is invalid",ex);}
            ValidateCompletion(c,q,receipt);
            if(receipt.QuestionAnswer!=answer)throw new InvalidDataException("Question was completed with a different answer");
            return c;
        }
        if(LocalQuestsRules.AcceptanceIssue(c,q,quests) is {} issue)throw new InvalidDataException(issue);
        RequireScene(c,q,towns);
        if(!c.Gameplay.Quests.Active.TryGetValue(q.Id,out var active))throw new InvalidDataException("Question is not active");
        ValidateActive(q,active);
        if(active.Answer is {} prior)
        {
            if(prior!=answer)throw new InvalidDataException("Question already has a different answer");
            return c;
        }
        var chosen=active with {Answer=answer,Remaining=[0],Receipts=ImmutableHashSet.Create(AnswerKey(q,answer))};
        return c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(q.Id,chosen)}}};
    }
}

public sealed class LocalQuestAnswerExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,ILocalTownRoutes towns,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalQuestAnswerCommand answer)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string? reason=null)=>new("LocalQuestAnswer",
            new LocalGameplayOutcome(status,account,old,QuestId:answer.Id,Reason:reason){QuestReply=LocalQuestReply.AckOnly});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGameplayStatus.Rejected,"Question choices require a ready town");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var q=quests.Get(answer.Id)??throw new InvalidDataException("Unknown question");
            var selected=account.Selected!;var character=LocalQuestQuestions.Answer(selected,before,q,answer.Answer,quests,towns);
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            LocalGameplayOutcome Outcome(LocalAccountSnapshot a,LocalAssetsSnapshot b)
            {
                var confirmation=a.Selected!.Gameplay.Quests.Active.ContainsKey(q.Id)
                    ?replay.Confirm(a,b,q,0,0,null):(replay.Forget(q.Id),LocalQuestReply.AckOnly);
                return new(LocalGameplayStatus.Progressed,a,b,QuestId:answer.Id,Remaining:0,Apply:true)
                    {QuestReplay=confirmation.Item1,QuestReply=confirmation.Item2};
            }
            if(ReferenceEquals(character,selected))return new("LocalQuestAnswer",Outcome(account,before));
            var write=await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalQuestAnswer",Prepared:new LocalGameplayPrepared(write,account,before,character,before,Outcome));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
    }
}

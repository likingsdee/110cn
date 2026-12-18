using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDuelTrainingManualCommand : SessionCommand;

public sealed class LocalDuelTrainingManualExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,
    Func<uint,LocalItemTemplate?> items,ICommandExecutor inner,bool delegatedCombat) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDuelTrainingManualCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGameplayStatus status,string reason)=>new("DuelTrainingManual",
            new LocalGameplayOutcome(status,account,old,QuestId:2674,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGameplayStatus.LeaseLost,"Expired training owner");
        if(!delegatedCombat||!LocalQuestDuelTraining.Ready(account,context.Snapshot.Get<LocalChannelState>(),
            context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGameplayStatus.Rejected,"Manual requires the ranked training scene");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var q=quests.Get(2674)??throw new InvalidDataException("Training quest is unavailable");
            var character=account.Selected!;
            if(!character.Gameplay.Quests.Active.TryGetValue(2674,out var active))throw new InvalidDataException("Training quest is not active");
            LocalQuestDuelTraining.ValidateActive(q,active);
            string acceptance=LocalQuestDuelTraining.AcceptanceKey(active),key="duel-manual:2674:"+acceptance;
            if(active.Remaining[2]==0)
            {
                if(!before.Receipts.TryGetValue(key,out var prior)||prior.Input!=q.Hash||prior.Revision>before.Revision)
                    throw new InvalidDataException("Completed manual stage has no durable grant receipt");
                return new("DuelTrainingManual",new LocalGameplayOutcome(LocalGameplayStatus.Progressed,account,before,
                    QuestId:2674,Remaining:0,Apply:true));
            }
            if(context.Snapshot.Get<LocalArcadeState>()?.QualifiesTraining(account,2674,q.Hash,2,acceptance)!=true)
                throw new InvalidDataException("Manual requires every admitted advanced training round to be won");
            if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Manual receipt conflicts with pending stage");
            var template=items(LocalQuestDuelTraining.Manual)??throw new InvalidDataException("Training manual template is not prepared");
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Training manual is not the frozen stackable material");
            ImmutableArray<LocalAssetGrant> grants=LocalItemRules.All(before).Any(i=>i.Location==0&&i.Template.TemplateId==template.TemplateId&&i.Count>0)
                ?[]:[new(template,1,new(0,0),ImmutableArray.CreateRange(new byte[119]),[])];
            character=LocalQuestDuelTraining.Advance(character,q,2);
            // Local policy: the native empty request has no verified ACK consumer.
            // Grant and stage completion commit together, then bags/tasks project.
            var next=LocalAssetsRules.PlanChange(account,before,[],grants,new(),
                new(key,q.Hash,JsonSerializer.Serialize(new {Quest=2674,Acceptance=acceptance,Manual=template.TemplateId})),character);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,next,token);
            try{return new("DuelTrainingManual",Prepared:new LocalGameplayPrepared(write,account,before,character,next,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Progressed,a,b,QuestId:2674,Remaining:0,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGameplayStatus.LeaseLost,"Expired training owner");}
        catch(LocalEntryPersistenceException ex){return Result(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Result(LocalGameplayStatus.Rejected,"Training manual exceeds inventory bounds");}
    }
}

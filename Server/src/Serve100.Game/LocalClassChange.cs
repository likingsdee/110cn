namespace Serve100.Game;

public sealed record LocalClassChangeCommand(byte Grow) : SessionCommand;

public static class LocalClassChangeRules
{
    public static LocalCharacter Change(LocalCharacter character,byte grow,ILocalSkillCatalog skills,ILocalProgressionCatalog progression)
    {
        if(!character.Gameplay.Initialized||character.Level==0||character.Level>progression.EffectiveMaxLevel
            ||character.Job is >16 or 9 or 10||grow is <1 or >5||!skills.SupportsBranch(character.Job,grow))
            throw new InvalidDataException("Class change requires an initialized character and an existing PVF branch");
        byte current=character.Gameplay.Progression.GrowType;
        if(current==grow)return character;
        if(current!=0)throw new InvalidDataException("First class change cannot replace an existing branch or awakening");
        var profile=LocalSkillsRules.Advance(character.Job,character.Level,character.Gameplay,grow,skills);
        return character with {Gameplay=profile,Stats=progression.Growth(character.Job,character.Level,grow,character.Stats)};
    }
}

public sealed class LocalClassChangeExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,
    ILocalProgressionCatalog progression,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalClassChangeCommand or LocalClassReplacementCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var snapshot=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null,ushort error=7)=>new("LocalClassChange",new LocalGameplayOutcome(status,account,snapshot,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Class change requires a ready town");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var plan=command is LocalClassReplacementCommand replacement
                ?LocalClassReplacementRules.Plan(account.Selected!,before,replacement,skills,progression)
                :new LocalClassReplacementPlan(LocalClassChangeRules.Change(account.Selected!,((LocalClassChangeCommand)command).Grow,skills,progression),before);
            var character=plan.Character;
            // The committed branch is the first-change identity. An exact retry
            // only republishes current state; it never grants skills twice.
            if(ReferenceEquals(character,account.Selected))
                return new("LocalClassChange",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var write=await store.PrepareGameplayChangeAsync(account,before,character,plan.Assets,token);
            try{return new("LocalClassChange",Prepared:new LocalGameplayPrepared(write,account,before,character,plan.Assets,
                (next,assets)=>new LocalGameplayOutcome(LocalGameplayStatus.ClassChanged,next,assets,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message,command is LocalClassReplacementCommand?ex.Code:(ushort)7);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalGameplayStatus.Rejected,"Class change exceeds native character capacity");}
    }
}

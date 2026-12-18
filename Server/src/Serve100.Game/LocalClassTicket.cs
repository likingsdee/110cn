using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalClassTicketCommand(ushort Slot,byte Grow,byte Mode) : SessionCommand;
public sealed record LocalClassTicketDefinition(LocalItemTemplate Template,byte MaximumLevel);

public static class LocalClassTicketRules
{
    public static LocalClassReplacementPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalClassTicketCommand request,
        LocalClassTicketDefinition definition,ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalQuestCatalog quests,long now)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        var profile=character.Gameplay;byte packed=profile.Progression.GrowType;
        var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==request.Slot)
            ??throw new InvalidDataException("Class ticket source slot is empty");
        var template=definition.Template;
        bool lifetime=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null;
        bool jobAllowed=character.Job<16?(template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&template.UsableJobs==ushort.MaxValue;
        if(request.Mode>1||request.Grow is <1 or >5||character.Job is >16 or 9 or 10
            ||!profile.Initialized||profile.Progression.Hp==0||packed>0x35||(packed&15) is <1 or >5
            ||!skills.SupportsBranch(character.Job,request.Grow)||!LocalItemRules.ValidTemplate(template)
            ||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||!LocalItemQuickSlots.OpenInventory(source,assets)
            ||source.InstanceId==Guid.Empty||source.Count==0||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty||source.Attributes.Locked
            ||now<=0||LocalFixedExpirationPolicy.IsExpired(source,now)||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} resourceExpiry&&resourceExpiry<=now
            ||lifetime&&source.Attributes.ExpiresAt is null||character.Level<template.MinimumLevel||character.Level>definition.MaximumLevel
            ||!jobAllowed)
            throw new InvalidDataException("Class ticket source, branch, level, job or lifetime is not qualified");
        foreach(ushort id in profile.Quests.Active.Keys)
        {
            var quest=quests.Get(id)??throw new InvalidDataException("Active quest resource is unavailable for class replacement");
            if(quest.AdvancementChain!=0||quest.AwakeningAward is not null)
                throw new InvalidDataException("Cannot replace a class while an awakening quest is active");
        }
        if((packed&15)==request.Grow)return new(character,assets);
        byte target=(byte)((packed&0xf0)|request.Grow);
        var next=character with {Gameplay=LocalClassReplacementSkills.Replace(character.Job,character.Level,profile,target,skills,
                LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,DateTimeOffset.FromUnixTimeSeconds(now))>0),
            Stats=progression.Growth(character.Job,character.Level,target,character.Stats)};
        var receipt=new LocalRewardReceipt($"class-ticket:{source.InstanceId:N}:{checked(assets.Revision+1)}",
            JsonSerializer.Serialize(new{Request=request,Source=source.InstanceId,Template=template.TemplateId,Hash=template.ResourceHash}),
            JsonSerializer.Serialize(new{Version=1,Before=packed,After=target}));
        var planned=LocalAssetsRules.PlanChange(account,assets,[new(source.InstanceId,1,source)],[],new(),receipt,next);
        return new(next,planned);
    }
}

public sealed class LocalClassTicketExecutor(ILocalAssetsStore store,Func<uint,LocalClassTicketDefinition?> definitions,
    ILocalSkillCatalog skills,ILocalProgressionCatalog progression,ILocalQuestCatalog quests,ILocalTownRoutes towns,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalClassTicketCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null)=>new("LocalClassTicket",new LocalGameplayOutcome(status,account,before,Reason:reason,Error:7));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        try
        {
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            if(townScene is null&&!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                throw new InvalidDataException("Class ticket requires a ready town");
            before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==request.Slot)
                ??throw new InvalidDataException("Class ticket source slot is empty");
            var definition=definitions(source.Template.TemplateId)??throw new InvalidDataException("Class ticket resource is unavailable");
            var plan=LocalClassTicketRules.Plan(account,before,request,definition,skills,progression,quests,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(ReferenceEquals(plan.Character,account.Selected))
                return new("LocalClassTicket",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var write=townScene is null
                ?await store.PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,before,plan.Character,plan.Assets,townScene,token);
            try{return new("LocalClassTicket",Prepared:new LocalGameplayPrepared(write,account,before,plan.Character,plan.Assets,
                (next,assets)=>new LocalGameplayOutcome(LocalGameplayStatus.ClassChanged,next,assets,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalGameplayStatus.Rejected,"Class ticket exceeds native character capacity");}
    }
}

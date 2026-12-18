namespace Serve100.Game;

public sealed partial class LocalBattlePassExecutor
{
    private async ValueTask<CommandEffect> UseExperienceItemAsync(LocalBattlePassExperienceItemCommand request,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalBattlePassExperienceItemStatus status,string? reason=null)=>new("LocalBattlePassExperienceItem",
            new LocalBattlePassExperienceItemOutcome(status,account,before,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalBattlePassExperienceItemStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(definition is null||experienceItems is null||towns is null
            ||LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalBattlePassExperienceItemStatus.Rejected,"Battle Pass experience item requires active resources and a ready town");
        try
        {
            var now=(clock??(()=>DateTimeOffset.UtcNow))();definition.Schedule.RequireActive(now);
            before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            string scene=townScene is null?LocalFatigueItemRules.Scene(account):$"{LocalFatigueItemRules.Scene(account)}:{townScene.TownIdentity}";
            if(context.Snapshot.Get<LocalBattlePassExperienceItemReplay>() is {} replay&&replay.Scene==scene&&replay.Request==request
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return Reject(LocalBattlePassExperienceItemStatus.Replay,"Battle Pass experience item already committed");
            var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==request.Slot)
                ??throw new InvalidDataException("Battle Pass experience item source is empty");
            var item=experienceItems.GetBattlePassExperienceItem(source.Template.TemplateId)
                ??throw new InvalidDataException("Battle Pass experience item resource is unavailable");
            var plan=LocalBattlePassExperienceItemRules.Plan(account,before,request,item,definition,towns,now.ToUnixTimeMilliseconds(),townScene) with {Catalog=experienceItems};
            var write=await store.PrepareBattlePassExperienceItemAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var result=new LocalBattlePassExperienceItemOutcome(LocalBattlePassExperienceItemStatus.Used,write.ProposedAccount,write.ProposedAssets,true,
                    Replay:new(scene,request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision));
                return new("LocalBattlePassExperienceItem",Prepared:new LocalDungeonPreparedEffect(write,new("LocalBattlePassExperienceItem",result),
                    Reject(LocalBattlePassExperienceItemStatus.PersistenceFailure,"Battle Pass experience item commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalBattlePassExperienceItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalBattlePassExperienceItemStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalBattlePassExperienceItemStatus.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalBattlePassExperienceItemStatus.Rejected,"Battle Pass experience exceeds its supported range");}
    }
}

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBattlePassClaimCommand(LocalBattlePassClaim Request,bool AllowMailFallback=false):SessionCommand;
public sealed record LocalBattlePassSocialReadCommand(bool QueryOnly=false):SessionCommand;
public sealed record LocalBattlePassMissionRefreshCommand(bool CountLogin=false):SessionCommand;
public sealed record LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup Group,int MissionId):SessionCommand;
public sealed record LocalBattlePassMissionClaimAllCommand:SessionCommand;
public sealed record LocalBattlePassShopVisitCommand:SessionCommand;
public sealed record LocalBattlePassOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null,bool MailDelivered=false):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>(Status is "Claimed" or "MissionsRefreshed" or "MissionClaimed" or "ShopVisited")&&Assets is not null?[Account,Assets]:[];
}
public sealed partial class LocalBattlePassExecutor(ILocalAssetsStore store,LocalBattlePassDefinition? definition,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,ILocalBattlePassExperienceItemCatalog? experienceItems=null,ILocalTownRoutes? towns=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalBattlePassExperienceItemCommand experience)return await UseExperienceItemAsync(experience,context,token);
        if(command is not (LocalBattlePassClaimCommand or LocalBattlePassSocialReadCommand or LocalBattlePassMissionRefreshCommand or LocalBattlePassMissionClaimCommand or LocalBattlePassMissionClaimAllCommand or LocalBattlePassShopVisitCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string status,string? reason=null)=>new("LocalBattlePass",new LocalBattlePassOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("LeaseLost");
        bool refreshAllowed=command is LocalBattlePassMissionRefreshCommand&&LocalEntryRules.CanTownSync(account);
        bool socialReadAllowed=command is LocalBattlePassSocialReadCommand {QueryOnly:true}&&LocalEntryRules.CanTownSync(account);
        var townScene=refreshAllowed||socialReadAllowed?null:LocalChannelTownScene.CaptureTown(context,account);
        if(definition is null)return Reject("Rejected","Battle Pass resources are unavailable");
        if(!refreshAllowed&&!socialReadAllowed
            &&(LocalChannelTownScene.RequiresScene(context)&&townScene is null
                ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene)))
        {
            var channel=context.Snapshot.Get<LocalChannelState>();
            var raid=context.Snapshot.Get<LocalRaidState>();
            var oculus=context.Snapshot.Get<LocalOculusState>();
            var run=context.Snapshot.Get<LocalDungeonState>();
            bool currentRun=run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==account.Selected?.Id;
            return Reject("Rejected",$"Battle Pass requires a ready town: phase={account.Phase}, channel={channel?.Kind}, ready={channel?.Ready}, pending={channel?.PendingPlacement}, hp={account.Selected?.Gameplay.Progression.Hp}, dungeon={(currentRun?run?.Phase.ToString():null)}, raid={(channel is not null&&raid?.Current(account,channel)==true?raid.Phase.ToString():null)}, oculus={(channel is not null&&oculus?.Current(account,channel)==true?oculus.Phase.ToString():null)}");
        }
        try
        {
            var candidate=assets?.BelongsTo(account)==true?assets:null;
            assets=await store.ReadAssetsAsync(account,candidate,token);LocalAssetsRules.Validate(assets,account);
            if(command is LocalBattlePassSocialReadCommand)
            {
                definition.Schedule.RequireActive((clock??(()=>DateTimeOffset.UtcNow))());
                return Reject("SocialRead");
            }
            var now=(clock??(()=>DateTimeOffset.UtcNow))();LocalAssetsSnapshot planned;string status;
            IPreparedLocalAssetsWrite write;
            LocalCharacter plannedCharacter=account.Selected!;
            bool mailDelivered=false;
            if(command is LocalBattlePassMissionRefreshCommand refresh)
            {
                var plan=LocalBattlePassMissionRules.PlanRefresh(account,assets,definition,now,refresh.CountLogin);
                if(LocalItemRules.SameAssets(assets,plan.Assets))return Reject("MissionsCurrent");
                planned=plan.Assets;status="MissionsRefreshed";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else if(command is LocalBattlePassMissionClaimCommand mission)
            {
                var plan=LocalBattlePassMissionRules.PlanClaim(account,assets,definition,mission.Group,mission.MissionId,now,townScene);
                planned=plan.Assets;status="MissionClaimed";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else if(command is LocalBattlePassMissionClaimAllCommand)
            {
                var plan=LocalBattlePassMissionRules.PlanClaimAll(account,assets,definition,now,townScene);
                planned=plan.Assets;status="MissionClaimed";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else if(command is LocalBattlePassShopVisitCommand)
            {
                var plan=LocalBattlePassMissionRules.PlanShopVisit(account,assets,definition,now,townScene);
                if(LocalItemRules.SameAssets(assets,plan.Assets))return Reject("ShopVisitCurrent");
                planned=plan.Assets;status="ShopVisited";
                write=await store.PrepareBattlePassMissionAsync(account,assets,plan,token);
            }
            else
            {
                var claim=(LocalBattlePassClaimCommand)command;
                var plan=LocalBattlePassRules.Claim(account,assets,claim.Request,definition,templates,now,townScene,claim.AllowMailFallback);
                planned=plan.Assets;status="Claimed";
                plannedCharacter=plan.Character??account.Selected!;
                mailDelivered=plan.MailDelivered;
                write=await store.PrepareBattlePassClaimAsync(account,assets,plan,templates,token);
            }
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plannedCharacter,planned);
                var success=new CommandEffect("LocalBattlePass",new LocalBattlePassOutcome(status,write.ProposedAccount,write.ProposedAssets,MailDelivered:mailDelivered));
                return new("LocalBattlePass",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("PersistenceFailure","Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("LeaseLost");}
        catch(LocalEntryPersistenceException ex){return Reject("PersistenceFailure",ex.Phase);}
        catch(InvalidDataException ex){return Reject("Rejected",ex.Message);}
        catch(OverflowException){return Reject("Rejected","Battle Pass value exceeds native range");}
    }
}

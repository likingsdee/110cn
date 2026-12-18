using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareExpertJobAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalExpertJobPlan plan,CancellationToken token)=>throw new NotSupportedException("Expert jobs require a catalog-revalidated atomic writer");
}
public sealed record LocalExpertJobReplay(LocalExpertJobCommand Request,long Revision,long AccountRevision,string Scene,
    LocalExpertJobOutcome Outcome):IModuleState;
public sealed record LocalExpertJobOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalExpertJobResult? Result=null,string? Reason=null,bool Apply=false,bool LeaseLost=false,LocalExpertJobReplay? Replay=null,bool Replayed=false):IModuleOutcome
{
    public ImmutableArray<LocalAssetGrantResult> Grants {get;init;}=[];
    public string Status=>LeaseLost?"LeaseLost":Result is null?"Rejected":"Completed";
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalExpertJobExecutor(ILocalAssetsStore store,ILocalExpertJobCatalog catalog,ILocalItemTemplates templates,
    ILocalEquipmentCraftCatalog equipment,ILocalCommerceCatalog commerce,ICommandExecutor inner,Func<DateTimeOffset>? clock=null,
    ILocalClient110GrowthCatalog? growth110=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalExpertJobCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(string reason,bool lease=false)=>new("LocalExpertJob",new LocalExpertJobOutcome(account,published,Reason:reason,LeaseLost:lease));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Expert-job owner is retired",true);
        try
        {
            LocalEquipmentCraftRules.RequireTown(account);
            var dungeon=context.Snapshot.Get<LocalDungeonState>();
            if(dungeon?.Current(account)!=true)dungeon=null;
            if(context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                ||dungeon is not null&&!AvailableInDungeon(request.Operation,account,dungeon,context.Snapshot))
                return Reject("Expert operation is unavailable during a scene transition");
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            string scene=$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{dungeon?.RunId}:{dungeon?.Scene?.X}:{dungeon?.Scene?.Y}:{dungeon?.Scene?.MapId}";
            if(context.Snapshot.Get<LocalExpertJobReplay>() is {} replay&&replay.Request.SameRequest(request)&&replay.Scene==scene
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalExpertJob",replay.Outcome with {Account=account,Assets=before,Apply=false,Replayed=true});
            long now=(clock?.Invoke()??DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            var plan=LocalExpertJobOperations.Plan(account,before,request,catalog,templates,equipment,commerce,RandomNumberGenerator.GetInt32(int.MaxValue),now,growth110);
            var write=await store.PrepareExpertJobAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var outcome=new LocalExpertJobOutcome(write.ProposedAccount,write.ProposedAssets,plan.Result,Apply:true){Grants=LocalAssetMutations.Granted(before,write.ProposedAssets)};
                var nextReplay=new LocalExpertJobReplay(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,scene,outcome);
                var success=new CommandEffect("LocalExpertJob",outcome with {Replay=nextReplay});
                var failure=Reject("Expert-job transaction rolled back");
                var after=LocalItemRules.All(plan.Assets).Where(row=>row.InstanceId!=Guid.Empty).ToDictionary(row=>row.InstanceId);
                long? expires=LocalItemRules.All(before).Where(row=>!after.TryGetValue(row.InstanceId,out var retained)||retained.Count<row.Count
                        ||request.Operation==LocalExpertJobOperation.Extract&&row.Location==0&&row.Slot==request.ToolSlot)
                    .SelectMany(row=>new[]{row.Attributes.ExpiresAt,row.Template.ResourceExpiration}).Where(value=>value is not null).Min();
                return new("LocalExpertJob",Prepared:new Prepared(write,success,failure,expires,clock));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Expert-job owner is retired",true);}
        catch(LocalEntryPersistenceException ex){return Reject("Expert-job transaction rolled back: "+ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(OverflowException){return Reject("Expert-job amount exceeds supported bounds");}
    }
    private static bool AvailableInDungeon(LocalExpertJobOperation operation,LocalAccountSnapshot account,
        LocalDungeonState run,SessionSnapshot snapshot)
    {
        if(!LocalRevivalRules.Active(account,run)||run.Scene is null||run.SharedPartyGeneration!=Guid.Empty||run.Death is not null
            ||run.InCinematicLayer||run.PendingWisdomLayer is not null
            ||snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true)return false;
        var settlement=snapshot.Get<LocalDungeonSettlementState>();
        if(settlement?.Current(account,run)==true)
        {
            if(!settlement.ResultSent||settlement.ExitOption is not null)return false;
        }
        else if(run.DungeonCleared)return false;
        if(operation is LocalExpertJobOperation.Disassemble or LocalExpertJobOperation.Extract)return true;
        if(operation is not (LocalExpertJobOperation.Learn or LocalExpertJobOperation.Craft or LocalExpertJobOperation.Enchant or LocalExpertJobOperation.Repair))
            return false;
        return run.PartyMemberCount==1
            &&run.Gate is not (LocalTutorialRules.Gate or LocalGuildDungeonRules.Gate or LocalStormLaneRules.Gate)
            &&(snapshot.Get<LocalChannelState>()?.Kind??LocalChannelKind.Town)==LocalChannelKind.Town
            &&snapshot.Get<LocalRaidDungeonState>()?.RunId!=run.RunId
            &&run is {Definition:{} definition,GuildParty:null,WeiyangEntry:null,ExileEntry:null,BlackPurgatoryEntry:null,EvildomWarProof:null,EvildomChallengeProof:null}
            &&LocalOperationHopeAdmission.OrdinaryDungeonDefinition(definition);
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure,long? expires,Func<DateTimeOffset>? clock):IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            if(expires is {} end&&(clock?.Invoke()??DateTimeOffset.UtcNow).ToUnixTimeSeconds()>=end){Dispose();return failure;}
            try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)write.Dispose();}
    }
}

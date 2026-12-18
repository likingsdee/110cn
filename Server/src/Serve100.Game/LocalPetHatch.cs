using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPetHatchDefinition(LocalSpecialTemplate Egg,LocalSpecialTemplate Pet,string Name);
public interface ILocalPetHatchCatalog { LocalPetHatchDefinition? Get(uint egg); }
public sealed record LocalPetHatchCommand(ushort Sequence,byte List,ushort Slot):SessionCommand;
public sealed record LocalPetHatchPlan(LocalPetHatchCommand Request,long UsedAt,LocalCharacter Character,ILocalPetHatchCatalog Catalog,
    LocalChannelTownScene? TownScene=null);
public enum LocalPetHatchStatus { Hatched,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPetHatchReplay(Guid Owner,long Epoch,int CharacterId,LocalPetHatchCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalPetHatchOutcome(LocalPetHatchStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalPetHatchReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalPetHatchStatus.Hatched&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalPetHatchRules
{
    public static LocalPetHatchPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalPetHatchCommand request,ILocalPetHatchCatalog catalog,long now,
        LocalChannelTownScene? townScene=null)
    {
        if(!assets.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException("Hatching requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0||request.List!=7||request.Slot>159)
            throw new InvalidDataException("Hatching requires a living town owner and native pet bag slot");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var source=state.Items.SingleOrDefault(x=>x.Location==7&&x.Slot==request.Slot)??throw new InvalidDataException("Egg slot is empty");
        var definition=catalog.Get(source.Template.TemplateId)??throw new InvalidDataException("Egg output resource is unavailable");
        if(source.Template.Kind!=LocalSpecialItemKind.Pet||source.Pet is not {} detail||source.InstanceId==Guid.Empty
            ||source.Template.ResourceHash!=definition.Egg.ResourceHash||source.Template.TemplateId!=definition.Egg.TemplateId
            ||source.Attributes.Locked||source.Attributes.ExpiresAt is not null||source.Template.ResourceExpiration is not null
            ||source.Template.RelativeLifetimeSeconds!=0||source.Template.DailyDeletion||source.Template.WeeklyDeletionDay is not null
            ||character.Level<definition.Egg.MinimumLevel||character.Job>16
            ||(character.Job<16?(definition.Egg.UsableJobs&(1<<character.Job))==0:definition.Egg.UsableJobs!=ushort.MaxValue)
            ||definition.Pet.Kind!=LocalSpecialItemKind.Pet||definition.Pet.TemplateId==source.Template.TemplateId)
            throw new InvalidDataException("Egg identity, resource, lifetime or permission changed");
        // Local persistence policy: transform this instance in place. Neither a new slot nor a new serial is allocated.
        // The output and its unsealed creation binding come from the matched PVF, not an ID arithmetic rule.
        byte[] core=source.Core153.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),definition.Pet.TemplateId);
        byte binding=definition.Pet.InitialSealed?(byte)1:(byte)0;core[13]=binding;
        var target=source with {Template=definition.Pet,Core153=core.ToImmutableArray(),Attributes=source.Attributes with {Binding=binding},Pet=detail with {Name=definition.Name}};
        var next=state with {Items=state.Items.Select(x=>x.InstanceId==source.InstanceId?target:x).ToImmutableArray()};LocalSpecialAssetsRules.Validate(next);
        return new(request,now,character with {Gameplay=character.Gameplay with {SpecialAssets=next}},catalog,townScene);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalPetHatchPlan plan)
    {
        var expected=Plan(account,assets,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Hatch plan changes unrelated identities or character facts");
        LocalAssetsRules.ValidateGameplayPlan(account,assets,RestoreDetails(plan.Character,account.Selected!),assets,townScene:plan.TownScene);
    }
}
public sealed class LocalPetHatchExecutor(ILocalAssetsStore store,ILocalPetHatchCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPetHatchCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPetHatchStatus status,string? reason=null)=>new("LocalPetHatch",new LocalPetHatchOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPetHatchStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby?lobby:null;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))return Reject(LocalPetHatchStatus.Rejected,"Hatching requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalPetHatchReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPetHatchStatus.Replay,"Egg already hatched");
            var plan=LocalPetHatchRules.Plan(account,assets,use,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),townScene);
            var write=await store.PreparePetHatchAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,assets);var next=write.ProposedAccount;var saved=write.ProposedAssets;
                var success=new CommandEffect("LocalPetHatch",new LocalPetHatchOutcome(LocalPetHatchStatus.Hatched,next,saved,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,saved.Revision,saved.AccountRevision)));
                return new("LocalPetHatch",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalPetHatchStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPetHatchStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPetHatchStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPetHatchStatus.Rejected,ex.Message);}
    }
}

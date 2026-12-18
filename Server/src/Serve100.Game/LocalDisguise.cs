using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalDisguiseForm(byte Kind,uint Template,int Seconds);
public sealed record LocalDisguiseDefinition(LocalItemTemplate Source,ImmutableArray<LocalDisguiseForm> Forms);
public interface ILocalDisguiseCatalog
{
    LocalDisguiseDefinition? Definition {get;}
    LocalDisguiseDefinition? Find(uint templateId)=>templateId==LocalDisguiseRules.Book?Definition:null;
}
public sealed record LocalDisguiseUseCommand(LocalPotionUseCommand Request):SessionCommand;
public sealed record LocalDisguiseApplyCommand(ushort Sequence,byte Kind,uint Form,uint Source):SessionCommand;
public sealed record LocalDisguiseCancelCommand(ushort Sequence):SessionCommand;
public enum LocalDisguiseStatus {Used,Applied,Cancelled,Replay,Rejected,LeaseLost,PersistenceFailure}
// Native timers, movement appendages and random selection remain client-owned.
// This bounded per-session receipt authorizes only the follow-up to one committed source debit.
public sealed record LocalDisguiseState(Guid Owner,long Epoch,int Character,LocalPotionUseCommand Use,
    long Revision,long AccountRevision,long UsedAt,uint Town,ushort Area,byte Kind=0,uint Form=0,long EndsAt=0):IModuleState
{
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&account.Selected?.Id==Character;
}
public sealed record LocalDisguiseOutcome(LocalDisguiseStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalDisguiseState? Receipt=null,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalDisguiseStatus.Used&&Assets is not null&&Receipt is not null?[Account,Assets,Receipt]
        :Result is LocalDisguiseStatus.Applied or LocalDisguiseStatus.Cancelled&&Receipt is not null?[Receipt]:[];
}
public static class LocalDisguiseRules
{
    public const uint Book=490708126;
    // Local follow-up authorization window, not a recovered game duration or PVF field.
    public const int PendingSeconds=30;
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPotionUseCommand use,
        LocalDisguiseDefinition definition,long now)
    {
        LocalAssetsRules.Validate(before,account);
        var c=account.Selected??throw new InvalidDataException("Disguise requires a selected character");
        if(account.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.Selected)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0||now<=0
            ||use.List!=0||use.Reserved!=0||use.NativeReference==0||use.TemplateId!=definition.Source.TemplateId)
            throw new InvalidDataException("Disguise source requires native44 and a living ready town character");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==use.Slot)
            ??throw new InvalidDataException("Disguise source is absent");
        bool templateMatches=definition.Source.TemplateId==Book
            ?LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)
            :source.Template.Kind==LocalItemKind.Stackable
                &&source.Template.TemplateId==definition.Source.TemplateId
                &&source.Template.ResourceHash==definition.Source.ResourceHash;
        if(source.Template.TemplateId!=definition.Source.TemplateId||!templateMatches
            ||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0||source.Attributes.Locked
            ||!LocalItemQuickSlots.OpenInventory(source,before)||c.Level<source.Template.MinimumLevel
            ||!LocalItemRules.PermitsJob(source.Template.UsableJobs,c.Job)||LocalFixedExpirationPolicy.IsExpired(source,now)||definition.Forms.IsDefaultOrEmpty)
            throw new InvalidDataException("Disguise source identity, qualification or expiration changed");
        return LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
    }
    public static LocalDisguiseState Apply(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDisguiseState state,LocalDisguiseApplyCommand request,
        LocalDisguiseDefinition definition,long now)
    {
        if(!state.Current(account)||account.Selected is not {} c||c.Town!=state.Town||c.Area!=state.Area
            ||request.Source!=state.Use.TemplateId||request.Source!=definition.Source.TemplateId||now<state.UsedAt
            ||!definition.Forms.Any(x=>x.Kind==request.Kind&&x.Template==request.Form))
            throw new InvalidDataException("Disguise follow-up does not match a committed source and PVF form");
        if(state.Kind!=0)
        {
            if(state.Kind!=request.Kind||state.Form!=request.Form||state.EndsAt<=now)throw new InvalidDataException("Disguise receipt selected another form or has expired");
            return state;
        }
        if(now-state.UsedAt>PendingSeconds)throw new InvalidDataException("Disguise follow-up authorization expired");
        LocalAssetsRules.Validate(assets,account);
        if(state.Revision!=assets.Revision||state.AccountRevision!=assets.AccountRevision)
            throw new InvalidDataException("Disguise pending source authorization was superseded by an asset change");
        var form=definition.Forms.First(x=>x.Kind==request.Kind&&x.Template==request.Form);
        return state with {Kind=request.Kind,Form=request.Form,EndsAt=checked(now+form.Seconds)};
    }
}
public sealed class LocalDisguiseExecutor(ILocalAssetsStore store,ILocalDisguiseCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDisguiseUseCommand or LocalDisguiseApplyCommand or LocalDisguiseCancelCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var items=context.Snapshot.Get<LocalAssetsSnapshot>();var receipt=context.Snapshot.Get<LocalDisguiseState>();
        CommandEffect Reject(LocalDisguiseStatus status,string? reason=null)=>new("LocalDisguise",new LocalDisguiseOutcome(status,account,items,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalDisguiseStatus.LeaseLost);
        try
        {
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            if(command is LocalDisguiseCancelCommand)
            {
                if(receipt is null||!receipt.Current(account))return Reject(LocalDisguiseStatus.Rejected,"No disguise receipt belongs to this character");
                return new("LocalDisguise",new LocalDisguiseOutcome(LocalDisguiseStatus.Cancelled,account,Receipt:receipt with {Kind=0,Form=0,UsedAt=0,EndsAt=0}));
            }
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            if(command is LocalDisguiseApplyCommand apply)
            {
                var definition=catalog.Find(apply.Source)??throw new InvalidDataException("Disguise resource is unavailable");
                if(receipt is null)throw new InvalidDataException("Disguise requires a committed native44 source use");
                items=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
                var next=LocalDisguiseRules.Apply(account,items,receipt,apply,definition,now);
                return new("LocalDisguise",new LocalDisguiseOutcome(next==receipt?LocalDisguiseStatus.Replay:LocalDisguiseStatus.Applied,account,Receipt:next));
            }
            var use=((LocalDisguiseUseCommand)command).Request;
            var useDefinition=catalog.Find(use.TemplateId)??throw new InvalidDataException("Disguise resource is unavailable");
            items=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(receipt is not null&&receipt.Current(account)&&receipt.Use==use&&receipt.Revision==items.Revision&&receipt.AccountRevision==items.AccountRevision)
                return Reject(LocalDisguiseStatus.Replay,"Disguise source was already consumed; suppress native callback");
            var nextItems=LocalDisguiseRules.Consume(account,items,use,useDefinition,now);
            var write=townScene is null
                ?await store.PrepareGameplayChangeAsync(account,items,account.Selected!,nextItems,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,items,account.Selected!,nextItems,townScene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,items,account.Selected!,nextItems);
                var nextAccount=write.ProposedAccount;var saved=write.ProposedAssets;var character=nextAccount.Selected!;
                var state=new LocalDisguiseState(nextAccount.OwnerGuid,nextAccount.Epoch,character.Id,use,saved.Revision,saved.AccountRevision,now,character.Town,character.Area);
                var success=new CommandEffect("LocalDisguise",new LocalDisguiseOutcome(LocalDisguiseStatus.Used,nextAccount,saved,state));
                return new("LocalDisguise",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalDisguiseStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalDisguiseStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalDisguiseStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalDisguiseStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalDisguiseStatus.Rejected,"Disguise values exceed supported bounds");}
    }
}

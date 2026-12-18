using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalSkillMaterialConsumeCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows):LocalCommerceCommand(Seq)
{
    public bool AllowClient110 {get;init;}
}

// One native useSkill vector is one task event; the row count is the actual material debit.
public sealed record LocalSkillMaterialConsumePlan(LocalSkillMaterialConsumeCommand Request,LocalDungeonState Run,
    LocalAssetsSnapshot Assets)
{
    public ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        LocalSkillMaterialConsumeRules.RequireRequest(Request);
        LocalSkillMaterialConsumeRules.RequireRun(account,Run);
        if(!LocalSkillMaterialConsumeRules.SamePlan(Assets,next)||!before.Current(account))
            throw new InvalidDataException("Skill material event lacks its dedicated pending transaction");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>(Request.Rows.Length);
        bool usedClearCube=false;
        foreach(var row in Request.Rows)
        {
            var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==row.Slot)
                ??throw new InvalidDataException("Skill material proof source is absent");
            if(source.Template.TemplateId!=row.Template
                ||(LocalSharedMaterialRules.TrySlot(row.Template,out _)
                    ?!LocalSharedMaterialRules.IsShared(source)||!LocalSharedMaterialRules.Plain(source)
                    :source.Template.Kind!=LocalItemKind.Stackable||source.Attributes.Locked||row.Slot>LocalItemRules.BagLastSlot(source,before)))
                throw new InvalidDataException("Skill material event differs from the exact frozen debit");
            debits.Add(new(source.InstanceId,row.Count,source));
            if(row.Template==3037)usedClearCube=true;
        }
        if(!LocalSkillMaterialConsumeRules.SamePlan(next,LocalAssetMutations.PlanChange(account,before,
            debits.ToImmutable(),[],new())))
            throw new InvalidDataException("Skill material event differs from the exact frozen debit");
        return usedClearCube?[new(15,1,3037)]:[];
    }
}

public static class LocalSkillMaterialConsumeRules
{
    public const string ReturningToTown="正在返回城镇，本次未扣除技能材料。";
    public const string DungeonSettling="副本已进入结算，本次未扣除技能材料。";
    internal static bool SamePlan(LocalAssetsSnapshot left,LocalAssetsSnapshot right)
        =>left.Owner==right.Owner&&left.Epoch==right.Epoch&&left.CharacterId==right.CharacterId
            &&left.Revision==right.Revision&&left.LastMove==right.LastMove&&LocalItemRules.SameAssets(left,right);
    public static void RequireRequest(LocalSkillMaterialConsumeCommand request)
    {
        bool validState=request.AllowClient110?request.State<=2:request.State==1;
        if(request.List!=0||request.Context!=0||!validState||request.Rows.IsDefaultOrEmpty||request.Rows.Length>8)
            throw new InvalidDataException("Unsupported native skill material vector");
        var seenSlots=new HashSet<ushort>();
        foreach(var row in request.Rows)
        {
            if(row is null||row.Action!=2||row.Template==0||row.Count==0||row.Count>int.MaxValue||!seenSlots.Add(row.Slot))
                throw new InvalidDataException("Unsupported native skill material vector");
            if(LocalSharedMaterialRules.TrySlot(row.Template,out ushort sharedSlot))
            {
                if(row.Slot!=sharedSlot)
                    throw new InvalidDataException("Unsupported native skill material vector");
            }
            else if(row.Slot>=363)
            {
                throw new InvalidDataException("Unsupported native skill material vector");
            }
        }
    }
    public static LocalDungeonRoom RequireRun(LocalAccountSnapshot account,LocalDungeonState? run)
    {
        if(run is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty
            ||run.Definition is null||run.Scene is not {} room
            ||!(run.InCinematicLayer?run.InitializedLayers:run.InitializedRooms).Contains((room.X,room.Y))||run.Death is not null
            ||!account.Selected!.Gameplay.Initialized||account.Selected.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Skill materials require a living player in a ready dungeon room");
        return room;
    }
    public static LocalSkillMaterialConsumePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSkillMaterialConsumeCommand request,LocalDungeonState run,ILocalItemTemplates templates)
    {
        RequireRequest(request);_=RequireRun(account,run);LocalAssetsRules.Validate(before,account);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>(request.Rows.Length);
        foreach(var row in request.Rows)
        {
            var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==row.Slot)
                ??throw new InvalidDataException("Skill material source is absent");
            bool isShared=LocalSharedMaterialRules.TrySlot(row.Template,out _);
            if(source.Template.TemplateId!=row.Template
                ||(isShared
                    ?!LocalSharedMaterialRules.IsShared(source)||!LocalSharedMaterialRules.Plain(source)
                    :source.Template.Kind!=LocalItemKind.Stackable||source.Attributes.Locked||row.Slot>LocalItemRules.BagLastSlot(source,before))
                ||templates.Get(row.Template) is not {} template||!LocalItemRules.SameBoxSourceTemplate(source.Template,template))
                throw new InvalidDataException("Skill material source or resource changed");
            debits.Add(new(source.InstanceId,row.Count,source));
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
        return new(request,run,next);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSkillMaterialConsumePlan plan,ILocalItemTemplates templates)
    {
        var expected=Plan(account,before,plan.Request,plan.Run,templates);
        if(!SamePlan(expected.Assets,plan.Assets))
            throw new InvalidDataException("Skill material plan changes assets beyond its frozen debit");
    }
}

public sealed class LocalSkillMaterialConsumeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var request=(LocalSkillMaterialConsumeCommand)command;
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus status,string? reason=null)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        try
        {
            LocalSkillMaterialConsumeRules.RequireRequest(request);
            if(context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
                throw new InvalidDataException(LocalSkillMaterialConsumeRules.ReturningToTown);
            var run=context.Snapshot.Get<LocalDungeonState>();var room=LocalSkillMaterialConsumeRules.RequireRun(account,run);
            if(context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run!)==true)
                throw new InvalidDataException(LocalSkillMaterialConsumeRules.DungeonSettling);
            string scene=$"skill:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{room.X}:{room.Y}:{room.MapId}:{run.DeathCycle}:{run.Definition!.ResourceHash}";
            // 110CN shared C18 sender (0x46844d0) writes [g_obj+0x4e] (0/1/2) as trailing State and clears it to 0 immediately.
            string frozen=JsonSerializer.Serialize(request.AllowClient110?request with {State=0}:request);
            var before=await store.ReadAssetsAsync(account,published?.BelongsTo(account)==true?published:null,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay&&replay.Scene==scene&&replay.Request==frozen
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            var plan=LocalSkillMaterialConsumeRules.Plan(account,before,request,run,templates);
            var write=await store.PrepareSkillMaterialConsumeAsync(account,before,plan,templates,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,plan.Assets);
                var after=write.ProposedAssets;
                var result=new LocalCommerceOutcome(LocalCommerceStatus.SkillMaterialConsumed,write.ProposedAccount,after,Apply:true)
                    {PremiumChanged=after.Premium!=before.Premium};
                result=result with {Replay=new(frozen,after.Revision,after.AccountRevision,result){Scene=scene}};
                return new("LocalCommerce",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCommerce",result),Failure(LocalCommerceStatus.PersistenceFailure,"Skill material COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCommerceStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalCommerceStatus.Rejected,ex.Message);}
        catch(OverflowException){return Failure(LocalCommerceStatus.Rejected,"Skill material value overflow");}
    }
}

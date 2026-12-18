using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEquipmentMaterialDefinition(uint TemplateId,string ResourceHash,uint Material,uint Count);
public sealed record LocalEquipmentMaterialConsumeCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows):LocalCommerceCommand(Seq);
public sealed record LocalEquipmentMaterialConsumePlan(LocalEquipmentMaterialConsumeCommand Request,
    LocalDungeonState Run,Guid Equipment,DateTimeOffset At,LocalAssetsSnapshot Assets);

public static class LocalEquipmentMaterialConsumeRules
{
    public const string RecoveryOrSettlement = "Equipment materials are unavailable during recovery or settlement";
    public static void RequireRequest(LocalEquipmentMaterialConsumeCommand request)
        =>RequireRequest(request,allowClient110:false);
    public static void RequireRequest(LocalEquipmentMaterialConsumeCommand request,bool allowClient110)
    {
        byte maxState=allowClient110?(byte)2:(byte)1;
        if(request.List!=0||request.Context!=0||request.State>maxState||request.Rows.IsDefaultOrEmpty||request.Rows.Length!=1)
            throw new InvalidDataException("Unsupported native equipment material vector");
        var row=request.Rows[0];
        bool valid=allowClient110
            ?row is {Action:3,Count:>0 and <=100}&&LocalSharedMaterialRules.TrySlot(row.Template,out ushort slot)&&row.Slot==slot
            :row is {Action:3,Slot:367,Template:3037,Count:1};
        if(!valid)throw new InvalidDataException("Unsupported native equipment material vector");
    }
    public static LocalDungeonRoom RequireRun(LocalAccountSnapshot account,LocalDungeonState? run)
    {
        if(account.Selected is not {} character||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||run is null||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.RunId==Guid.Empty
            ||run.Definition is null||run.Scene is not {} room
            ||!(run.InCinematicLayer?run.InitializedLayers:run.InitializedRooms).Contains((room.X,room.Y))||run.Death is not null)
            throw new InvalidDataException("Equipment materials require a living player in a ready dungeon room");
        return room;
    }
    public static LocalEquipmentMaterialConsumePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentMaterialConsumeCommand request,LocalDungeonState run,ILocalItemTemplates templates,
        ILocalCommerceCatalog catalog,DateTimeOffset now)
    {
        bool isClient110=catalog.IsClient110EquipmentMaterials;
        RequireRequest(request,isClient110);_=RequireRun(account,run);LocalAssetsRules.Validate(before,account);
        var line=request.Rows[0];
        var equipment=before.Worn.FirstOrDefault(row=>row.Template.Kind!=LocalItemKind.Stackable&&row.Count==1
            &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now.ToUnixTimeSeconds())
            &&(row.Template.MaximumDurability==0||row.Attributes.Durability>0)
            &&(catalog.FindEquipmentMaterial(row.Template.TemplateId) is {} rule
                &&rule.TemplateId==row.Template.TemplateId&&rule.ResourceHash==row.Template.ResourceHash
                &&rule.Material==line.Template&&rule.Count==line.Count
            || isClient110&&catalog.AllowsClient110EquipmentMaterial(row.Template.TemplateId,line.Template,line.Count)
            || isClient110&&row.Attributes.Amalgamation is {SourceTemplateId:>0} fusion
                &&catalog.AllowsClient110EquipmentMaterial(fusion.SourceTemplateId,line.Template,line.Count)
            || isClient110&&row.Attributes.Epic110Options is {} opt110
                &&HasOptionMaterial(opt110,line.Template,line.Count,catalog)))
            ??throw new InvalidDataException("No current worn equipment declares the exact material cost");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==line.Slot)
            ??throw new InvalidDataException("Equipment material source is absent");
        if(source.Template.TemplateId!=line.Template||!LocalSharedMaterialRules.IsShared(source)||!LocalSharedMaterialRules.Plain(source)
            ||templates.Get(line.Template) is not {} template||!LocalItemRules.SameBoxSourceTemplate(source.Template,template))
            throw new InvalidDataException("Equipment material source or resource changed");
        return new(request,run,equipment.InstanceId,now,
            LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,line.Count,source)],[],new()));
    }
    private static bool HasOptionMaterial(LocalEpic110OptionState options,uint material,uint count,ILocalCommerceCatalog catalog)
        =>options.Option0!=0&&catalog.AllowsEquipmentOptionMaterial(options.Option0,material,count)
        ||options.Option1!=0&&catalog.AllowsEquipmentOptionMaterial(options.Option1,material,count)
        ||options.Option2!=0&&catalog.AllowsEquipmentOptionMaterial(options.Option2,material,count)
        ||options.Option3!=0&&catalog.AllowsEquipmentOptionMaterial(options.Option3,material,count);
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentMaterialConsumePlan plan,ILocalItemTemplates templates,ILocalCommerceCatalog catalog)
    {
        var expected=Plan(account,before,plan.Request,plan.Run,templates,catalog,plan.At);
        if(expected.Equipment!=plan.Equipment||!LocalSkillMaterialConsumeRules.SamePlan(expected.Assets,plan.Assets))
            throw new InvalidDataException("Equipment material plan differs from its exact worn-source debit");
        LocalAssetsRules.ValidateGameplayPlan(account,before,account.Selected!,plan.Assets);
    }
}

public sealed class LocalEquipmentMaterialConsumeExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,
    ILocalCommerceCatalog catalog,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var request=(LocalEquipmentMaterialConsumeCommand)command;
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalCommerceStatus status,string? reason=null)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalCommerceStatus.LeaseLost);
        try
        {
            LocalEquipmentMaterialConsumeRules.RequireRequest(request,catalog.IsClient110EquipmentMaterials);
            var run=context.Snapshot.Get<LocalDungeonState>();var room=LocalEquipmentMaterialConsumeRules.RequireRun(account,run);
            if(context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
                ||context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement&&settlement.Current(account,run!))
                throw new InvalidDataException(LocalEquipmentMaterialConsumeRules.RecoveryOrSettlement);
            string scene=$"equipment-material:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{run!.RunId:N}:{room.X}:{room.Y}:{room.MapId}:{run.DeathCycle}:{run.Definition!.ResourceHash}";
            // The shared native sender clears this one-shot marker after writing it.
            string frozen=JsonSerializer.Serialize(request with {State=0});
            var before=await store.ReadAssetsAsync(account,published?.BelongsTo(account)==true?published:null,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay&&replay.Scene==scene&&replay.Request==frozen
                &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
                return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            var plan=LocalEquipmentMaterialConsumeRules.Plan(account,before,request,run,templates,catalog,(clock??(()=>DateTimeOffset.UtcNow))());
            var write=await store.PrepareEquipmentMaterialConsumeAsync(account,before,plan,templates,catalog,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,plan.Assets);
                var after=write.ProposedAssets;
                var result=new LocalCommerceOutcome(LocalCommerceStatus.EquipmentMaterialConsumed,write.ProposedAccount,after,Apply:true)
                    {PremiumChanged=after.Premium!=before.Premium};
                result=result with {Replay=new(frozen,after.Revision,after.AccountRevision,result){Scene=scene}};
                return new("LocalCommerce",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCommerce",result),
                    Failure(LocalCommerceStatus.PersistenceFailure,"Equipment material COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalCommerceStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalCommerceStatus.Rejected,ex.Message);}
        catch(OverflowException){return Failure(LocalCommerceStatus.Rejected,"Equipment material value overflow");}
    }
}

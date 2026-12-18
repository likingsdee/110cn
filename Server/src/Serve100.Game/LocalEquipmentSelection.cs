using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEquipmentSelectionRolls(int First,int Second,int Third,int Fourth)
{
    public int At(int lane)=>lane switch{0=>First,1=>Second,2=>Third,3=>Fourth,_=>throw new InvalidDataException("Invalid selection lane")};
}
public sealed record LocalEquipmentSelectionPending(Guid Owner,long Epoch,ushort CharacterId,long Revision,long AccountRevision,
    Guid InstanceId,byte List,ushort Slot,uint TemplateId,LocalEquipmentSelectionState? Candidate,string Scene,string ReceiptKey) : IModuleState
{
    // Revision identifies the paid roll. Only a committed online luck tick can extend its validity.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? LastLuckRevision {get;init;}
    internal bool Current(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelTownScene? townScene=null)=>
        Candidate is not null && Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==assets.CharacterId
        && (LastLuckRevision??Revision)==assets.Revision && Revision<=assets.Revision
        && AccountRevision==assets.AccountRevision && Scene==LocalEquipmentCraftRules.SelectionScene(account,townScene);
}
public sealed record LocalEquipmentSelectionResult(Guid InstanceId,Guid TargetInstanceId,LocalEquipmentSelectionState? Active,
    LocalEquipmentSelectionState? Candidate,bool Pending,string? Notice)
{
    public bool AnnounceMaximum {get;init;}
}

public static partial class LocalEquipmentCraftRules
{
    public static string SelectionScene(LocalAccountSnapshot account,LocalChannelTownScene? townScene=null)
        =>townScene is null?$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
            :$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{townScene.TownIdentity}";
    private static readonly ushort[] SelectionWearSlots=[12,14,15,16,17,18,19,20,21,22,23,25];
    private static byte Ability(LocalEquipmentSelectionState? state,int lane)=>state is null?(byte)0:lane switch
        {0=>state.First,1=>state.Second,2=>state.Third,3=>state.Fourth,_=>throw new InvalidDataException("Invalid selection lane")};
    private static LocalEquipmentSelectionState? SelectionState(LocalItemAsset row,IReadOnlyList<byte> ids)
        =>ids.Any(id=>id!=0)?new(ids[0],ids[1],ids[2],ids[3],row.Template.ResourceHash):null;

    private static LocalEquipmentCraftPlan PlanSelection(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int draw,LocalChannelTownScene? townScene)
    {
        if(command.SelectionOperation>3||command.Mode>2||command.List is not (0 or 3)
            ||command.ProtectionSlot!=-1||command.NpcMaterialSlot!=-1||command.BookAction!=-1||command.PortableTemplateId!=-1
            ||command.SelectionOperation!=0&&command.Mode!=0)
            throw new InvalidDataException("Unsupported equipment selection request");
        if(!(command.SelectionOperation==0&&command.Mode==2))catalog.RequireSelectionAccess(TownCharacter(account,townScene));
        var all=LocalItemRules.All(before);
        var source=all.SingleOrDefault(row=>row.Location==command.List&&row.Slot==command.Slot)
            ??throw new InvalidDataException("Selection equipment slot is empty");
        var definition=SelectionDefinition(source,before,catalog);
        if(command.TemplateId!=0&&command.TemplateId!=source.Template.TemplateId)
            throw new InvalidDataException("Selection equipment identity changed");
        if(definition.Type!="remodel"&&command.SelectionOperation is 0 or 1&&!(command.SelectionOperation==0&&command.Mode==2))
        {
            if(source.Location!=3||source.Template.WornSlot is not (12 or 16 or 21 or 22))
                throw new InvalidDataException("Ordinary selection requires the currently worn weapon pants ring or support");
            foreach(ushort slot in SelectionWearSlots)
            {
                var worn=all.SingleOrDefault(row=>row.Location==3&&row.Slot==slot);
                var metadata=worn is null?null:catalog.FindEquipment(worn.Template.TemplateId);
                if(worn is null||worn.Template.MinimumLevel!=100||metadata is null||metadata.MinimumLevel!=100
                    ||metadata.Rarity is not (4 or 6 or 7)||metadata.ResourceHash!=worn.Template.ResourceHash)
                    throw new InvalidDataException("Selection requires a complete level100 legendary epic or mythology equipment set");
            }
        }
        var ids=Enumerable.Range(0,4).Select(lane=>Ability(source.Attributes.Selection,lane)).ToArray();
        ValidateSelectionIds(source,definition,ids);
        LocalItemAsset? destination=null;LocalEquipmentSelectionDefinition? destinationDefinition=null;
        LocalEquipmentSelectionState? active=source.Attributes.Selection,candidate=null;
        bool pending=false;uint coupon=0;
        if(command.SelectionOperation==0)
        {
            if(command.Mode==0)
            {
                var rolls=command.SelectionRolls??throw new InvalidDataException("Selection omitted its frozen random draws");
                if(draw!=rolls.First||Enumerable.Range(0,4).Any(lane=>rolls.At(lane) is <0 or >=1000000))
                    throw new InvalidDataException("Selection random draws are outside the complete weight range");
                foreach(var lane in definition.Lanes.Where(lane=>SelectionLaneAvailable(source,lane)))
                {
                    int cumulative=0;var options=lane.Options.Where(option=>option.Weight>0).ToArray();
                    if(options.Sum(option=>option.Weight)!=1000000)throw new InvalidDataException("Selection probability table is incomplete");
                    var option=options.First(option=>(cumulative=checked(cumulative+option.Weight))>rolls.At(lane.Ordinal));
                    ids[lane.Ordinal]=option.AbilityId;
                }
                candidate=SelectionState(source,ids)??throw new InvalidDataException("Selection did not produce an active ability");
                pending=true;
            }
            else
            {
                if(source.Attributes.Selection is null||ids[0]==0)throw new InvalidDataException("Maximum selection requires a previously applied selection");
                foreach(var lane in definition.Lanes.Where(lane=>SelectionLaneAvailable(source,lane)&&ids[lane.Ordinal]!=0))
                {
                    var current=SelectionOption(lane,ids[lane.Ordinal]);
                    var maximum=lane.Options.Where(option=>option.AbilityId!=lane.DefaultAbilityId&&option.Group==current.Group)
                        .OrderByDescending(option=>option.Grade).FirstOrDefault()
                        ??throw new InvalidDataException("Selection maximum is unavailable");
                    ids[lane.Ordinal]=maximum.AbilityId;
                }
                candidate=active=SelectionState(source,ids);
                if(active==source.Attributes.Selection)throw new InvalidDataException("Selection is already at its maximum");
                if(command.Mode==2)
                {
                    var voucher=all.Where(row=>row.Location==0&&catalog.FindSelectionBlessing(row.Template.TemplateId) is not null)
                        .OrderBy(row=>row.Slot).FirstOrDefault(row=>
                        {
                            var blessing=catalog.FindSelectionBlessing(row.Template.TemplateId)!;
                            return SelectionPaymentRow(row,before,templates)&&row.Template.ResourceHash==blessing.ResourceHash
                                &&(!blessing.RequireSingleInInventory||all.Where(other=>other.Location==0&&other.Template.TemplateId==row.Template.TemplateId).Sum(other=>(long)other.Count)==1);
                        })??throw new InvalidDataException("A matching maximum selection voucher is unavailable or must be stored singly");
                    coupon=voucher.Template.TemplateId;
                }
            }
        }
        else if(command.SelectionOperation==1)
        {
            var saved=command.SelectionPending??throw new InvalidDataException("There is no current selection candidate");
            if(!saved.Current(account,before,townScene)||saved.InstanceId!=source.InstanceId
                ||saved.List!=source.Location||saved.Slot!=source.Slot||saved.TemplateId!=source.Template.TemplateId
                ||saved.ReceiptKey!=$"{Prefix}{before.CharacterId}:{saved.Revision}"
                ||!before.Receipts.TryGetValue(saved.ReceiptKey,out var receipt)||receipt.Revision!=saved.Revision)
                throw new InvalidDataException("The selection candidate is stale or belongs to another equipment owner");
            LocalEquipmentCraftInput paid;LocalEquipmentCraftResult result;
            try
            {
                paid=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input)??throw new JsonException();
                result=JsonSerializer.Deserialize<LocalEquipmentCraftResult>(receipt.Result)??throw new JsonException();
            }
            catch(JsonException ex){throw new InvalidDataException("Selection payment proof is invalid",ex);}
            if(paid.Command is null||paid.Command.Method!=LocalEquipmentCraftMethod.Selection||paid.Command.SelectionOperation!=0||paid.Command.Mode!=0
                ||paid.InstanceId!=source.InstanceId||result.SelectionResult is not {Pending:true} paidResult
                ||paidResult.Candidate!=saved.Candidate||paidResult.InstanceId!=source.InstanceId)
                throw new InvalidDataException("Selection candidate differs from its committed paid result");
            candidate=active=saved.Candidate;
            ValidateSelectionIds(source,definition,Enumerable.Range(0,4).Select(lane=>Ability(active,lane)).ToArray());
        }
        else if(command.SelectionOperation==2)
        {
            if(command.Selection is <=0 or >255||definition.Lanes.IsEmpty||ids[0]==0)
                throw new InvalidDataException("Ability replacement requires a previously applied selection");
            var lane=definition.Lanes.Single(lane=>lane.Ordinal==0);var current=SelectionOption(lane,ids[0]);
            var selected=SelectionOption(lane,checked((byte)command.Selection));
            if(selected.AbilityId==lane.DefaultAbilityId||selected.Grade!=current.Grade||selected.AbilityId==current.AbilityId)
                throw new InvalidDataException("Ability replacement must change the damage group while preserving the current grade");
            ids[0]=selected.AbilityId;candidate=active=SelectionState(source,ids);
        }
        else
        {
            if(command.SourceList is not (0 or 3)||command.SourceList==source.Location&&command.SourceSlot==source.Slot
                ||source.Attributes.Selection is null)throw new InvalidDataException("Selection transfer requires two distinct equipment instances");
            destination=all.SingleOrDefault(row=>row.Location==command.SourceList&&row.Slot==command.SourceSlot)
                ??throw new InvalidDataException("Selection transfer destination is empty");
            destinationDefinition=SelectionDefinition(destination,before,catalog);
            if(destinationDefinition.Type!=definition.Type||destination.Template.WornSlot!=source.Template.WornSlot
                ||definition.EquipmentType!=destinationDefinition.EquipmentType
                ||source.Template.Kind==LocalItemKind.Weapon&&definition.WeaponType!=destinationDefinition.WeaponType
                ||definition.Lanes.Length!=destinationDefinition.Lanes.Length)
                throw new InvalidDataException("Selection transfer requires matching equipment part weapon kind and selection family");
            var targetIds=new byte[4];
            foreach(var lane in definition.Lanes)
            {
                if(ids[lane.Ordinal]==0)continue;
                var current=SelectionOption(lane,ids[lane.Ordinal]);
                var targetLane=destinationDefinition.Lanes.Single(row=>row.Ordinal==lane.Ordinal);
                if(!SelectionLaneAvailable(source,lane)||!SelectionLaneAvailable(destination,targetLane))
                    throw new InvalidDataException("Selection transfer cannot activate a locked remodel lane");
                targetIds[lane.Ordinal]=SelectionTransferOption(lane,targetLane,current).AbilityId;
            }
            candidate=SelectionState(destination,targetIds);active=null;
        }
        var cost=catalog.QuoteSelection(definition,command.SelectionOperation,command.Mode,coupon);
        if(cost.Gold<0||cost.ResourceHash is not {Length:64}||cost.Materials.Any(pair=>pair.Key==0||pair.Value==0))
            throw new InvalidDataException("Selection payment resource is invalid");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var pair in cost.Materials.OrderBy(pair=>pair.Key))
        {
            uint remaining=pair.Value;
            var rows=all.Where(row=>row.Location==0&&row.Template.TemplateId==pair.Key&&SelectionPaymentRow(row,before,templates))
                .OrderBy(row=>row.Slot==command.SourceSlot?0:1).ThenBy(row=>row.Slot).ToArray();
            if(command.SelectionOperation==2&&!rows.Any(row=>row.Slot==command.SourceSlot))
                throw new InvalidDataException("Selection replacement material slot differs from its resource");
            foreach(var row in rows)
            {
                uint take=Math.Min(remaining,row.Count);if(take==0)break;
                debits.Add(new(row.InstanceId,take,row));remaining-=take;
            }
            if(remaining!=0)throw new InvalidDataException("Selection materials are insufficient");
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-cost.Gold));
        if(!pending)
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId
                ?LocalEquipmentSelectionCore.WithState(row,active):destination is not null&&row.InstanceId==destination.InstanceId
                    ?LocalEquipmentSelectionCore.WithState(row,candidate):row));
        var notice=!pending&&candidate is not null?command.SelectionOperation switch
            {2=>"装备遴选属性更替成功，属性档位已保留。",3=>"装备遴选属性转移成功，材料装备已保留。",_=>"装备圣者遴选属性已适用。"}:null;
        var noticeDefinition=destinationDefinition??definition;
        var firstLane=noticeDefinition.Lanes.Single(lane=>lane.Ordinal==0);
        byte firstAbility=Ability(candidate,0);
        var firstOption=firstAbility==0?null:SelectionOption(firstLane,firstAbility);
        var selection=new LocalEquipmentSelectionResult(source.InstanceId,destination?.InstanceId??Guid.Empty,active,candidate,pending,notice)
        {
            AnnounceMaximum=!pending&&command.SelectionOperation is 0 or 1&&firstOption is not null
                &&firstOption.Grade==firstLane.Options.Where(option=>option.Group==firstOption.Group&&option.AbilityId!=firstLane.DefaultAbilityId).Max(option=>option.Grade)
        };
        var resultData=new LocalEquipmentCraftResult(true,0,0,0,-1,0,0){SelectionResult=selection};
        var quote=new LocalEquipmentCraftQuote(cost.Gold,0,0,0,0,0,cost.Materials){ResourceHash=cost.ResourceHash};
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,definition.ResourceHash,destinationDefinition?.ResourceHash??cost.ResourceHash);
        string key=Key(before);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(resultData)));
        return new(next,resultData);
    }

    private static LocalEquipmentSelectionDefinition SelectionDefinition(LocalItemAsset row,LocalAssetsSnapshot assets,ILocalEquipmentCraftCatalog catalog)
    {
        LocalEquipmentSelectionCore.Validate(row);
        var definition=catalog.FindSelection(row.Template.TemplateId)??throw new InvalidDataException("Equipment has no prepared selection definition");
        bool complete=definition.Type=="remodel"?Remodelable(row):Ordinary(row);
        if(!complete||row.InstanceId==Guid.Empty||row.Count!=1||row.Attributes.Locked||row.Attributes.ExpiresAt is not null
            ||row.Template.MinimumLevel!=100||definition.MinimumLevel!=100||definition.Rarity!=4
            ||definition.ResourceHash!=row.Template.ResourceHash||definition.TemplateId!=row.Template.TemplateId
            ||definition.Type is not ("change epic" or "spring festival" or "remodel")
            ||definition.Type!="remodel"&&definition.AttachType!="[trade]"
            ||row.Location is not (0 or 3)||row.Location==0&&!LocalItemQuickSlots.OpenInventory(row,assets)
            ||definition.Lanes.IsDefaultOrEmpty||definition.Lanes.Length>4
            ||definition.Lanes.Where((lane,index)=>lane.Ordinal!=index||lane.DefaultAbilityId==0
                ||lane.ConditionKind is not (null or "remodel")).Any())
            throw new InvalidDataException("Selection equipment is locked expired opaque ineligible or differs from its resource");
        return definition;
    }
    private static bool SelectionPaymentRow(LocalItemAsset row,LocalAssetsSnapshot assets,ILocalItemTemplates templates)
        =>row.Template.Kind==LocalItemKind.Stackable&&!row.Attributes.Locked
            &&!LocalFixedExpirationPolicy.IsExpired(row,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            &&LocalItemQuickSlots.OpenInventory(row,assets)&&LocalItemRules.OrdinaryNew(row)
            &&templates.Get(row.Template.TemplateId) is {} prepared
            &&(LocalFixedExpirationPolicy.EffectiveResourceExpiration(prepared) is not {} preparedEnd||preparedEnd>DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            &&(LocalItemRules.SameBoxSourceTemplate(row.Template,prepared)
                // Fate reward boxes deliberately persisted this one voucher with a zero lifetime core.
                // Compare only that legacy acquisition shape; never rewrite the saved instance.
                ||row.Template.TemplateId==490023505&&!row.Template.PvfGiftItem&&row.Template.ResourceExpiration is null
                    &&row.Attributes.ExpiresAt is null&&prepared.PvfGiftItem&&prepared.ResourceExpiration is not null
                    &&LocalItemRules.SameBoxSourceTemplate(row.Template,prepared with {PvfGiftItem=false,ResourceExpiration=null}));
    private static bool SelectionLaneAvailable(LocalItemAsset row,LocalEquipmentSelectionLane lane)
        =>lane.Ordinal<4&&(lane.ConditionKind is null||lane.ConditionKind=="remodel"&&row.Attributes.Reinforcement>=lane.RequiredRemodelLevel);
    private static LocalEquipmentSelectionOption SelectionOption(LocalEquipmentSelectionLane lane,byte id)
        =>lane.Options.SingleOrDefault(option=>option.AbilityId==id)??throw new InvalidDataException("Selection ability is absent from its frozen resource lane");
    private static LocalEquipmentSelectionOption SelectionTransferOption(LocalEquipmentSelectionLane sourceLane,
        LocalEquipmentSelectionLane targetLane,LocalEquipmentSelectionOption source)
    {
        var matches=targetLane.Options.Where(option=>option.AbilityId!=targetLane.DefaultAbilityId
            &&option.Group==source.Group&&option.Grade==source.Grade).ToArray();
        // A shared global list gives each AbilityId its exact meaning. Eternal
        // lists deliberately contain several abilities at the same group/grade.
        if(sourceLane.ListId==targetLane.ListId)
            return matches.SingleOrDefault(option=>option.AbilityId==source.AbilityId)
                ??throw new InvalidDataException("The destination shared list lacks the exact selection ability");
        if(matches.Length==1)return matches[0];
        var exact=matches.Where(option=>option.ResourceHash==source.ResourceHash).ToArray();
        return exact.Length==1?exact[0]:throw new InvalidDataException("The destination selection group and grade are absent or ambiguous");
    }
    private static LocalItemAsset RemapSelectionTemplate(LocalItemAsset source,LocalItemAsset changed,ILocalEquipmentCraftCatalog catalog)
    {
        LocalEquipmentSelectionCore.Validate(source);
        var original=catalog.FindSelection(source.Template.TemplateId);
        var output=catalog.FindSelection(changed.Template.TemplateId);
        if(original is null||output is null||original.ResourceHash!=source.Template.ResourceHash
            ||output.ResourceHash!=changed.Template.ResourceHash||original.Type!=output.Type
            ||original.EquipmentType!=output.EquipmentType||original.Lanes.Length!=output.Lanes.Length)
            throw new InvalidDataException("Template conversion cannot prove the corresponding equipment selection resources");
        var ids=new byte[4];
        foreach(var lane in original.Lanes)
        {
            byte id=Ability(source.Attributes.Selection,lane.Ordinal);if(id==0)continue;
            var targetLane=output.Lanes.SingleOrDefault(target=>target.Ordinal==lane.Ordinal)
                ??throw new InvalidDataException("Template conversion omitted an applied selection lane");
            ids[lane.Ordinal]=SelectionTransferOption(lane,targetLane,SelectionOption(lane,id)).AbilityId;
        }
        var cleared=changed with {Attributes=changed.Attributes with {Selection=null}};
        return LocalEquipmentSelectionCore.WithState(cleared,SelectionState(changed,ids));
    }
    private static void ValidateSelectionIds(LocalItemAsset row,LocalEquipmentSelectionDefinition definition,IReadOnlyList<byte> ids)
    {
        for(int ordinal=0;ordinal<4;ordinal++)
        {
            if(ids[ordinal]==0)continue;
            var lane=definition.Lanes.SingleOrDefault(lane=>lane.Ordinal==ordinal)
                ??throw new InvalidDataException("Selection has an ability in an unavailable resource lane");
            var option=SelectionOption(lane,ids[ordinal]);
            if(option.AbilityId==lane.DefaultAbilityId||option.ResourceHash is not {Length:64})
                throw new InvalidDataException("Selection cannot store a resource default as an applied outcome");
        }
        _=row;
    }
}

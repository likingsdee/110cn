using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;

public interface ILocalQualityBoxCatalog
{
    LocalItemTemplate? Source(uint id);
    LocalItemTemplate? Target(uint id);
    LocalQualityBoxTargetFacts? TargetFacts(uint id)=>null;
    bool IsHighestQualitySource(uint id)=>LocalQualityBoxRules.Highest(id);
    // Mythology single-attribute box source; absent from the ordinary grade source family.
    LocalItemTemplate? MythologySource(uint id)=>null;
    LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)=>null;
    LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)=>null;
}
// Prepared from the same equipment resource as Target; never inferred from its display name.
public sealed record LocalQualityBoxTargetFacts(string ResourceHash,byte Rarity,byte CustomAbilityCount,byte CustomAbilityType)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousWeaponResourceHash {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstSoloWeaponResourceHash {get;init;}
}
public sealed record LocalQualityBoxCommand(ushort Sequence,ushort TargetSlot,uint TargetTemplate,ushort SourceSlot,ushort Mode,
    ushort Opcode=81,ushort Selection=0):SessionCommand
{
    public byte TargetList {get;init;}=0;
}
public sealed record LocalQualityBoxResult(ushort SourceSlot,uint Remaining);
public sealed record LocalQualityBoxPlan(LocalQualityBoxCommand Request,long UsedAt,uint Seed,Guid Target,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalQualityBoxResult Result,ILocalQualityBoxCatalog Catalog)
{public LocalChannelTownScene? TownScene {get;init;}}
public enum LocalQualityBoxStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalQualityBoxReplay(Guid Owner,long Epoch,int CharacterId,LocalQualityBoxCommand Request,long Revision,long AccountRevision,LocalQualityBoxResult Result):IModuleState
{public string? Scene {get;init;}}
public sealed record LocalQualityBoxOutcome(LocalQualityBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalQualityBoxResult? Applied=null,string? Reason=null,LocalQualityBoxReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalQualityBoxStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalQualityBoxRules
{
    // Explicit server policy adopted from 90CN itemquality.NewRandomSeed; not a recovered100 distribution.
    public const int RandomSeedCount=999999997;
    public const uint TopSeed=999999998;
    public static byte? RequiredRarity(uint source)=>source switch
    {10150860=>2,10150861=>3,10150862=>6,10150863=>4,10150903=>5,10302434=>4,_=>null};
    // The gold family and the event kaleido bands (fixed probability 80 99 / 100 100) all
    // declare the top grade tier; the frozen top seed remains the only verified mapping.
    public static bool Highest(uint source)=>source is 10150860 or 10150861 or 10150862 or 10150863 or 10150903 or 490000155
        or 2683895 or 490013009 or 490013699 or 490709514;
    public static LocalQualityBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQualityBoxCommand request,
        ILocalQualityBoxCatalog catalog,long now,uint seed,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        townScene?.RequireTown(account);LocalEquipmentCraftRules.RequireTown(account,townScene);
        var character=account.Selected!;
        if(now<=0||request.Opcode is not (81 or 1733 or 1826)||request.TargetList is not (0 or 3)
            ||(request.TargetList==0&&request.SourceSlot==request.TargetSlot)
            ||seed==0||seed>RandomSeedCount||(request.Opcode is 1733 or 1826)&&request.TargetTemplate!=0
            ||request.Opcode==1733&&request.Selection!=0)
            throw new InvalidDataException("Quality box requires distinct slots, a supported opcode and a frozen valid random seed");
        var rows=LocalItemRules.All(before);
        var source=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)??throw new InvalidDataException("Quality box source is absent");
        var target=rows.SingleOrDefault(x=>x.Location==request.TargetList&&x.Slot==request.TargetSlot)??throw new InvalidDataException("Quality box target is absent");
        var mythologySource=catalog.MythologySource(source.Template.TemplateId);
        var material=mythologySource??catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Quality box source resource is unavailable");
        bool mythologyBox=mythologySource is not null;
        // Ordinary and event grade boxes must not carry a request mode: the client's trailing U16
        // stays the mythology attribute ordinal, so a non-zero mode there would otherwise change
        // the target while still debiting the source.
        if(!mythologyBox&&request.Mode!=0)
            throw new InvalidDataException("Quality box requires mode 0 for ordinary and event sources");
        // The ordinary box's mythology tab sends1733 and consumes that same ordinary source.
        // Its liberated equivalent shares this operation. The selective1826 operation stays
        // exclusive to the mythology box; restricted grade/event sources cannot borrow it.
        bool ordinaryMythology=request.Opcode==1733&&source.Template.TemplateId is 15 or 897;
        if(mythologyBox?request.Opcode is not (81 or 1733 or 1826):request.Opcode!=81&&!ordinaryMythology)
            throw new InvalidDataException("Quality box source does not support this operation");
        uint targetTemplate=request.Opcode==81?request.TargetTemplate:target.Template.TemplateId;
        var definition=catalog.Target(targetTemplate)??throw new InvalidDataException("Quality box target resource is unavailable");
        bool jobAllowed=character.Job<=15?(source.Template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&source.Template.UsableJobs==ushort.MaxValue;
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,material)||source.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked||!source.Detail.IsEmpty
            ||character.Level<source.Template.MinimumLevel||!jobAllowed)
            throw new InvalidDataException("Quality box source identity, quantity or qualification changed");
        LocalMagicSealRules.ValidateState(target);
        bool mythic=target.Attributes.Mythology is not null;
        bool supported=SupportedTarget(target);
        if(target.Template.TemplateId!=targetTemplate||!SameTargetTemplate(target.Template,definition,catalog)
            ||target.Template.WornSlot is <12 or >25||target.Count!=1||target.InstanceId==Guid.Empty
            ||!supported||!LocalItemRules.Position(target,before)
            ||(request.TargetList==0&&target.Slot>LocalItemRules.BagLastSlot(target,before)))
            throw new InvalidDataException("Quality box requires complete equipment and validated option detail");
        if((mythologyBox||request.Opcode!=81)&&!mythic)
            throw new InvalidDataException("Mythology adjustment requires mythology equipment");
        // Source-declared target scope is checked for every operation, not only opcode81: a source
        // that cannot open a kind of equipment must not reach it through another mythology opcode.
        // 2683895 declares `[usable equip type] [weapon]`; the two event boxes list every worn
        // ordinary type but omit `[title]`, so the title slot stays outside their native scope.
        if(source.Template.TemplateId==2683895&&target.Template.Kind!=LocalItemKind.Weapon
            ||source.Template.TemplateId is 490013009 or 490013699&&target.Template.WornSlot==13)
            throw new InvalidDataException("Event quality box requires its declared equipment types");
        if(source.Template.TemplateId==490709514)
        {
            var facts=catalog.TargetFacts(target.Template.TemplateId);
            // This event silver variant excludes mythology rarity7 and levels outside1..100.
            // Its twelve-type vector omits both title13 and support-weapon24.
            if(target.Template.WornSlot is 13 or 24||target.Template.MinimumLevel is <1 or >100
                ||facts is null||facts.ResourceHash!=definition.ResourceHash||facts.Rarity==7)
                throw new InvalidDataException("Silver quality box requires its declared equipment types, level1..100 and non-mythology rarity");
        }
        foreach(var row in new[]{source,target})
            if(LocalFixedExpirationPolicy.IsExpired(row,now))
                throw new InvalidDataException("Quality box source or target has expired");
        if(RequiredRarity(source.Template.TemplateId) is {} rarity)
        {
            var facts=catalog.TargetFacts(target.Template.TemplateId);
            if(target.Template.WornSlot==13||facts is null||facts.ResourceHash!=definition.ResourceHash||facts.Rarity!=rarity
                ||source.Template.TemplateId==10302434&&(facts.CustomAbilityCount==0||facts.CustomAbilityType!=2))
                throw new InvalidDataException("Special quality box requires its verified rarity, non-title target and production qualifier");
        }
        if(source.Template.TemplateId==490000155)
        {
            var facts=catalog.TargetFacts(target.Template.TemplateId);
            // Exact source snapshot has native usable-equip vector[22,23] and an empty ID denylist.
            if(target.Template.WornSlot is not (22 or 23)||facts is null||facts.ResourceHash!=definition.ResourceHash||facts.Rarity==7)
                throw new InvalidDataException("Gold quality box requires support or magic stone equipment outside native rarity7");
        }
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
        LocalItemAsset changed;
        if(request.Opcode==1733)
        {
            var state=catalog.RerollAllMythology(target.Template,target.Attributes.Mythology!,seed)
                ??throw new InvalidDataException("Mythology all attribute reroll is unavailable");
            changed=WithMythology(target,state);
        }
        else if(mythologyBox)
        {
            var state=catalog.RerollMythology(target.Template,target.Attributes.Mythology!,request.Selection,seed)
                ??throw new InvalidDataException("Mythology single attribute reroll is unavailable");
            changed=WithMythology(target,state);
        }
        else
        {
            uint appliedSeed=catalog.IsHighestQualitySource(source.Template.TemplateId)?TopSeed:seed;
            var raw=target.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),appliedSeed);
            changed=target with {Attributes=target.Attributes with {QualitySeed=appliedSeed},Raw119=raw.ToImmutableArray()};
        }
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==target.InstanceId?changed:x));
        var syncedCharacter=character with {Weapon=next.Equipped,Worn=next.Worn};
        LocalAssetsRules.Validate(next,account with {Selected=syncedCharacter});
        return new(request,now,seed,target.InstanceId,character,next,new(source.Slot,source.Count-1),catalog){TownScene=townScene};
    }
    // Equipment targets are compared as the exact stored snapshot; legacy mythology instances
    // predate the variant metadata and carry neither hash nor option count, so the definition's
    // declared profile is mirrored for the comparison only.
    private static bool SameTargetTemplate(LocalItemTemplate saved,LocalItemTemplate definition,ILocalQualityBoxCatalog catalog)
    {
        if(saved==definition)return true;
        // 仅对比副本接受本武器两个历史版本的精确摘要，不改写存档或放宽其余模板字段。
        if(saved.Kind==LocalItemKind.Weapon && definition.Kind==LocalItemKind.Weapon
            && saved.TemplateId==definition.TemplateId && saved.ResourceHash!=definition.ResourceHash
            && catalog.TargetFacts(definition.TemplateId) is {} facts && facts.ResourceHash==definition.ResourceHash
            && saved.MatchesPreviousWeapon(facts.PreviousWeaponResourceHash,facts.FirstSoloWeaponResourceHash))
            saved=saved with {ResourceHash=definition.ResourceHash};
        // Older special equipment used a synthetic 45 maximum before the parser
        // adopted native zero durability. Compare that one legacy field only;
        // the committed instance and every other template fact remain unchanged.
        if(LocalItemRules.DurabilityFreeEquipment(saved)&&saved.MaximumDurability==45&&definition.MaximumDurability==0)
            saved=saved with {MaximumDurability=0};
        // local_weapon_assets 表未单独持久化 ArcherPermitted，110CN 弓箭手武器经 FromWeapon 还原后该布尔为 false，
        // 若模板确为武器且 UsableJobs/WeaponQualification 已包含弓箭手权限，仅在比对副本上补齐该标记。
        if(saved.Kind==LocalItemKind.Weapon&&!saved.ArcherPermitted&&definition.ArcherPermitted
            &&(saved.UsableJobs==ushort.MaxValue||(saved.WeaponQualification.Verified&&saved.WeaponQualification.Jobs.Any(j=>j.Job==16))))
            saved=saved with {ArcherPermitted=true};
        if(saved==definition)return true;
        return saved.MythologyHash is null&&saved.MythologyOptions==0
            &&saved with {MythologyHash=definition.MythologyHash,MythologyOptions=definition.MythologyOptions}==definition;
    }
    // Grade adjustment accepts the same reinforcement/amplify/forge/enchant surface as ordinary
    // crafting; mythology only contributes its validated five-byte variant window.
    private static bool SupportedTarget(LocalItemAsset target)
    {
        var stripped=target with {Attributes=target.Attributes with {MagicSeal=null}};
        if(stripped.Attributes.Mythology is not {} state)
        {
            if(LocalEquipmentCraftRules.Ordinary(stripped,allowMythology:false,allowUnpurified:true))return true;
            // 110 级史诗/自定义/巴卡尔融合武器在 raw119[114..118] 携带扩展词条/融合字节，
            // 品级调整箱仅改写 raw119[6..9] QualitySeed，不触碰扩展字节，去壳后校验其余普通核心即可。
            if(stripped.Raw119.Length==119 && (stripped.Attributes.Epic110Options is not null
                || stripped.Raw119[114]!=0 || stripped.Raw119[115]!=0 || stripped.Raw119[116]!=0
                || stripped.Raw119[117]!=0 || stripped.Raw119[118]!=0))
            {
                var raw110=stripped.Raw119.ToArray();
                raw110.AsSpan(114,5).Clear();
                return LocalEquipmentCraftRules.Ordinary(stripped with
                {
                    Raw119=raw110.ToImmutableArray(),
                    Attributes=stripped.Attributes with {Epic110Options=null}
                },allowMythology:false,allowUnpurified:true);
            }
            return false;
        }
        if(!LocalMythologyRules.Valid(stripped.Template,state)||stripped.Raw119.Length!=119
            ||!stripped.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()))return false;
        var raw=stripped.Raw119.ToArray();Array.Clear(raw,114,5);
        return LocalEquipmentCraftRules.Ordinary(stripped with
        {
            Template=stripped.Template with {MythologyHash=null,MythologyOptions=0},
            Attributes=stripped.Attributes with {Mythology=null},Raw119=raw.ToImmutableArray()
        });
    }
    // Variant IDs occupy the native mythology window; every other opaque byte stays owned by the target.
    private static LocalItemAsset WithMythology(LocalItemAsset target,LocalMythologyState state)
    {
        var raw=target.Raw119.ToArray();var bytes=state.Bytes();
        for(int index=0;index<bytes.Length;index++)raw[114+index]=bytes[index];
        return target with {Attributes=target.Attributes with {Mythology=state},Raw119=raw.ToImmutableArray()};
    }
    public static LocalAssetsSnapshot RestoreTarget(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalQualityBoxPlan plan)
    {
        var original=LocalItemRules.All(before).Single(x=>x.InstanceId==plan.Target);
        return LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==plan.Target?original:x));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQualityBoxPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.Seed,plan.TownScene);
        if(expected.Target!=plan.Target||expected.Result!=plan.Result||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Quality box plan changes unrelated assets or account facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,RestoreTarget(before,plan.Assets,plan),townScene:plan.TownScene);
    }
}
public sealed class LocalQualityBoxExecutor(ILocalAssetsStore store,ILocalQualityBoxCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null,Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalQualityBoxCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalQualityBoxStatus status,string? reason=null,LocalQualityBoxResult? applied=null)=>new("LocalQualityBox",new LocalQualityBoxOutcome(status,account,assets,applied,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalQualityBoxStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
            return Reject(LocalQualityBoxStatus.Rejected,"Quality box requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalQualityBoxReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision
                &&replay.Scene==townScene?.TownIdentity)
                return Reject(LocalQualityBoxStatus.Replay,applied:replay.Result);
            int ticket=(draw??RandomNumberGenerator.GetInt32)(LocalQualityBoxRules.RandomSeedCount);
            if(ticket<0||ticket>=LocalQualityBoxRules.RandomSeedCount)throw new InvalidDataException("Quality seed generator is out of range");
            var plan=LocalQualityBoxRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),checked((uint)ticket+1),townScene);
            var write=await store.PrepareQualityBoxAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalQualityBox",new LocalQualityBoxOutcome(LocalQualityBoxStatus.Used,next,items,plan.Result,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision,plan.Result){Scene=townScene?.TownIdentity}));
                return new("LocalQualityBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalQualityBoxStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalQualityBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalQualityBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalQualityBoxStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalQualityBoxStatus.Rejected,"Quality box values exceed native range");}
    }
}

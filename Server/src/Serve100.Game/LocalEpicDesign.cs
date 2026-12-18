using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Game;

public sealed record LocalEpicDesignDefinition(LocalItemTemplate Source,ImmutableDictionary<uint,uint> Replacements,int MappingRows);
public sealed record LocalEpicDesignTarget(LocalItemTemplate Template,string AttachType);
public interface ILocalEpicDesignCatalog
{
    LocalEpicDesignDefinition? Source(uint id);
    LocalEpicDesignTarget? Target(uint id);
}
public interface ILocalEpicDesignStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareEpicDesignAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEpicDesignPlan plan,CancellationToken token);
}
public sealed record LocalEpicDesignCommand(ushort Sequence,ushort SourceSlot,uint TargetList,uint TargetSlot,
    byte List=0,uint Reserved=0,uint Action=136):SessionCommand;
public sealed record LocalEpicDesignPlan(LocalEpicDesignCommand Request,long UsedAt,Guid Target,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalEpicDesignCatalog Catalog);
public static class LocalEpicDesignRules
{
    public static LocalEpicDesignPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEpicDesignCommand request,
        ILocalEpicDesignCatalog catalog,long now)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        var character=account.Selected!;
        if(now<=0||request.List!=0||request.Reserved!=0||request.Action!=136||request.TargetList is not (0 or 3)||request.TargetSlot>ushort.MaxValue)
            throw new InvalidDataException("Epic design request has unsupported source or target arguments");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Epic design source slot is empty");
        var definition=catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Epic design source resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||source.Template.FirstBagSlot!=65
            ||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0
            ||source.Attributes.Locked||!source.Detail.IsEmpty||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Epic design source identity or qualification changed");
        var target=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==request.TargetList&&x.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Epic design selected equipment slot is empty");
        if(!definition.Replacements.TryGetValue(target.Template.TemplateId,out uint replacement))
            throw new InvalidDataException("Epic design does not list the selected equipment");
        var input=catalog.Target(target.Template.TemplateId)??throw new InvalidDataException("Epic design input resource is unavailable");
        var output=catalog.Target(replacement)??throw new InvalidDataException("Epic design output resource is unavailable");
        // Acquisition flags describe a fresh sealed/gift instance, not the
        // unsealed input's history. Every actual resource/qualification field
        // must still match the complete current PVF snapshot.
        var comparable=target.Template with {PvfGiftItem=input.Template.PvfGiftItem,InitialSealed=input.Template.InitialSealed};
        if(comparable!=input.Template||target.Template.Kind!=LocalItemKind.Equipment||!target.Template.WornSlotIsNative
            ||target.Template.WornSlot is <14 or >25 or 24||target.Count!=1||target.InstanceId==Guid.Empty
            ||!LocalItemRules.Position(target,before)||target.Location==0&&!LocalItemQuickSlots.OpenInventory(target,before)
            ||target.Raw119.Length!=119||target.Detail.IsDefault||target.Attributes.Locked||target.Attributes.Binding!=0||target.Raw119[13]!=0
            ||target.Attributes.MagicSeal is not null||target.Attributes.Mythology is not null
            ||!KnownCore(target)
            ||target.Attributes.ExpiresAt is not null||!Permanent(input.Template)||input.AttachType=="`[sealing trade]`"
            ||output.Template.Kind!=LocalItemKind.Equipment||!output.Template.WornSlotIsNative
            ||output.Template.TemplateId!=replacement||output.Template.WornSlot!=target.Template.WornSlot||!Permanent(output.Template)
            ||output.Template.MythologyHash is not null||target.Attributes.Durability>output.Template.MaximumDurability
            ||target.Location==3&&(character.Level<output.Template.MinimumLevel||!LocalItemRules.PermitsJob(output.Template.UsableJobs,character.Job)||target.Attributes.HasUnidentifiedAmplification))
            throw new InvalidDataException("Epic design requires matching permanent unsealed unlocked equipment and permanent same-part result");
        LocalItemRules.Validate(target,before);
        // Both resource markers were verified when the definition was prepared.
        // Preserve the entire existing instance, including socket/fusion owners
        // and opaque detail. Only the resource template changes; neither the
        // ticket's expiry nor fresh acquisition sealing is copied to the result.
        var raw=target.Raw119.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw,target.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),replacement);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),target.Attributes.QualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),target.Attributes.Durability);
        var changed=target with {Template=output.Template,Raw119=raw.ToImmutableArray()};
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==target.InstanceId?changed:x));
        LocalAssetsRules.Validate(next,account);
        return new(request,now,target.InstanceId,character,next,catalog);
    }
    private static bool Permanent(LocalItemTemplate template)=>template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0
        &&!template.DailyDeletion&&template.WeeklyDeletionDay is null&&!template.FatigueTimeMonthlyDeletion;
    private static bool KnownCore(LocalItemAsset target)
    {
        var a=target.Attributes;var raw=target.Raw119.AsSpan();
        return a.Reinforcement<=31&&a.Forge<=8&&(a.AmplificationType<=4||a.HasUnidentifiedAmplification)
            &&(a.AmplificationType!=0||a.AmplificationValue==0)&&(a.Enchantment!=0||a.EnchantUpgradeCount==0)
            &&raw[10]==a.Reinforcement&&raw[0x57]==a.Forge&&raw[19]==a.VisibleAmplificationType
            &&BinaryPrimitives.ReadUInt16LittleEndian(raw[20..])==a.VisibleAmplificationValue
            &&BinaryPrimitives.ReadUInt32LittleEndian(raw[14..])==a.Enchantment&&raw[18]==a.EnchantUpgradeCount;
    }
    public static LocalAssetsSnapshot RestoreTarget(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalEpicDesignPlan plan)
    {
        var original=LocalItemRules.All(before).Single(x=>x.InstanceId==plan.Target);
        return LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==plan.Target?original:x));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEpicDesignPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt);
        if(expected.Target!=plan.Target||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Epic design proof changes unrelated assets or the preserved equipment instance");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,RestoreTarget(before,plan.Assets,plan));
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalMythologyTransformProduct(LocalItemTemplate Template,ImmutableArray<ImmutableArray<byte>> Options);
public sealed record LocalMythologyTransformRow(uint TemplateId,int Weight);
public sealed record LocalMythologyTransformDefinition(LocalItemTemplate Source,
    ImmutableDictionary<uint,ImmutableArray<LocalMythologyTransformRow>> Groups,
    ImmutableDictionary<uint,LocalMythologyTransformProduct> Products);

public static partial class LocalEquipmentCraftRules
{
    public static ImmutableArray<LocalMythologyTransformRow> MythologyTransformPool(LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==command.SourceSlot)
            ??throw new InvalidDataException("Mythology transformation voucher slot is empty");
        var definition=catalog.FindMythologyTransform(source.Template.TemplateId)
            ??throw new InvalidDataException("Mythology transformation voucher is unavailable");
        if(!definition.Groups.TryGetValue(command.TemplateId,out var pool))
            throw new InvalidDataException("Mythology transformation input is not listed by this voucher");
        var candidates=pool.Where(row=>row.TemplateId!=command.TemplateId).ToImmutableArray();
        if(candidates.IsEmpty||candidates.Any(row=>row.Weight<=0||!definition.Products.ContainsKey(row.TemplateId)))
            throw new InvalidDataException("Mythology transformation output pool is incomplete");
        return candidates;
    }
    public static LocalMythologyTransformProduct MythologyTransformProduct(LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw)
    {
        var pool=MythologyTransformPool(before,command,catalog);
        if(draw<0||draw>=pool.Sum(row=>row.Weight))throw new InvalidDataException("Mythology transformation draw is outside the complete pool");
        uint id=0;foreach(var row in pool){if(draw<row.Weight){id=row.TemplateId;break;}draw-=row.Weight;}
        var source=LocalItemRules.All(before).Single(row=>row.Location==0&&row.Slot==command.SourceSlot);
        return catalog.FindMythologyTransform(source.Template.TemplateId)!.Products[id];
    }
    private static LocalEquipmentCraftPlan PlanMythologyTransform(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw,int qualityRoll)
    {
        if(command.List!=0||command.SourceList!=0||command.Slot==command.SourceSlot||command.TemplateId==0
            ||command.MaterialSlot!=-1||command.ProtectionSlot!=-1||command.Npc!=-1||command.Mode!=0
            ||command.Selection!=-1||command.PortableTemplateId!=-1||qualityRoll<0)
            throw new InvalidDataException("Unsupported mythology transformation input");
        var rows=LocalItemRules.All(before);
        var target=rows.SingleOrDefault(row=>row.Location==0&&row.Slot==command.Slot)
            ??throw new InvalidDataException("Mythology transformation target slot is empty");
        var source=rows.SingleOrDefault(row=>row.Location==0&&row.Slot==command.SourceSlot)
            ??throw new InvalidDataException("Mythology transformation voucher slot is empty");
        var definition=catalog.FindMythologyTransform(source.Template.TemplateId)
            ??throw new InvalidDataException("Mythology transformation voucher is unavailable");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(source.InstanceId==Guid.Empty||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,before)
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||!LocalItemRules.OrdinaryNew(source)
            ||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||account.Selected!.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,account.Selected.Job))
            throw new InvalidDataException("Mythology transformation voucher is locked expired or changed");
        if(target.Template.TemplateId!=command.TemplateId||target.InstanceId==Guid.Empty||target.Count!=1
            ||!LocalItemQuickSlots.OpenInventory(target,before)
            ||!definition.Products.TryGetValue(target.Template.TemplateId,out var input))
            throw new InvalidDataException("Mythology transformation target is ineligible or differs from its frozen resource");
        var normalizedTarget=NormalizeLegacyTarget(target,input.Template,catalog.InheritanceEmblems);
        if(!Ordinary(normalizedTarget,true)||!PermanentTexture(normalizedTarget.Template)
            ||normalizedTarget.Template.MythologyHash is null||normalizedTarget.Attributes.Amalgamation is not null
            ||normalizedTarget.Attributes.Selection is not null||normalizedTarget.Attributes.DisjointRestricted||normalizedTarget.Attributes.BanTransportStone
            ||normalizedTarget.Attributes.EpicExchangeInstance||normalizedTarget.Template.RentalWeapon
            ||normalizedTarget.Template with {PvfGiftItem=input.Template.PvfGiftItem,InitialSealed=input.Template.InitialSealed}!=input.Template)
            throw new InvalidDataException("Mythology transformation target is ineligible or differs from its frozen resource");
        var product=MythologyTransformProduct(before,command,catalog,draw);var template=product.Template;
        if(product.Options.Length!=template.MythologyOptions||command.MythologyRolls.Length!=product.Options.Length)
            throw new InvalidDataException("Mythology transformation needs every frozen variant draw");
        var values=new byte[5];
        for(int i=0;i<product.Options.Length;i++)
        {
            int roll=command.MythologyRolls[i];
            if(roll<0||roll>=product.Options[i].Length)throw new InvalidDataException("Mythology variant draw is outside its declared values");
            values[i]=product.Options[i][roll];
        }
        var mythology=new LocalMythologyState(template.MythologyHash!,template.MythologyOptions,values[0],values[1],values[2],values[3],values[4]);
        // A conversion resets all enhancements and exclusive options. Keep the one
        // durable target identity and slot; no copied opaque source bytes survive.
        var attributes=new LocalItemAttributes(checked((uint)(qualityRoll%999999990)+1),template.MaximumDurability,
            Binding:template.InitialSealed?(byte)1:(byte)0){Mythology=mythology};
        var raw=LocalMythologyRules.Raw(mythology).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw,target.Slot);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),attributes.QualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),attributes.Durability);raw[13]=attributes.Binding;
        var changed=new LocalItemAsset(target.InstanceId,template,1,0,target.Slot,attributes,raw.ToImmutableArray(),[]);
        if(!LocalMythologyRules.SupportedNew(changed))throw new InvalidDataException("Mythology transformation result has incomplete metadata");
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new());
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==target.InstanceId?changed:row));
        LocalAssetsRules.Validate(next,account);LocalAssetCarryingRules.ValidateTransition(account,before,next);
        var quote=new LocalEquipmentCraftQuote(0,source.Template.TemplateId,1,0,0,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=definition.Source.ResourceHash};
        var receiptInput=new LocalEquipmentCraftInput(command,target.InstanceId,draw,quote,target.Template.ResourceHash,template.ResourceHash){RewardSeed=qualityRoll};
        var result=new LocalEquipmentCraftResult(true,0,0,0,checked((short)source.Slot),source.Count-1,source.Template.TemplateId);
        string key=Key(before);
        return new(LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(receiptInput),JsonSerializer.Serialize(result))),result);
    }
    private static LocalItemAsset NormalizeLegacyTarget(LocalItemAsset target,LocalItemTemplate expected,ILocalEmblemCatalog? emblems)
    {
        if(!LocalItemRules.DurabilityFreeEquipment(expected)||expected.MaximumDurability!=0
            ||target.Template.MaximumDurability!=45||target.Attributes.Durability>45||target.Raw119.Length!=119)
            return target;
        ushort rawDurability=BinaryPrimitives.ReadUInt16LittleEndian(target.Raw119.AsSpan(11,2));
        if(rawDurability!=target.Attributes.Durability)
        {
            // Mythology grants store a tail-only core. A later quality adjustment
            // may fill the seed while slot, template and durability remain unset.
            uint rawSeed=BinaryPrimitives.ReadUInt32LittleEndian(target.Raw119.AsSpan(6,4));
            if(rawDurability!=0||target.Raw119.AsSpan(0,6).IndexOfAnyExcept((byte)0)>=0
                ||rawSeed!=0&&rawSeed!=target.Attributes.QualitySeed)return target;
            LocalEquipmentSocketRules.ValidateSavedSockets(target,emblems);
        }
        var raw=target.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),0);
        return target with
        {
            Template=target.Template with {MaximumDurability=0},
            Attributes=target.Attributes with {Durability=0},
            Raw119=raw.ToImmutableArray()
        };
    }
}

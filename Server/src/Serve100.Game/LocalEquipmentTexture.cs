using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEquipmentTextureDefinition(uint TemplateId,ImmutableArray<uint> Outputs,string ResourceHash);
public sealed record LocalEquipmentTextureSubstitution(uint OriginalMaterialId,uint ReplaceMaterialId,uint ReplaceCount);
public sealed record LocalEquipmentTextureCost(long Gold,ImmutableDictionary<uint,uint> Materials,string ResourceHash)
{
    public ImmutableArray<LocalEquipmentTextureSubstitution> Substitutions {get;init;}=ImmutableArray<LocalEquipmentTextureSubstitution>.Empty;
}
public sealed record LocalEquipmentTextureMythologyDefinition(LocalItemTemplate Template,string OptionsHash);

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanTexture(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,LocalChannelTownScene? townScene)
    {
        catalog.RequireAccess(TownCharacter(account,townScene),command);
        if(command.List is not (0 or 3) || command.Selection is <0 or >4 || command.PortableTemplateId< -1
            ||command.MaterialSlot!=-1||command.ProtectionSlot!=-1||command.NpcMaterialSlot!=-1
            ||command.Mode!=0||command.SourceSlot!=65535||command.BookAction!=-1)
            throw new InvalidDataException("Equipment texture change has unsupported source or target fields");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==command.List&&row.Slot==command.Slot)
            ??throw new InvalidDataException("Equipment texture inventory slot is empty");
        var group=catalog.FindTexture(source.Template.TemplateId)
            ??throw new InvalidDataException("Equipment is absent from the texture conversion resource");
        var prepared=templates.Get(source.Template.TemplateId)??throw new InvalidDataException("Texture input template is unavailable");
        var sourceMythology=catalog.FindTextureMythology(source.Template.TemplateId);
        if(sourceMythology is not null)
        {
            if(sourceMythology.Template with {MythologyHash=prepared.MythologyHash,MythologyOptions=prepared.MythologyOptions}!=prepared)
                throw new InvalidDataException("Texture mythology input differs from the prepared base template");
            prepared=sourceMythology.Template;
        }
        var comparable=source.Template with {PvfGiftItem=prepared.PvfGiftItem,InitialSealed=prepared.InitialSealed,
            OzmaFilmVariants=source.Template.OzmaFilmVariants??prepared.OzmaFilmVariants,
            WeaponQualification=LocalWeaponQualification.Unknown.Equals(source.Template.WeaponQualification)
                &&LocalWeaponQualification.None.Equals(prepared.WeaponQualification)
                ?prepared.WeaponQualification:source.Template.WeaponQualification};
        if(source.Attributes.Locked)throw CraftError(214,"Texture input armor is locked");
        bool validSourcePos=source.Location==0?LocalItemQuickSlots.OpenInventory(source,before):source.Location==3&&LocalItemRules.WearSlot(source);
        if(group.TemplateId!=source.Template.TemplateId||group.Outputs.Length!=5||group.ResourceHash.Length!=64
            ||comparable!=prepared||source.Template.Kind!=LocalItemKind.Equipment||!source.Template.WornSlotIsNative
            ||source.Template.WornSlot is <14 or >18||source.InstanceId==Guid.Empty||source.Count!=1
            ||command.TemplateId!=0&&command.TemplateId!=source.Template.TemplateId
            ||!validSourcePos||source.Raw119.Length!=119
            ||source.Detail.IsDefault||source.Detail.Length is not (0 or 5)
            ||source.Attributes.Binding!=0||source.Raw119[13]!=0
            ||LocalFixedExpirationPolicy.EffectiveExpiry(source) is not null||source.Attributes.MagicSeal is not null
            ||(source.Attributes.Mythology is not null||source.Template.MythologyHash is not null)&&sourceMythology is null
            ||source.Attributes.TitleEnchant is not null||!PermanentTexture(source.Template)||!TextureCore(source))
            throw new InvalidDataException("Texture input must be complete permanent unsealed unlocked armor");
        LocalItemRules.Validate(source,before);
        uint outputId=group.Outputs[command.Selection];
        bool samePrimaryTexture=outputId==source.Template.TemplateId;
        var output=templates.Get(outputId)??throw new InvalidDataException("Texture result template is unavailable");
        var outputMythology=catalog.FindTextureMythology(outputId);
        if(sourceMythology is not null)
        {
            LocalMythologyRules.Validate(source);
            if(outputMythology is null||sourceMythology.OptionsHash!=outputMythology.OptionsHash
                ||sourceMythology.Template.MythologyOptions!=outputMythology.Template.MythologyOptions
                ||outputMythology.Template with {MythologyHash=output.MythologyHash,MythologyOptions=output.MythologyOptions}!=output)
                throw new InvalidDataException("Texture mythology output does not preserve the exact ordered option profile");
            output=outputMythology.Template;
        }
        if(!LocalItemRules.ValidTemplate(output)||output.Kind!=LocalItemKind.Equipment||!output.WornSlotIsNative
            ||output.TemplateId!=outputId||output.WornSlot!=source.Template.WornSlot||!PermanentTexture(output)
            ||output.MythologyHash is not null&&sourceMythology is null||output.OzmaFilmVariants!=prepared.OzmaFilmVariants)
            throw new InvalidDataException("Texture result must be permanent same-part armor with compatible durability");
        uint nextFusionSource=0;
        if(source.Attributes.Amalgamation is {} fusion)
        {
            LocalAmalgamationCore.Validate(source);
            if(fusion.Group is 6 or 19)
            {
                // 110CN Group 6 (MachineRevolution/Bakal armor) declares [equipment texture ignore],
                // yet each armor fusion film still has 5 texture template variants in PVF.
                // When a 5-texture group exists for the film, convert it in lockstep so client armor mastery matches.
                if(fusion.Group==6 && catalog.FindTexture(fusion.SourceTemplateId) is {Outputs.Length:5} filmGroup
                    && filmGroup.TemplateId==fusion.SourceTemplateId)
                {
                    uint convertedFilm=filmGroup.Outputs[command.Selection];
                    if(convertedFilm!=0 && convertedFilm!=fusion.SourceTemplateId)
                        nextFusionSource=convertedFilm;
                }
            }
            else
            {
                if(fusion.SourceTemplateId==LocalAmalgamationCore.ScentTemplateId)
                    throw new InvalidDataException("Weapon scent amalgamation cannot convert armor texture");
                var fusionRecipe=catalog.QuoteAmalgamation(fusion.SourceTemplateId,source.Template.TemplateId);
                if(fusionRecipe.Group is not (2 or 4))
                    throw new InvalidDataException("Equipment amalgamation group does not support texture conversion");
                var fusionGroup=catalog.FindTexture(fusion.SourceTemplateId)
                    ??throw new InvalidDataException("Amalgamation source is absent from the texture conversion resource");
                if(fusionGroup.TemplateId!=fusion.SourceTemplateId||fusionGroup.Outputs.Length!=5||fusionGroup.ResourceHash!=group.ResourceHash)
                    throw new InvalidDataException("Amalgamation source texture group is incomplete or stale");
                nextFusionSource=fusionGroup.Outputs[command.Selection];
                if(nextFusionSource==fusion.SourceTemplateId)
                    throw new InvalidDataException("Amalgamation source already has the selected texture");
                if(catalog.QuoteAmalgamation(nextFusionSource,outputId).Group!=fusionRecipe.Group)
                    throw new InvalidDataException("Converted amalgamation source does not match the target armor");
                if(fusionRecipe.Group==4)
                {
                    source=LocalAmalgamationCore.RestoreOzmaFilm(source,catalog);
                    var oldVariants=LocalAmalgamationCore.RequireOzmaVariants(catalog,fusion.SourceTemplateId);
                    var nextVariants=LocalAmalgamationCore.RequireOzmaVariants(catalog,nextFusionSource);
                    if(oldVariants!=nextVariants||!nextVariants.Contains(source.Raw119[0x72])
                        ||source.Raw119.AsSpan(0x73,4).IndexOfAnyExcept((byte)0)>=0)
                        throw new InvalidDataException("Converted Ozma amalgamation option profile differs from the source film");
                }
            }
        }
        if(samePrimaryTexture && nextFusionSource==0)
            throw new InvalidDataException("Equipment already has the selected texture");
        // Old film templates predate the option declaration. Convert the instance with
        // its existing option, or initialize the same option that fusion would select.
        if(prepared.OzmaFilmVariants is not null)source=LocalAmalgamationCore.PrepareOzmaDonor(source,catalog);
        var cost=catalog.QuoteTexture(checked((byte)command.Selection));
        if(cost.Gold<0||cost.Materials.Count==0||cost.ResourceHash!=group.ResourceHash)
            throw new InvalidDataException("Texture cost is incomplete or differs from the frozen group");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        long gold=cost.Gold;
        if(command.PortableTemplateId>=0)
        {
            debits.Add(TextureVoucher(account,before,source,command,catalog,templates));gold=0;
        }
        else if(before.Gold<gold)throw CraftError(22,"Equipment texture gold is insufficient");
        var requiredMaterials=command.PortableTemplateId>=0
            ?ImmutableDictionary<uint,uint>.Empty
            :ResolveTextureMaterials(cost,command.RequestedMaterialIds);
        foreach(var pair in requiredMaterials.OrderBy(pair=>pair.Key))
        {
            if(pair.Key==0||pair.Value==0)throw new InvalidDataException("Texture material quantity is invalid");
            var material=templates.Get(pair.Key)??throw new InvalidDataException("Texture payment template is unavailable");
            if(material.Kind!=LocalItemKind.Stackable||!PermanentTexture(material))
                throw new InvalidDataException("Texture payment requires its current permanent material template");
            uint left=pair.Value;
            foreach(var row in LocalItemRules.All(before).Where(row=>row.Location==0&&row.Template.TemplateId==pair.Key
                &&row.Template.Kind==LocalItemKind.Stackable&&(LocalItemQuickSlots.OpenInventory(row,before)||LocalSharedMaterialRules.IsShared(row))
                &&LocalItemRules.SameBoxSourceTemplate(row.Template,material)&&PermanentTexture(row.Template)
                &&!row.Attributes.Locked&&LocalFixedExpirationPolicy.EffectiveExpiry(row) is null&&LocalItemRules.OrdinaryNew(row)).OrderBy(row=>row.Slot))
            {
                uint amount=Math.Min(left,row.Count);if(amount==0)break;
                debits.Add(new(row.InstanceId,amount,row));left-=amount;
            }
            if(left!=0)throw CraftError(22,"Equipment texture materials are insufficient");
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-gold));
        var raw=source.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),outputId);
        // Server normalization for different native armor maxima: retain every
        // representable durability point, clamp only excess, and never repair.
        // This is not a claim about the original server's durability algorithm.
        ushort durability=Math.Min(source.Attributes.Durability,output.MaximumDurability);
        if(durability!=source.Attributes.Durability)BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),durability);
        var changed=source with {Template=output,Attributes=source.Attributes with {Durability=durability},Raw119=raw.ToImmutableArray()};
        if(nextFusionSource!=0)
        {
            changed=changed with {Attributes=changed.Attributes with {Amalgamation=source.Attributes.Amalgamation! with {SourceTemplateId=nextFusionSource}}};
            LocalAmalgamationCore.Validate(changed);
        }
        if(sourceMythology is not null)
            changed=changed with {Attributes=changed.Attributes with {Mythology=source.Attributes.Mythology! with {SourceHash=output.MythologyHash!}}};
        if(source.Attributes.Selection is not null)changed=RemapSelectionTemplate(source,changed,catalog);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?changed:row));
        LocalAssetsRules.Validate(next,account with {Selected=account.Selected! with {Weapon=next.Equipped,Worn=next.Worn}});LocalAssetCarryingRules.ValidateTransition(account,before,next);
        var quote=new LocalEquipmentCraftQuote(gold,0,0,0,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=cost.ResourceHash};
        var result=new LocalEquipmentCraftResult(true,0,0,0,-1,0,0);
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,0,quote,source.Template.ResourceHash,output.ResourceHash);
        string key=Key(before);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }
    private static ImmutableDictionary<uint,uint> ResolveTextureMaterials(LocalEquipmentTextureCost cost,ImmutableArray<uint> requestedMaterialIds)
    {
        if(cost.Substitutions.IsDefaultOrEmpty||requestedMaterialIds.IsDefaultOrEmpty)
            return cost.Materials;
        var resolved=cost.Materials.ToBuilder();
        foreach(var sub in cost.Substitutions)
        {
            if(sub.OriginalMaterialId==0||sub.ReplaceMaterialId==0||sub.ReplaceCount==0)continue;
            if(!requestedMaterialIds.Contains(sub.ReplaceMaterialId)||!resolved.ContainsKey(sub.OriginalMaterialId))continue;
            resolved.Remove(sub.OriginalMaterialId);
            resolved[sub.ReplaceMaterialId]=resolved.TryGetValue(sub.ReplaceMaterialId,out uint cur)?checked(cur+sub.ReplaceCount):sub.ReplaceCount;
        }
        return resolved.ToImmutable();
    }
    private static LocalAssetDebit TextureVoucher(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalItemAsset target,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates)
    {
        uint id=checked((uint)command.PortableTemplateId);
        var definition=catalog.FindPortableDevice(id)??throw new InvalidDataException("Portable texture source is unavailable");
        var prepared=templates.Get(id)??throw new InvalidDataException("Portable texture template is unavailable");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(definition.TemplateId!=id||definition.Method!=LocalEquipmentCraftMethod.Texture||definition.ResourceHash!=prepared.ResourceHash
            ||definition.MinimumTargetLevel<1||definition.MaximumTargetLevel>110||definition.MinimumTargetLevel>definition.MaximumTargetLevel
            ||target.Template.MinimumLevel<definition.MinimumTargetLevel||target.Template.MinimumLevel>definition.MaximumTargetLevel
            ||prepared.Kind!=LocalItemKind.Stackable||account.Selected!.Level<prepared.MinimumLevel
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(prepared) is {} end&&end<=now)
            throw new InvalidDataException("Portable texture source or target is ineligible");
        // Native C1538 identifies the template only. Choose one current eligible
        // stack deterministically; its full UID/count/core is frozen in the debit.
        var voucher=LocalItemRules.All(before).Where(row=>row.Template.TemplateId==id&&row.Count>0
            &&row.InstanceId!=Guid.Empty&&row.InstanceId!=target.InstanceId&&LocalItemQuickSlots.OpenInventory(row,before)
            &&LocalItemRules.SameBoxSourceTemplate(row.Template,prepared)&&row.Raw119.Length==119&&row.Detail.IsEmpty
            &&!row.Attributes.Locked&&!LocalFixedExpirationPolicy.IsExpired(row,now)
            &&LocalItemRules.OrdinaryNew(row)).OrderBy(row=>row.Slot).FirstOrDefault()
            ??throw new InvalidDataException("Portable texture voucher is missing locked expired or changed");
        return new(voucher.InstanceId,1,voucher);
    }
    private static bool PermanentTexture(LocalItemTemplate template)=>
        (LocalFixedExpirationPolicy.DisableFixedExpirations||template.ResourceExpiration is null)
        &&template.RelativeLifetimeSeconds==0&&!template.DailyDeletion&&template.WeeklyDeletionDay is null
        &&(LocalFixedExpirationPolicy.DisableFixedExpirations||!template.FatigueTimeMonthlyDeletion);
    private static bool TextureCore(LocalItemAsset source)
    {
        var a=source.Attributes;var raw=source.Raw119.AsSpan();
        return a.Reinforcement<=31&&a.Forge<=8&&(a.AmplificationType<=4||a.HasUnidentifiedAmplification)
            &&(a.AmplificationType!=0||a.AmplificationValue==0)&&(a.Enchantment!=0||a.EnchantUpgradeCount==0)
            &&raw[10]==a.Reinforcement&&raw[0x57]==a.Forge&&raw[19]==a.VisibleAmplificationType
            &&BinaryPrimitives.ReadUInt16LittleEndian(raw[20..])==a.VisibleAmplificationValue
            &&BinaryPrimitives.ReadUInt32LittleEndian(raw[14..])==a.Enchantment&&raw[18]==a.EnchantUpgradeCount;
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalItemAttributes
{
    // Native preview FE4D3C sets CreateData+DD bit1; inventory153 lane7B and actor flags share it.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Inherited {get;init;}
}
public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanInheritance(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,LocalChannelTownScene? townScene)
    {
        catalog.RequireAccess(TownCharacter(account,townScene),command);
        if(command.List is not (0 or 3)||command.SourceList is not (0 or 3)
            ||(command.List==command.SourceList&&command.Slot==command.SourceSlot)||command.PortableTemplateId< -1
            ||command.MaterialSlot!=-1||command.ProtectionSlot!=-1||command.NpcMaterialSlot!=-1||command.Mode!=0
            ||command.Selection!=-1||command.BookAction!=-1||command.Npc!=-1)
            throw new InvalidDataException("Equipment inheritance has unsupported source or target fields");
        var rows=LocalItemRules.All(before);
        var donor=rows.SingleOrDefault(row=>row.Location==command.SourceList&&row.Slot==command.SourceSlot);
        var target=rows.SingleOrDefault(row=>row.Location==command.List&&row.Slot==command.Slot);
        if(donor is null||target is null||donor.Template.TemplateId!=command.MaterialTemplateId||target.Template.TemplateId!=command.TemplateId)
            throw new InvalidDataException("Equipment inheritance reference is empty or changed");
        var sourceDefinition=InheritanceEquipment(donor,before,catalog);
        var targetDefinition=InheritanceEquipment(target,before,catalog);
        if(donor.InstanceId==target.InstanceId||sourceDefinition.TargetEquipmentSlot!=targetDefinition.TargetEquipmentSlot
            ||sourceDefinition.EquipmentType!=targetDefinition.EquipmentType)
            throw new InvalidDataException("Equipment inheritance needs distinct same-part equipment");
        var quote=catalog.QuoteInheritance(sourceDefinition,targetDefinition,command.CostOptionId ?? -1);
        if(quote.Gold<0||(quote.Gold==0&&(quote.MaterialId==0||quote.MaterialCount==0))
            ||(quote.MaterialId==0)!=(quote.MaterialCount==0)||quote.ResourceHash.Length!=64)
            throw new InvalidDataException("Equipment inheritance quote is incomplete");
        bool opened=LocalEquipmentSocketRules.ValidateSavedSockets(donor,catalog.InheritanceEmblems);
        LocalEquipmentSocketRules.ValidateSavedSockets(target,catalog.InheritanceEmblems);
        var a=donor.Attributes;
        if(!opened&&a.Reinforcement==0&&a.Forge==0&&a.Enchantment==0&&a.AmplificationType==0)
            throw new InvalidDataException("Equipment inheritance source has no supported crafting attributes");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        long goldCost=0;
        if(command.PortableTemplateId>=0)
        {
            uint id=checked((uint)command.PortableTemplateId);
            var device=catalog.FindPortableDevice(id)??throw new InvalidDataException("Portable inheritance device is unavailable");
            var template=templates.Get(id)??throw new InvalidDataException("Portable inheritance template is unavailable");
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(device.Method!=LocalEquipmentCraftMethod.Inheritance||device.TemplateId!=id||device.ResourceHash!=template.ResourceHash
                ||device.MinimumTargetLevel<1||device.MaximumTargetLevel>110||device.MinimumTargetLevel>device.MaximumTargetLevel
                ||new[]{sourceDefinition,targetDefinition}.Any(d=>d.MinimumLevel<device.MinimumTargetLevel||d.MinimumLevel>device.MaximumTargetLevel)
                ||template.Kind!=LocalItemKind.Stackable||account.Selected!.Level<template.MinimumLevel
                ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} expiry&&expiry<=now)
                throw new InvalidDataException("Portable inheritance device or target is ineligible");
            var voucher=rows.Where(row=>row.Template.TemplateId==id&&row.Count>0&&row.InstanceId!=Guid.Empty
                &&LocalItemQuickSlots.OpenInventory(row,before)&&LocalItemRules.SameBoxSourceTemplate(row.Template,template)
                &&!row.Attributes.Locked&&!LocalFixedExpirationPolicy.IsExpired(row,now)&&LocalItemRules.OrdinaryNew(row))
                .OrderBy(row=>row.Slot).FirstOrDefault()??throw new InvalidDataException("Portable inheritance device is missing expired locked or changed");
            debits.Add(new(voucher.InstanceId,1,voucher));
        }
        else
        {
            goldCost=quote.Gold;
            if(goldCost>0 && before.Gold<goldCost)throw CraftError(22,"Equipment inheritance gold is insufficient");
            if(quote.MaterialId!=0 && quote.MaterialCount!=0)
            {
                var template=templates.Get(quote.MaterialId)??throw new InvalidDataException("Inheritance material is unavailable");
                uint left=quote.MaterialCount;
                foreach(var row in rows.Where(row=>row.Template.TemplateId==quote.MaterialId
                    &&((row.Location==0&&(LocalItemQuickSlots.OpenInventory(row,before)||LocalSharedMaterialRules.IsShared(row)))
                        ||row.Location==LocalItemRules.CommonInventoryLocation)
                    &&LocalItemRules.SameBoxSourceTemplate(row.Template,template)
                    &&row.Template.Kind==LocalItemKind.Stackable&&PermanentTexture(row.Template)&&!row.Attributes.Locked
                    &&LocalFixedExpirationPolicy.EffectiveExpiry(row) is null&&LocalItemRules.OrdinaryNew(row))
                    .OrderBy(row=>row.Location==0?0:1).ThenBy(row=>row.Slot))
                {
                    uint take=Math.Min(left,row.Count);if(take==0)break;debits.Add(new(row.InstanceId,take,row));left-=take;
                }
                if(left!=0)throw CraftError(22,"Equipment inheritance material is insufficient");
            }
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(Gold:-goldCost));
        var cleared=WithAttributes(donor,a with {Reinforcement=0,Forge=0,AmplificationType=0,AmplificationValue=0,
            InitialAmplification=false,Enchantment=0,EnchantUpgradeCount=0});
        var inherited=WithAttributes(target,target.Attributes with {Reinforcement=a.Reinforcement,Forge=a.Forge,
            AmplificationType=a.AmplificationType,AmplificationValue=a.AmplificationValue,InitialAmplification=false,
            Enchantment=a.Enchantment,EnchantUpgradeCount=a.EnchantUpgradeCount,Inherited=true});
        (cleared,inherited)=LocalEquipmentSocketRules.MoveForInheritance(cleared,inherited);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==donor.InstanceId?cleared:row.InstanceId==target.InstanceId?inherited:row));
        LocalAssetsRules.Validate(next,account with {Selected=account.Selected! with {Weapon=next.Equipped,Worn=next.Worn}});LocalAssetCarryingRules.ValidateTransition(account,before,next);
        var result=new LocalEquipmentCraftResult(true,a.Reinforcement,a.Reinforcement,0,-1,0,quote.MaterialId);
        var input=new LocalEquipmentCraftInput(command,target.InstanceId,0,quote,donor.Template.ResourceHash,target.Template.ResourceHash);
        string key=Key(before);next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }
    private static LocalEquipmentCraftEquipmentDefinition InheritanceEquipment(LocalItemAsset row,LocalAssetsSnapshot assets,ILocalEquipmentCraftCatalog catalog)
    {
        var a=row.Attributes;var t=row.Template;
        bool validLocation=row.Location==0?LocalItemQuickSlots.OpenInventory(row,assets):row.Location==3&&LocalItemRules.WearSlot(row);
        if(row.InstanceId==Guid.Empty||row.Count!=1||!validLocation||!PermanentTexture(t)
            ||a.Binding!=0||row.Raw119.Length!=119||row.Raw119[13]!=0||a.HasUnidentifiedAmplification
            ||t.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||t.WornSlot is not (12 or >=14 and <=23 or 25)
            ||t.Kind==LocalItemKind.Equipment&&!t.WornSlotIsNative||a.TitleEnchant is not null
            ||!InheritanceOrdinary(row with {Template=t with {InitialSealed=false},Attributes=a with {InitialAmplification=false}}))
            throw new InvalidDataException("Inheritance needs complete permanent unsealed unlocked equipment");
        LocalItemRules.Validate(row,assets);
        var d=catalog.FindEquipment(t.TemplateId)??throw new InvalidDataException("Inheritance equipment resource is unavailable");
        bool sameResource=d.ResourceHash==t.ResourceHash || (t.Kind==LocalItemKind.Weapon && t.WornSlot==12
            && d.PreviousWeaponResourceHash is {Length:64} && d.PreviousWeaponResourceHash==t.ResourceHash);
        if(d.TemplateId!=t.TemplateId||!sameResource||d.MinimumLevel!=t.MinimumLevel||d.TargetEquipmentSlot!=t.WornSlot)
            throw new InvalidDataException("Inheritance equipment resource differs from its saved template");
        return d;
    }
    private static bool InheritanceOrdinary(LocalItemAsset row)
    {
        if(Ordinary(row,allowMythology:true))return true;
        // 110 级史诗/自定义/巴卡尔融合武器在 raw119[114..118] 与 Epic110Options 携带扩展词条/融合字节，
        // 继承仅转移打造与徽章，不触碰扩展字节，去壳后校验其余普通核心即可。
        if(row.Raw119.Length==119 && (row.Attributes.Epic110Options is not null
            || row.Raw119[114]!=0 || row.Raw119[115]!=0 || row.Raw119[116]!=0
            || row.Raw119[117]!=0 || row.Raw119[118]!=0))
        {
            var raw=row.Raw119.ToArray();
            raw.AsSpan(114,5).Clear();
            return Ordinary(row with
            {
                Raw119=raw.ToImmutableArray(),
                Attributes=row.Attributes with {Epic110Options=null}
            },allowMythology:true);
        }
        return false;
    }
}

using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanAmalgamation(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int firstDraw,int secondDraw,LocalChannelTownScene? townScene)
    {
        if(command.List!=0||command.SourceList!=0||command.Slot==command.SourceSlot
            ||command.TemplateId==0||command.MaterialTemplateId==0||command.Mode!=0)
            throw new InvalidDataException("Invalid amalgamation inventory references");
        var all=LocalItemRules.All(before);
        LocalItemAsset Get(ushort slot,uint template)
        {
            var row=all.SingleOrDefault(row=>row.Location==0&&row.Slot==slot);
            if(row is null||row.Template.TemplateId!=template||!LocalItemQuickSlots.OpenInventory(row,before)
                ||row.InstanceId==Guid.Empty||row.Attributes.Locked||row.Attributes.ExpiresAt is not null
                ||row.Template.Kind==LocalItemKind.Stackable&&templates.Get(template)?.ResourceHash!=row.Template.ResourceHash)
                throw new InvalidDataException("Amalgamation inventory item is absent, locked, expired or changed");
            LocalItemRules.Validate(row,before);
            return row;
        }
        var target=Get(command.Slot,command.TemplateId);
        var donor=Get(command.SourceSlot,command.MaterialTemplateId);
        var recipe=catalog.QuoteAmalgamation(donor.Template.TemplateId,target.Template.TemplateId);
        if(recipe.Group is not (1 or 2 or 4)||recipe.ResourceHash.Length!=64||recipe.Materials.Count==0)
            throw new InvalidDataException("Incomplete amalgamation recipe");
        catalog.RequireAccess(TownCharacter(account,townScene),command with {Mode=recipe.Group});
        RequireAmalgamationEquipment(target,catalog);
        byte first=0,second=0;
        if(recipe.Group==1)
        {
            if(donor.Template.TemplateId!=LocalAmalgamationCore.ScentTemplateId||!LocalItemRules.OrdinaryNew(donor))
                throw new InvalidDataException("Scent material is not usable");
            first=AmalgamationOption(recipe.First,firstDraw);
            second=AmalgamationOption(recipe.Second,secondDraw);
        }
        else RequireAmalgamationEquipment(donor,catalog);
        var fusionDonor = recipe.Group == 4 ? LocalAmalgamationCore.PrepareOzmaDonor(donor,catalog) : donor;
        var changed=LocalAmalgamationCore.Apply(target,fusionDonor,first,second);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new(donor.InstanceId,1,donor));
        foreach(var (id,quantity) in recipe.Materials.OrderBy(pair=>pair.Key))
        {
            if(id==command.MaterialTemplateId||id==command.TemplateId||quantity==0)
                throw new InvalidDataException("Invalid amalgamation material quote");
            uint left=quantity;
            var current=templates.Get(id)??throw new InvalidDataException("Amalgamation payment template is unavailable");
            foreach(var row in all.Where(row=>row.Template.TemplateId==id&&row.Template.Kind==LocalItemKind.Stackable
                &&row.Template.ResourceHash==current.ResourceHash&&LocalItemQuickSlots.OpenInventory(row,before)
                &&LocalItemRules.OrdinaryNew(row)&&row.Attributes.ExpiresAt is null).OrderBy(row=>row.Slot))
            {
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                left-=take;
                if(left==0)break;
            }
            if(left!=0)throw CraftError(22,"Amalgamation materials are insufficient");
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==target.InstanceId?changed:row));
        LocalAssetsRules.Validate(next,account);
        var quote=new LocalEquipmentCraftQuote(0,command.MaterialTemplateId,1,0,0,0,recipe.Materials){ResourceHash=recipe.ResourceHash};
        var input=new LocalEquipmentCraftInput(command,target.InstanceId,firstDraw,quote,target.Template.ResourceHash,donor.Template.ResourceHash)
            {RewardSeed=secondDraw};
        var result=new LocalEquipmentCraftResult(true,0,0,0,checked((short)donor.Slot),donor.Count-1,donor.Template.TemplateId);
        string key=Key(before);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }

    private static void RequireAmalgamationEquipment(LocalItemAsset row,ILocalEquipmentCraftCatalog catalog)
    {
        var a=row.Attributes;
        if(row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||row.Count!=1
            ||a.Binding!=0||row.Raw119[13]!=0||a.HasUnidentifiedAmplification||a.Amalgamation is not null
            ||a.MagicSeal is not null||row.Template.RentalWeapon||!PermanentTexture(row.Template)
            ||catalog.FindEquipment(row.Template.TemplateId) is not {} equipment||equipment.ResourceHash!=row.Template.ResourceHash
            ||equipment.TargetEquipmentSlot!=row.Template.WornSlot)
            throw new InvalidDataException("Amalgamation needs eligible unsealed and unfused equipment");
        if(!LocalItemRules.DurabilityFreeEquipment(row.Template)&&row.Attributes.Durability!=row.Template.MaximumDurability)
            throw CraftError(190,"Amalgamation requires fully repaired equipment");
    }



    private static byte AmalgamationOption(ImmutableArray<LocalAmalgamationAffix> pool,int draw)
    {
        if(pool.IsDefaultOrEmpty||draw<0||draw>=pool.Sum(option=>option.Weight))
            throw new InvalidDataException("Invalid amalgamation ability roll");
        foreach(var option in pool)
        {
            if(draw<option.Weight)return option.Id;
            draw-=option.Weight;
        }
        throw new InvalidDataException("Incomplete amalgamation ability pool");
    }
}

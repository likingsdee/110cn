using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanAmalgamationSeparate(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int seed,LocalChannelTownScene? townScene)
    {
        var target=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==command.Slot);
        if(command.List!=0||command.Mode!=0||target is null||target.Template.TemplateId!=command.TemplateId
            ||!LocalItemQuickSlots.OpenInventory(target,before)||target.InstanceId==Guid.Empty
            ||target.Attributes.Amalgamation is not {} fusion||target.Attributes.Locked||target.Attributes.ExpiresAt is not null
            ||target.Attributes.Binding!=0||target.Template.RentalWeapon||!Ordinary(target)
            ||catalog.FindEquipment(target.Template.TemplateId)?.ResourceHash!=target.Template.ResourceHash)
            throw new InvalidDataException("Separation requires an unlocked fused equipment instance in the ordinary bag");
        LocalItemRules.Validate(target,before);
        var recipe=catalog.QuoteAmalgamation(fusion.SourceTemplateId,target.Template.TemplateId);
        catalog.RequireAccess(TownCharacter(account,townScene),command with {Mode=recipe.Group});
        var material=templates.Get(fusion.SourceTemplateId)
            ??throw new InvalidDataException("Separation return template is unavailable");
        if(recipe.Group is not (1 or 2 or 4)||recipe.ResourceHash.Length!=64
            ||(recipe.Group==1?material.Kind!=LocalItemKind.Stackable:material.Kind!=LocalItemKind.Equipment))
            throw new InvalidDataException("Separation recipe is incomplete");
        var attributes=material.Kind==LocalItemKind.Stackable?new LocalItemAttributes(0,0)
            :new LocalItemAttributes((uint)seed%999999998+1,material.MaximumDurability);
        var grant = new LocalAssetGrant(material, 1, attributes);
        if (recipe.Group == 4) grant = LocalAmalgamationCore.ReturnedOzmaFilm(target,grant,catalog);
        var next=LocalAssetMutations.PlanChange(account,before,[],[grant],new());
        var returned=LocalItemRules.All(next).Single(row=>row.Template.TemplateId==material.TemplateId
            &&LocalItemRules.All(before).All(old=>old.Location!=row.Location||old.Slot!=row.Slot||old.Count<row.Count));
        var changed=LocalAmalgamationCore.WithoutState(target);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==target.InstanceId?changed:row));
        // The returned item receives its UID in the prepared asset transaction.
        // Validate the existing target here; storage validates the complete materialized plan.
        LocalItemRules.Validate(changed,next);
        var quote=new LocalEquipmentCraftQuote(0,material.TemplateId,1,0,0,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=recipe.ResourceHash};
        var input=new LocalEquipmentCraftInput(command,target.InstanceId,0,quote,target.Template.ResourceHash,material.ResourceHash)
            {RewardSeed=seed};
        var result=new LocalEquipmentCraftResult(true,0,0,0,checked((short)returned.Slot),returned.Count,material.TemplateId);
        string key=Key(before);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)));
        return new(next,result);
    }
}

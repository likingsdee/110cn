using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEpicExchangeDefinition(ImmutableHashSet<uint> Equipment,long Gold,
    ImmutableDictionary<uint,uint> Materials,string ResourceHash);

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanEpicExchange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,int draw,LocalChannelTownScene? townScene)
    {
        catalog.RequireAccess(TownCharacter(account,townScene),command);
        if(command.List!=0||command.Mode is not (3 or 5)||command.MaterialSlot!=-1||command.ProtectionSlot!=-1
            ||command.Npc!=-1||command.NpcMaterialSlot!=-1||command.SourceList!=0||command.SourceSlot!=65535
            ||command.Selection!=-1||command.PortableTemplateId!=-1||command.BookAction!=-1
            ||command.SelectionOperation!=0||command.SelectionRolls is not null||command.SelectionPending is not null
            ||draw is <0 or >=999999998)
            throw new InvalidDataException("Soul exchange has unsupported request fields");
        var definition=catalog.FindEpicExchange(command.Mode)??throw new InvalidDataException("Epic exchange resource is unavailable for this mode");
        if(definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.Gold<0
            ||definition.Materials.Count==0||definition.Equipment.Count<2
            ||!definition.Equipment.Contains(command.TemplateId)||!definition.Equipment.Contains(command.MaterialTemplateId)
            ||command.TemplateId==command.MaterialTemplateId)
            throw new InvalidDataException("Epic exchange requires different equipment from the selected resource group");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==command.Slot)
            ??throw new InvalidDataException("Soul exchange source slot is empty");
        var prepared=templates.Get(command.TemplateId)??throw new InvalidDataException("Soul exchange source template is unavailable");
        // Early Ozma grants predate the option list in template_json. Validate
        // their original bytes against the matching current resource, and debit the original row.
        var sourceTemplate=source.Template;
        if(command.Mode==5)
        {
            if(prepared.OzmaFilmVariants is null)throw new InvalidDataException("Golden confession source has no prepared film options");
            sourceTemplate=sourceTemplate with {OzmaFilmVariants=sourceTemplate.OzmaFilmVariants??prepared.OzmaFilmVariants};
        }
        if(source.Template.TemplateId!=command.TemplateId||source.InstanceId==Guid.Empty||source.Count!=1
            ||sourceTemplate with {PvfGiftItem=prepared.PvfGiftItem,InitialSealed=prepared.InitialSealed}!=prepared
            ||source.Template.Kind!=LocalItemKind.Equipment||!source.Attributes.EpicExchangeInstance
            ||!LocalItemQuickSlots.OpenInventory(source,before)||!PermanentTexture(source.Template)
            ||source.Attributes.Binding!=0||source.Raw119.Length!=119||source.Raw119[13]!=0
            ||source.Attributes.Amalgamation is not null||source.Attributes.Selection is not null
            ||source.Attributes.TitleEnchant is not null||source.Attributes.Mythology is not null||!Ordinary(source with {Template=sourceTemplate}))
            throw new InvalidDataException("Soul exchange requires a complete unlocked unsealed unfused eligible box instance");
        LocalItemRules.Validate(source,before);
        var output=templates.Get(command.MaterialTemplateId)??throw new InvalidDataException("Soul exchange result template is unavailable");
        if(!LocalItemRules.ValidTemplate(output)||output.Kind!=LocalItemKind.Equipment||!PermanentTexture(output)
            ||output.InitialSealed||output.MythologyHash is not null||output.AccountCommonInventory||command.Mode==5&&output.OzmaFilmVariants is null)
            throw new InvalidDataException("Soul exchange result must be permanent ordinary equipment");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();debits.Add(new(source.InstanceId,1,source));
        foreach(var pair in definition.Materials.OrderBy(pair=>pair.Key))
        {
            var material=templates.Get(pair.Key)??throw new InvalidDataException("Soul exchange payment template is unavailable");
            if(pair.Key==0||pair.Value==0||material.Kind!=LocalItemKind.Stackable||!PermanentTexture(material))
                throw new InvalidDataException("Soul exchange payment requires a current permanent material");
            uint left=pair.Value;
            foreach(var row in LocalItemRules.All(before).Where(row=>row.Location==0&&row.Template.TemplateId==pair.Key
                &&(LocalItemQuickSlots.OpenInventory(row,before)||LocalSharedMaterialRules.IsShared(row))
                &&LocalItemRules.SameBoxSourceTemplate(row.Template,material)&&PermanentTexture(row.Template)
                &&!row.Attributes.Locked&&row.Attributes.ExpiresAt is null&&LocalItemRules.OrdinaryNew(row)).OrderBy(row=>row.Slot))
            {
                uint amount=Math.Min(left,row.Count);if(amount==0)break;
                debits.Add(new(row.InstanceId,amount,row));left-=amount;
            }
            if(left!=0)throw new InvalidDataException("Soul exchange materials are insufficient");
        }
        // Native UI warning5867 explicitly discards upgrades and rolls quality.
        // The permanent output has no acquisition clock dependency; freeze one draw in the receipt.
        var grant=LocalGiftBoxRules.Grant(output,1,DateTimeOffset.UnixEpoch,checked((uint)draw+1));
        grant=grant with {Attributes=grant.Attributes with {EpicExchangeInstance=true,DisjointRestricted=true,BanTransportStone=true}};
        var quote=new LocalEquipmentCraftQuote(definition.Gold,0,0,0,0,0,definition.Materials){ResourceHash=definition.ResourceHash};
        var result=new LocalEquipmentCraftResult(true,0,0,0,-1,0,0);
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,output.ResourceHash);
        string key=Key(before);
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[grant],new(Gold:-definition.Gold),
            new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)),preferQuickSlots:false);
        return new(next,result);
    }
}

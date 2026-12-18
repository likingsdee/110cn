using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalRaidConverterDefinition(uint Device,string SourceHash,ImmutableHashSet<uint> Inputs,
    ImmutableDictionary<ushort,ImmutableArray<LocalItemTemplate>> Outcomes);

public static partial class LocalEquipmentCraftRules
{
    internal static ImmutableArray<LocalItemTemplate> RaidConverterPool(ILocalEquipmentCraftCatalog catalog,LocalEquipmentCraftCommand command)
    {
        var definition=catalog.FindRaidConverter(command.TemplateId);
        if(definition is null||command.Selection is <1 or >ushort.MaxValue
            ||!definition.Outcomes.TryGetValue((ushort)command.Selection,out var pool)||pool.IsDefaultOrEmpty)
            throw new InvalidDataException("Raid converter selection has no resource pool");
        return pool;
    }

    private static LocalEquipmentCraftPlan PlanRaidConverter(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int draw,int seed)
    {
        var pool=RaidConverterPool(catalog,command);
        var definition=catalog.FindRaidConverter(command.TemplateId)!;
        if(command.List!=0||command.ConverterSlots.IsDefault||command.ConverterSlots.Length!=3
            ||command.ConverterSlots.Contains(command.Slot)||draw<0||draw>=pool.Length||seed is <1 or >=999999999)
            throw new InvalidDataException("Invalid raid converter slots or roll");
        var bag=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        if(!bag.TryGetValue(command.Slot,out var source)||source.Template.TemplateId!=definition.Device
            ||source.Template.ResourceHash!=definition.SourceHash||source.Attributes.Locked||source.Attributes.ExpiresAt is not null
            ||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalItemRules.OrdinaryCore(source))
            throw new InvalidDataException("Raid converter source is unavailable");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new(source.InstanceId,1,source));
        foreach(var group in command.ConverterSlots.GroupBy(slot=>slot))
        {
            uint count=checked((uint)group.Count());
            if(!bag.TryGetValue(group.Key,out var item)||!definition.Inputs.Contains(item.Template.TemplateId)
                ||item.Count<count||!LocalItemQuickSlots.OpenInventory(item,before)||item.Attributes.Locked||item.Attributes.ExpiresAt is not null
                ||(definition.Device==490021300
                    ?item.Template.Kind!=LocalItemKind.Equipment||item.Attributes.Amalgamation is not null||!Ordinary(item)
                    :item.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.OrdinaryCore(item)))
                throw new InvalidDataException("Invalid or insufficient raid converter material");
            debits.Add(new(item.InstanceId,count,item));
        }
        var output=pool[draw];
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,new(0,0,0,0,0,0,ImmutableDictionary<uint,uint>.Empty),
            definition.SourceHash,output.ResourceHash){RewardSeed=seed};
        var result=new LocalEquipmentCraftResult(true,0,0,0,-1,0,output.TemplateId);
        var grant=LocalGiftBoxRules.Grant(output,1,DateTimeOffset.UnixEpoch,checked((uint)seed));
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[grant],new(),
            new(Key(before),JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)),preferQuickSlots:false);
        // A pattern may roll back into a stack already debited by this transaction.
        var debited=debits.ToDictionary(d=>d.InstanceId,d=>d.Count);
        var reward=LocalItemRules.All(next).Single(row=>row.Location==0&&row.Template.TemplateId==output.TemplateId
            &&row.Count==(bag.TryGetValue(row.Slot,out var old)&&old.InstanceId==row.InstanceId
                ?(long)old.Count-debited.GetValueOrDefault(old.InstanceId):0)+1);
        return new(next,result with {MaterialSlot=checked((short)reward.Slot)});
    }
}

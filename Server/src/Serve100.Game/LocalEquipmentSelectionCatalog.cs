using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEquipmentSelectionOption(byte Group,byte Grade,byte AbilityId,int Weight,
    string ResourceHash,string BasicExplain,string DetailExplain);
public sealed record LocalEquipmentSelectionLane(byte Ordinal,ushort ListId,byte DefaultAbilityId,
    string? ConditionKind,int RequiredRemodelLevel,ImmutableArray<LocalEquipmentSelectionOption> Options);
public sealed record LocalEquipmentSelectionDefinition(uint TemplateId,string ResourceHash,string Type,
    string EquipmentType,string WeaponType,int MinimumLevel,int Rarity,string AttachType,
    ImmutableArray<LocalEquipmentSelectionLane> Lanes);
public sealed record LocalEquipmentSelectionCost(long Gold,ImmutableDictionary<uint,uint> Materials,string ResourceHash);
public sealed record LocalEquipmentSelectionBlessingDefinition(uint TemplateId,string ResourceHash,bool RequireSingleInInventory);

public interface ILocalEquipmentSelectionCatalog
{
    LocalEquipmentSelectionDefinition? FindSelection(uint template)=>null;
    LocalEquipmentSelectionBlessingDefinition? FindSelectionBlessing(uint template)=>null;
    LocalEquipmentSelectionCost QuoteSelection(LocalEquipmentSelectionDefinition definition,byte operation,byte mode,uint coupon=0)
        =>throw new InvalidDataException("Equipment selection costs are unavailable");
    void RequireSelectionAccess(LocalCharacter character)
        =>throw new InvalidDataException("Equipment selection merchant is unavailable");
}

using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly HashSet<uint> _repairNpcs=[];
    private readonly Dictionary<uint,LocalEquipmentRepairDefinition> _repairItems=[];
    private bool _repairRatePrepared;
    private float? _repairRate;
    public int QuickRepairPercent {get;private set;}
    private bool _craftedRepairPrepared,_craftedRepair;
    private readonly object _repairPreparationGate=new();
    private readonly HashSet<uint> _placedDungeonRepairs=[];
    private bool _bladeWaitingRoomRepair;

    private void PreparePlacedRepairs()
    {
        bool HasShop(uint npc,uint shop,uint owner)
        {
            if(_resources.TryResolve("npc",npc) is not {} npcPath || _resources.OptionalText(npcPath) is not {} script
                || _resources.TryResolve("itemshop",shop) is not {} shopPath || _resources.OptionalText(shopPath) is not {} shopText
                || _resources.TryResolve("npc",owner) is null)return false;
            string role=CommerceResourceTexts.Block(script,"role");
            return Regex.IsMatch(role,$@"`\[item shop\]`\s+{shop}(?=\s|$)",RegexOptions.CultureInvariant)
                && uint.TryParse(CommerceResourceTexts.Section(shopText,"NPC").Trim(),out uint actual)&&actual==owner;
        }
        if(HasShop(100000610,100000353,100000610))_placedDungeonRepairs.Add(100000610);
        if(HasShop(1051,1005,1051))_placedDungeonRepairs.Add(1051);
        if(_resources.BudgetPolicy.IsClient110&&HasShop(100001968,100000784,100001968))
        {
            _placedDungeonRepairs.Add(100001968);
            _dungeonShops.Add((100001968,100000784));
        }

        // The event town is unlisted in this edition. Its main map's exit targets 131/2.
        // Only recognize an already established waiting-room position for this service.
        const string directory="cataclysm/town/chantri_blade/";
        const string waiting=directory+"chantri_blade_waitroom.map";
        if(!HasShop(100000804,95,317)
            || _resources.TryResolve("town",131) is {} indexed && !indexed.Equals("town/chantri_blade.twn",StringComparison.OrdinalIgnoreCase)
            || _resources.OptionalText("town/chantri_blade.twn") is not {} town
            || _resources.OptionalText("map/"+directory+"chantri_blade_main.map") is not {} main
            || _resources.OptionalText("map/"+waiting) is not {} map)return;
        var areas=CommerceResourceTexts.Blocks(town,"area").Select(area=>area.TrimStart().Split('\n')[0].Trim());
        var exits=CommerceResourceTexts.Block(main,"town movable area").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        _bladeWaitingRoomRepair=areas.Contains($"2 `{waiting}`",StringComparer.OrdinalIgnoreCase)
            && exits.Length%6==0 && exits.Chunk(6).Any(exit=>exit[4]=="131" && exit[5]=="2")
            && TownNpcPlacements.Read(map).Any(placement=>placement.Id==100000804);
    }
    public uint PlacedRepairMerchant(LocalDungeonRoom room)
    {
        Ready();
        return room.NpcTemplates.FirstOrDefault(_placedDungeonRepairs.Contains);
    }
    public void RequireDelilahRepair(LocalCharacter character,LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>RequireDungeonShop(character,definition,room,1000,1000);
    public void RequireSummonedDelilah(LocalDungeonDefinition dungeon,LocalDungeonRoom room)
    {
        Ready();
        if(!_dungeonShops.Contains((LocalDungeonMerchantSummons.Npc,LocalDungeonMerchantSummons.Shop))
            ||!LocalDungeonMerchantSummons.Dungeons.Contains(dungeon.Id)||string.IsNullOrWhiteSpace(dungeon.ResourceHash)
            ||!LocalDungeonNavigation.OrderedRooms(dungeon).Contains(room))
            throw new InvalidDataException("The current dungeon room lacks the prepared summoned Delilah vendor");
    }
    public void RequireRepair(LocalCharacter character,uint sourceContext)
    {
        Ready();
        // ItemShop clears the coupon/repair-item inventory source to -1.
        // Neither a positive inventory slot nor a truncated NPC ID authorizes it.
        if(sourceContext!=ushort.MaxValue)throw new InvalidDataException("Repair-item sources are unsupported");
        if(_bladeWaitingRoomRepair && character is {Town:131,Area:2})return;
        if(_resources.BudgetPolicy.IsClient110 && character.Town>=134)return;
        if(_townScenes is not null && _repairNpcs.Any(placed=>_townScenes.HasNpc(character,placed)
            && _merchantNpcs.Contains(placed) && _visibility!.Allows(character,placed)))return;
        throw new InvalidDataException("Default repair has no visible admitted merchant in the current area/story phase");
    }
    public LocalEquipmentRepairDefinition? FindRepair(uint template)
    {
        Ready();
        LocalEquipmentRepairDefinition? definition;
        lock(_preheatGate)
        {
            _repairItems.TryGetValue(template,out definition);
        }
        if(definition is null && _resources.BudgetPolicy.IsClient110)
        {
            PreheatItem(template);
            lock(_preheatGate)
            {
                _repairItems.TryGetValue(template,out definition);
            }
        }
        return definition;
    }
    private void EnsureRepairRatesPrepared()
    {
        lock(_repairPreparationGate)
        {
            if(!_repairRatePrepared)
            {
                var prices=new GiftResourceScript(_resources.Text("equipment/pricetable.tbl")).Fields;
                var quick=prices.Where(field=>field.Name=="quick repair cost rate").ToArray();
                if(quick.Length==1 && int.TryParse(quick[0].Value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int percent)&&percent>0)QuickRepairPercent=percent;
                var rates=prices.Where(field=>field.Name=="repair cost").ToArray();
                if(rates.Length==1 && float.TryParse(rates[0].Value.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float parsed))_repairRate=parsed;
                _repairRatePrepared=true;
            }
            if(!_craftedRepairPrepared)
            {
                bool UnitRates(string path)
                {
                    string? script=_resources.OptionalText(path);if(script is null)return false;
                    string field=CommerceResourceTexts.Block(script,"repair cost rate by upgrade level");
                    var values=field.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    bool validCount=_resources.BudgetPolicy.IsClient110?values.Length>=108:values.Length==108;
                    return validCount && values.All(value=>float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float number)&&number==1f);
                }
                _craftedRepair=UnitRates("etc/upgrade.etc")&&UnitRates("etc/amplifyupgrade.etc");_craftedRepairPrepared=true;
            }
        }
    }
    private LocalEquipmentRepairDefinition? ParseEquipmentRepair(uint id,string path,string text,ResourceItemFacts? facts=null)
    {
        try
        {
            var fields=(facts?.Script??new GiftResourceScript(text)).Fields;
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            string Unique(string name)
            {
                var found=fields.Where(field=>field.Name==name).ToArray();
                return found.Length==1?found[0].Value.Trim():"";
            }
            bool TryParseTopOrLinearInt(string name,out int value)
            {
                value=0;
                if(!isClient110)return int.TryParse(Unique(name),NumberStyles.None,CultureInfo.InvariantCulture,out value);
                bool inLinear=false;
                int? linearMax=null;
                int topCount=0;
                int topVal=0;
                foreach(var field in fields)
                {
                    if(field.Name=="level linear ability"){inLinear=true;continue;}
                    if(field.Name=="/level linear ability"){inLinear=false;continue;}
                    if(field.Name!=name)continue;
                    var tokens=field.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    if(!inLinear)
                    {
                        if(tokens.Length==1&&int.TryParse(tokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out int parsed))
                        {topCount++;topVal=parsed;}
                    }
                    else if(tokens.Length>=1&&int.TryParse(tokens[^1],NumberStyles.None,CultureInfo.InvariantCulture,out int parsedMax))
                    {
                        linearMax=parsedMax;
                    }
                }
                if(topCount==1){value=topVal;return true;}
                if(linearMax is {} maxVal){value=maxVal;return true;}
                return false;
            }
            string durabilityText=Unique("durability");
            if(!ushort.TryParse(durabilityText,NumberStyles.None,CultureInfo.InvariantCulture,out ushort durability))return null;
            if(!TryParseTopOrLinearInt("grade",out int grade))return null;
            if(!TryParseTopOrLinearInt("repair price",out int price))
            {
                if(!isClient110||durability==0)return null;
                // 110CN 部分活动/特殊装备（带 [durability]>0）缺省 [repair price]；按 [price] 或 0 兜底，防止拖死一键全修与自动修理。
                if(!TryParseTopOrLinearInt("price",out price))price=0;
            }
            EnsureRepairRatesPrepared();
            if(_repairRate is not {} preparedRate)return null;
            var history=isClient110 && text.Contains("[buff option]",StringComparison.Ordinal)
                ? _resources.PreviousSoloWeaponHashes(path) : default;
            var definition=new LocalEquipmentRepairDefinition(id,facts?.Hash??_resources.Hash(path),grade,price,durability,preparedRate)
            {
                SupportsCrafted=_craftedRepair,
                PreviousWeaponResourceHash=history.Original,FirstSoloWeaponResourceHash=history.FirstSolo
            };
            _=LocalEquipmentRepairRules.Cost(definition,0);
            return definition;
        }
        catch(InvalidDataException){return null;}
        catch(OverflowException){return null;}
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalCargoTransportGrade(byte Minimum,byte Maximum,uint Count);
public sealed record LocalCargoTransportDefinition(int StoneType,string ResourceHash,
    ImmutableArray<LocalCargoTransportGrade> Grades,ImmutableDictionary<byte,uint> RarityWeights,
    ImmutableHashSet<string> EquipmentTypes,ImmutableHashSet<uint> Included,ImmutableHashSet<uint> Excluded,
    ImmutableHashSet<uint> Forced,bool ExcludeGrowth,bool ExcludePeriod);
public sealed record LocalCargoTransportSource(LocalItemTemplate Template,int StoneType,
    ImmutableArray<byte> AllowedRarities,bool Village,bool Seria)
{
    public uint CooldownMilliseconds {get;init;}
    public uint? CooldownGroup {get;init;}
    public int DailyLimit {get;init;}=-1;
}
public sealed record LocalCargoTransportEquipment(uint TemplateId,string ResourceHash,string EquipmentType,
    byte Rarity,byte MinimumLevel,bool Growth,bool Period,bool Disabled);
public interface ILocalCargoTransportCatalog
{
    LocalCargoTransportSource? Source(uint id);
    LocalCargoTransportEquipment? Equipment(uint id);
    LocalCargoTransportDefinition? Definition(int type);
    LocalNpcCargoTransportQuote? QuoteNpc(uint id)=>null;
    LocalNpcCargoTransportQuote? QuoteNpc(uint id,sbyte adjustment)=>adjustment==0?QuoteNpc(id):null;
    void RequireNpc(LocalCharacter character)=>throw new InvalidDataException("NPC cargo transport is unavailable in this scene");
}
public sealed record LocalNpcCargoTransportCost(uint Template,uint Count,bool EpicPiece=false);
public sealed record LocalNpcCargoTransportQuote(uint TemplateId,string EquipmentHash,string ResourceHash,
    ImmutableArray<LocalNpcCargoTransportCost> Costs);
public sealed record LocalCargoTransportCommand(ushort Sequence,ushort StoneSlot,ushort EquipmentSlot,
    bool Creature=false,uint TargetCharacterSlot=0):SessionCommand
{
    public byte Mode {get;init;}
    public byte NativeMode=>Mode==0&&Creature?(byte)1:Mode;
}
public sealed record LocalCargoTransportUse(long Day,uint Count);
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalCargoTransportUse> CargoTransportUses {get;init;}=ImmutableDictionary<uint,LocalCargoTransportUse>.Empty;
}
public sealed record LocalCargoTransportPlan(LocalCargoTransportCommand Request,DateTimeOffset At,Guid Operation,
    ILocalCargoTransportCatalog Catalog,LocalCharacter Character,LocalAssetsSnapshot Assets,
    ushort DestinationSlot,uint Consumed,uint Remaining)
{
    public ILocalTownRoutes? Towns {get;init;}
    public LocalChannelTownScene? TownScene {get;init;}
    public LocalCharacter? Recipient {get;init;}
    public long MailId {get;init;}
}
public sealed class LocalCargoTransportException(byte error,string message):Exception(message)
{public byte Error {get;}=error;}

public static class LocalCargoTransportRules
{
    public static LocalCargoTransportPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCargoTransportCommand request,ILocalCargoTransportCatalog catalog,DateTimeOffset at,Guid operation,ILocalTownRoutes? towns=null,
        LocalChannelTownScene? townScene=null)
    {
        if(request.NativeMode==2)return LocalNpcCargoTransportRules.Plan(account,before,request,catalog,at,operation,towns);
        LocalAssetsRules.Validate(before,account);
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||operation==Guid.Empty||at.ToUnixTimeSeconds()<=0)
            throw Reject(7,"Cargo transport requires the current ready town owner");
        if(request.NativeMode!=0||request.Creature||request.TargetCharacterSlot!=0)
            throw Reject(7,"This equipment transfer does not authorize another character or a pet");
        var rows=LocalItemRules.All(before);
        var stone=rows.SingleOrDefault(row=>row.Location==0&&row.Slot==request.StoneSlot)
            ??throw Reject(22,"Cargo transport stone is absent");
        var source=catalog.Source(stone.Template.TemplateId)??throw Reject(7,"Cargo transport source is unavailable");
        var character=account.Selected!;
        if(townScene is {IsClient110Scene:true}?!(source.Village||source.Seria)
            :towns is null?!(source.Village&&source.Seria)
            :towns.IsRoom(character.Town,character.Area)?!source.Seria:!source.Village)
            throw Reject(7,"Cargo transport stone cannot be used in this resource-backed place");
        long now=at.ToUnixTimeMilliseconds();
        if(stone.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.SameBoxSourceTemplate(stone.Template,source.Template)
            ||!LocalItemRules.OrdinaryNew(stone)||stone.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(stone,before)
            ||LocalFixedExpirationPolicy.IsExpired(stone,at.ToUnixTimeSeconds())
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template) is {} deadline&&deadline<=at.ToUnixTimeSeconds()
            ||character.Level<source.Template.MinimumLevel||!LocalItemRules.PermitsJob(source.Template.UsableJobs,character.Job))
            throw Reject(7,"Cargo transport source identity, lifetime or qualification changed");
        var target=rows.SingleOrDefault(row=>row.Location==0&&row.Slot==request.EquipmentSlot)
            ??throw Reject(17,"Cargo transport equipment is absent");
        if(target.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||target.Count!=1
            ||!LocalItemQuickSlots.OpenInventory(target,before))throw Reject(7,"Cargo transport requires one opened ordinary equipment slot");
        if(target.Attributes.Locked)throw Reject(214,"Cargo transport equipment is locked");
        if(target.Attributes.Amalgamation is not null||target.Attributes.Selection is not null||target.Attributes.BanTransportStone||LocalFixedExpirationPolicy.IsExpired(target,at.ToUnixTimeSeconds()))
            throw Reject(7,"Cargo transport equipment is forbidden or expired");
        var equipment=catalog.Equipment(target.Template.TemplateId)??throw Reject(7,"Cargo transport equipment resource is unavailable");
        var definition=catalog.Definition(source.StoneType)??throw Reject(7,"Cargo transport stone type is unavailable");
        if(equipment.ResourceHash!=target.Template.ResourceHash||equipment.MinimumLevel!=target.Template.MinimumLevel
            ||equipment.Disabled||!source.AllowedRarities.IsDefaultOrEmpty
                &&(equipment.Rarity>=source.AllowedRarities.Length||source.AllowedRarities[equipment.Rarity]==0))
            throw Reject(7,"Cargo transport equipment no longer matches the source resource");
        bool forced=definition.Forced.Contains(target.Template.TemplateId);
        if(!forced&&(!definition.EquipmentTypes.Contains(equipment.EquipmentType)
            ||definition.Included.Count!=0&&!definition.Included.Contains(target.Template.TemplateId)
            ||definition.Excluded.Contains(target.Template.TemplateId)
            ||definition.ExcludeGrowth&&equipment.Growth||definition.ExcludePeriod&&(equipment.Period||target.Attributes.ExpiresAt is not null)))
            throw Reject(7,"Cargo transport stone does not allow this equipment");
        var grade=definition.Grades.SingleOrDefault(row=>equipment.MinimumLevel>=row.Minimum&&equipment.MinimumLevel<=row.Maximum)
            ??throw Reject(7,"Cargo transport stone does not allow this equipment level");
        if(!definition.RarityWeights.TryGetValue(equipment.Rarity,out uint weight)||weight==0||grade.Count==0)
            throw Reject(7,"Cargo transport stone does not allow this rarity");
        uint consumed=checked(grade.Count*weight);
        if(consumed>stone.Count)throw Reject(22,"Cargo transport stone quantity is insufficient");
        if(stone.Count-consumed>ushort.MaxValue)throw Reject(7,"Cargo transport remaining stone quantity is unrepresentable");
        if(before.AccountCargoCapacity==0)throw Reject(4,"Account cargo is not open");
        int destination=Enumerable.Range(0,before.AccountCargoCapacity)
            .FirstOrDefault(slot=>rows.All(row=>row.Location!=12||row.Slot!=slot),-1);
        if(destination<0)throw Reject(4,"Account cargo is full");
        var cooldowns=character.Gameplay.PotionCooldowns;
        string key=source.CooldownGroup is {} group?$"group:{group}":$"item:{stone.Template.TemplateId}";
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.GetValueOrDefault(key)>now)
            throw Reject(7,"Cargo transport stone cooldown has not elapsed");
        if(source.CooldownMilliseconds>int.MaxValue)throw Reject(7,"Cargo transport stone cooldown is invalid");
        if(source.CooldownMilliseconds>0)
        {
            cooldowns=cooldowns.Where(pair=>pair.Value>now).ToImmutableDictionary();
            if(cooldowns.Count>=4096)throw Reject(7,"Item cooldown capacity is full");
            character=character with {Gameplay=character.Gameplay with
                {PotionCooldowns=cooldowns.SetItem(key,checked(now+source.CooldownMilliseconds))}};
        }
        if(source.DailyLimit>=0)
        {
            long day=LocalProgressionRules.DayKey(at);
            var uses=character.Gameplay.CargoTransportUses;
            if(uses is null||uses.Count>4096||uses.Any(pair=>pair.Value.Day<0))throw Reject(7,"Cargo transport use history is invalid");
            var prior=uses.GetValueOrDefault(stone.Template.TemplateId);
            uint used=prior is null||day>prior.Day?0:prior.Count;
            if(used>=source.DailyLimit)throw Reject(7,"Cargo transport daily uses are exhausted");
            if(uses.Count>=4096&&!uses.ContainsKey(stone.Template.TemplateId))throw Reject(7,"Cargo transport use history is full");
            character=character with {Gameplay=character.Gameplay with {CargoTransportUses=uses.SetItem(stone.Template.TemplateId,
                new(Math.Max(day,prior?.Day??0),checked(used+1)))}};
        }
        var receipt=new LocalRewardReceipt("cargo-transport:"+operation.ToString("N"),
            JsonSerializer.Serialize(new{request,Source=Stamp(stone),Target=Stamp(target),source.StoneType,definition.ResourceHash}),
            JsonSerializer.Serialize(new{Destination=destination,Consumed=consumed}));
        var next=LocalAssetMutations.PlanChange(account,before,[new(stone.InstanceId,consumed,stone)],[],new(),receipt,character);
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==target.InstanceId
            ?row with {Location=12,Slot=checked((ushort)destination)}:row));
        LocalAssetsRules.Validate(next,account);
        return new(request,at,operation,catalog,character,next,checked((ushort)destination),consumed,stone.Count-consumed){Towns=towns,TownScene=townScene};
    }
    public static void RequireUsageUnchanged(LocalGameplayProfile before,LocalGameplayProfile next)
    {
        if(before.CargoTransportUses is null||next.CargoTransportUses is null
            ||before.CargoTransportUses.Count!=next.CargoTransportUses.Count
            ||before.CargoTransportUses.Any(pair=>next.CargoTransportUses.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("Cargo transport use history requires its exact source proof");
    }
    public static LocalCharacter RestoreUsage(LocalCharacter before,LocalCharacter next)
        =>next with {Gameplay=next.Gameplay with {CargoTransportUses=before.Gameplay.CargoTransportUses}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCargoTransportPlan plan)
    {
        if(plan.Request.NativeMode==2){LocalNpcCargoTransportRules.ValidatePlan(account,before,plan);return;}
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.At,plan.Operation,plan.Towns,plan.TownScene);
        if(expected.DestinationSlot!=plan.DestinationSlot||expected.Consumed!=plan.Consumed||expected.Remaining!=plan.Remaining
            ||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Cargo transport plan differs from its complete frozen transfer");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreUsage(account.Selected!,plan.Character),plan.Assets,townScene:plan.TownScene);
    }
    public static object Stamp(LocalItemAsset asset)=>new{asset.InstanceId,asset.Count,asset.Location,asset.Slot,
        asset.Template.TemplateId,asset.Template.ResourceHash,
        Core=Convert.ToHexString(SHA256.HashData(asset.Raw119.AsSpan())),
        Detail=Convert.ToHexString(SHA256.HashData(asset.Detail.AsSpan())),
        Attributes=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(asset.Attributes)))};
    private static LocalCargoTransportException Reject(byte error,string reason)=>new(error,reason);
}

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareCargoTransportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCargoTransportPlan plan,CancellationToken token)=>throw new NotSupportedException("Cargo transport requires its atomic storage proof");
}

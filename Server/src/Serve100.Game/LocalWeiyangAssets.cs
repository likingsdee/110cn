using System.Text.Json.Serialization;

namespace Serve100.Game;

// Scalar creation facts retain value equality after a durable JSON round trip.
// The source hash remains LocalItemTemplate.ResourceHash; option pools are not
// copied into every saved item and are never re-applied to existing instances.
public sealed record LocalWeiyangItemMetadata(int NativeSubType,byte Rarity,string AttachType,
    byte Floor=0,uint DungeonId=0,bool AccountAfterFirstTrade=false,byte MountingMask=1);

public sealed partial record LocalItemTemplate
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangItemMetadata? Weiyang {get;init;}
}

public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangOddState? WeiyangOdd {get;init;}
}

public interface ILocalWeiyangAssetCatalog
{
    // Prepared immutable creation permissions. Get performs no I/O or parsing.
    LocalItemTemplate? Get(uint templateId);
}

public static class LocalWeiyangAssetRules
{
    /// <summary>Complete native creation shape shared by drops, compound and authorized custom mail.</summary>
    public static LocalAssetGrant OddGrant(LocalItemTemplate template,LocalWeiyangOddState state,string tradeState)
    {
        if(template.Kind!=LocalItemKind.WeiyangOdd||!ValidTemplate(template)||state is null
            ||(template.Weiyang!.AttachType=="[trade]"?tradeState!="trade":tradeState is not ("seal" or "unseal")))
            throw new InvalidDataException("Odd creation template or trade state is invalid");
        byte binding=tradeState=="seal"?(byte)1:(byte)0;
        var attributes=new LocalItemAttributes(1,0,Binding:binding){WeiyangOdd=state};
        var raw=System.Collections.Immutable.ImmutableArray.Create(new byte[119]).SetItem(13,binding);
        var row=new LocalItemAsset(Guid.Empty,template,1,OddInventory,FirstBagSlot(template),attributes,raw,[]);
        if(!SupportedNew(row))throw new InvalidDataException("Odd creation requires its complete native state");
        return new(template,1,attributes,raw,[]);
    }
    public const byte OddInventory=47,CompassInventory=48;
    public const ushort RealBagFirst=0,RealBagLast=99,VirtualBagFirst=100,VirtualBagLast=199,
        RealWear=200,VirtualWearFirst=201,VirtualWearLast=208,OddSlotCount=209;
    // Explicit local-server compass capacity, separate from the scrollable UI viewport.
    public const ushort CompassCapacity=100;
    public static ushort FirstBagSlot(LocalItemTemplate t)=>t.Kind==LocalItemKind.WeiyangOdd&&t.Weiyang?.NativeSubType==1?VirtualBagFirst:RealBagFirst;
    public static ushort LastBagSlot(LocalItemTemplate t)=>t.Kind==LocalItemKind.WeiyangOdd&&t.Weiyang?.NativeSubType==1?VirtualBagLast:RealBagLast;
    public static bool IsWeiyang(LocalItemTemplate template)=>template.Kind is LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass;
    public static bool ValidTemplate(LocalItemTemplate t)
    {
        if(t.Weiyang is not {} fact||!IsWeiyang(t)||t.TemplateId is 0 or uint.MaxValue
            ||t.FirstBagSlot!=FirstBagSlot(t)||t.LastBagSlot!=LastBagSlot(t)||t.WornSlot!=ushort.MaxValue
            ||t.StackLimit!=1||t.MaximumDurability!=0||t.MinimumLevel!=1||t.UsableJobs!=ushort.MaxValue
            ||t.ResourceHash is not {Length:64}||!t.ResourceHash.All(Uri.IsHexDigit)
            ||t.WornSlotIsNative||t.CashPackage||t.CashPackageReward||t.PvfGiftItem||t.AccountAfterFirstTrade
            ||t.MonsterCard||t.InitialSealed||t.ResourceExpiration is not null||t.FateCollection
            ||t.AccountCommonInventory||t.PetConsumable||t.CharmEnergy||t.GuardianGem
            ||!t.WeaponQualification.Equals(LocalWeaponQualification.None)||t.MythologyHash is not null
            ||t.MythologyOptions!=0||t.RelativeLifetimeSeconds!=0||t.DailyDeletion||t.WeeklyDeletionDay is not null
            ||t.FatigueTimeMonthlyDeletion)return false;
        return t.Kind==LocalItemKind.WeiyangOdd
            ?fact.NativeSubType is 0 or 1&&fact.Rarity is 2 or 3 or 4 or 6&&fact.AttachType is "[sealing]" or "[trade]"
                &&fact.Floor==0&&fact.DungeonId==0&&!fact.AccountAfterFirstTrade
                &&(fact.NativeSubType==0?fact.MountingMask==1:fact.MountingMask is >=2 and <=14&&(fact.MountingMask&1)==0)
            :fact.NativeSubType>=0&&fact.Rarity is 2 or 3 or 6&&fact.AttachType is "" or "[account]"
                &&fact.Floor is >=1 and <=18&&fact.DungeonId is >0 and <uint.MaxValue;
    }
    public static byte Inventory(LocalItemTemplate t)=>t.Kind switch
    {LocalItemKind.WeiyangOdd=>OddInventory,LocalItemKind.WeiyangCompass=>CompassInventory,
        _=>throw new InvalidDataException("Item has no Weiyang inventory")};
    public static bool Position(LocalItemAsset row)=>IsWeiyang(row.Template)&&row.Location==Inventory(row.Template)&&row.Count==1
        &&(row.Template.Kind==LocalItemKind.WeiyangCompass?row.Slot<CompassCapacity
            :row.Template.Weiyang?.NativeSubType==0?row.Slot<=RealBagLast||row.Slot==RealWear
            :row.Template.Weiyang?.NativeSubType==1&&(row.Slot is >=VirtualBagFirst and <=VirtualBagLast
                ||row.Slot is >=VirtualWearFirst and <=VirtualWearLast&&FitsWear(row,row.Slot)));
    public static bool Worn(LocalItemAsset row)=>row.Template.Kind==LocalItemKind.WeiyangOdd&&row.Location==OddInventory
        &&row.Slot is >=RealWear and <=VirtualWearLast;
    public static bool FitsWear(LocalItemAsset row,ushort slot)
    {
        if(row.Template.Kind!=LocalItemKind.WeiyangOdd||row.Template.Weiyang is not {} fact)return false;
        if(slot==RealWear)return fact.NativeSubType==0;
        int color=slot is >=201 and <=203?1:slot is >=204 and <=206?2:slot is >=207 and <=208?3:-1;
        return fact.NativeSubType==1&&color>=1&&(fact.MountingMask&(1<<color))!=0;
    }

    public static void ValidateState(LocalItemAsset row)
    {
        if(!IsWeiyang(row.Template))
        {
            if(row.Template.Weiyang is not null||row.Attributes.WeiyangOdd is not null||row.Attributes.WeiyangCompass is not null)
                throw new InvalidDataException("Ordinary asset carries Weiyang fields");
            return;
        }
        if(!ValidTemplate(row.Template))throw new InvalidDataException("Weiyang creation facts are invalid");
        if(row.Template.Kind==LocalItemKind.WeiyangCompass)
        {
            if(row.Attributes.WeiyangOdd is not null||row.Attributes.WeiyangCompass is null)
                throw new InvalidDataException("Compass requires its complete native state and cannot carry odd attributes");
            return;
        }
        if(row.Attributes.WeiyangCompass is not null)throw new InvalidDataException("Odd cannot carry compass state");
        var options=row.Attributes.WeiyangOdd?.EnumerateOptions().ToArray();
        if(options is null||options.Length is <1 or >4)
            throw new InvalidDataException("Odd instance requires its complete option state");
        var fact=row.Template.Weiyang!;bool real=fact.NativeSubType==0;
        foreach(var option in options)
            if(!LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId,out _)||option.Value==0
                ||(real?option.Value is <-128 or >127||option.MountingId!=0
                    :option.Value is <1 or >255||option.MountingId is <1 or >3)
                ||(fact.MountingMask&(1<<option.MountingId))==0)
                throw new InvalidDataException("Odd option type value or mounting is invalid");
        if(Worn(row)&&!FitsWear(row,row.Slot))throw new InvalidDataException("Odd item does not match its worn color slot");
    }
    public static bool SupportedNew(LocalItemAsset row)
    {
        if(!IsWeiyang(row.Template)||!ValidTemplate(row.Template)||!Position(row)||row.Raw119.IsDefault||row.Raw119.Length!=119
            ||row.Detail.IsDefault||!row.Detail.IsEmpty||row.Count!=1||row.Attributes.QualitySeed!=(row.Template.Kind==LocalItemKind.WeiyangCompass?0u:1u)||row.Attributes.Durability!=0
            ||row.Attributes.Reinforcement!=0||row.Attributes.Forge!=0||row.Attributes.AmplificationType!=0
            ||row.Attributes.AmplificationValue!=0||row.Attributes.Enchantment!=0||row.Attributes.EnchantUpgradeCount!=0
            ||row.Attributes.ExpiresAt is not null||row.Attributes.Locked||row.Attributes.InitialAmplification
            ||row.Attributes.MagicSeal is not null||row.Attributes.Mythology is not null||row.Attributes.EpicExchangeInstance
            ||row.Attributes.DisjointRestricted||row.Attributes.BanTransportStone||row.Attributes.Binding>1
            ||row.Attributes.WeiyangCompass is {} compass&&(compass.Native8!=0||compass.Native12!=0||row.InstanceId==Guid.Empty&&compass.Native10!=0)
            ||row.Raw119[13]!=row.Attributes.Binding
            ||row.Raw119.Where((b,index)=>index is not (>=0 and <=9) and not 13
                &&!(index==LocalInventorySortRules.Client110BagSortLockOffset&&row.InstanceId!=Guid.Empty&&b<=1)).Any(b=>b!=0))return false;
        try{ValidateState(row);return true;}catch(InvalidDataException){return false;}
    }
    public static void RequireUnchanged(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        var old=LocalItemRules.All(before).Where(r=>IsWeiyang(r.Template)).ToArray();
        var rows=LocalItemRules.All(next).Where(r=>IsWeiyang(r.Template)).ToArray();
        if(old.Length!=rows.Length||old.Any(r=>!rows.Any(other=>LocalItemRules.Same(r,other))))
            throw new InvalidDataException("Weiyang assets require their dedicated complete transaction proof");
    }
    public static LocalAssetsSnapshot Restore(LocalAssetsSnapshot before,LocalAssetsSnapshot next)=>LocalItemRules.WithItems(next,
        LocalItemRules.All(next).Where(r=>!IsWeiyang(r.Template)).Concat(LocalItemRules.All(before).Where(r=>IsWeiyang(r.Template))))
        with {LastMove=next.LastMove};
}

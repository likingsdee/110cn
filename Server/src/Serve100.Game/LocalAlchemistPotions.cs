using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalAlchemistPotionKind
{
    HpMaximum,MpMaximum,Strength,Intelligence,AttackBonusPercent,SkillCooldownPercent,SuperArmor,FateCoin,DivineProtection,SacredBlessing
}

// The native use callback owns these temporary effects. Keep the resource facts
// for consumer qualification without changing saved character base attributes.
public sealed record LocalAlchemistPotionEffect(LocalAlchemistPotionKind Kind,int RawAmount,uint DurationMilliseconds,
    byte AppendageGroup,byte EffectMaintenance);

public readonly record struct LocalAlchemistPotionContract(byte MinimumLevel,uint CooldownMilliseconds,uint? CooldownGroup,
    LocalAlchemistPotionEffect Effect,bool HasFixedStatMetadata=false);

public static class LocalAlchemistPotionRules
{
    public const uint DivineProtectionCooldownGroup=88,SacredBlessingCooldownGroup=354;

    public static bool IsItem(uint item)=>Contract(item) is not null;

    public static LocalAlchemistPotionContract? Contract(uint item)=>item switch
    {
        // Native factory 039E48A8..039E4FAF and the 039E79F4 jump table
        // construct timed effect63 instances for these exact elixirs.
        2600000=>Attribute(36,LocalAlchemistPotionKind.HpMaximum,400,1),
        2600001=>Attribute(36,LocalAlchemistPotionKind.MpMaximum,300,2),
        2600002=>Attribute(36,LocalAlchemistPotionKind.Strength,50,3),
        2600003=>Attribute(36,LocalAlchemistPotionKind.Intelligence,50,4),
        2600004=>Attribute(46,LocalAlchemistPotionKind.HpMaximum,800,1),
        2600005=>Attribute(46,LocalAlchemistPotionKind.MpMaximum,600,2),
        2600006=>Attribute(46,LocalAlchemistPotionKind.Strength,75,3),
        2600007=>Attribute(46,LocalAlchemistPotionKind.Intelligence,75,4),
        2600012=>Attribute(55,LocalAlchemistPotionKind.HpMaximum,1200,1),
        2600013=>Attribute(55,LocalAlchemistPotionKind.MpMaximum,900,2),
        2600015=>Attribute(55,LocalAlchemistPotionKind.Strength,100,3),
        2600016=>Attribute(55,LocalAlchemistPotionKind.Intelligence,100,4),
        2600251=>Attribute(60,LocalAlchemistPotionKind.HpMaximum,1450,1),
        2600252=>Attribute(60,LocalAlchemistPotionKind.MpMaximum,1160,2),
        2600255=>Attribute(60,LocalAlchemistPotionKind.Strength,125,3),
        2600256=>Attribute(60,LocalAlchemistPotionKind.Intelligence,125,4),
        2600551=>Attribute(70,LocalAlchemistPotionKind.HpMaximum,1700,1),
        2600552=>Attribute(70,LocalAlchemistPotionKind.MpMaximum,1350,2),
        2600555=>Attribute(70,LocalAlchemistPotionKind.Strength,150,3,hasFixedStatMetadata:true),
        2600556=>Attribute(70,LocalAlchemistPotionKind.Intelligence,150,4,hasFixedStatMetadata:true),
        2600557=>Attribute(80,LocalAlchemistPotionKind.HpMaximum,1850,1),
        2600558=>Attribute(80,LocalAlchemistPotionKind.MpMaximum,1465,2),
        2600561=>Attribute(80,LocalAlchemistPotionKind.Strength,175,3,hasFixedStatMetadata:true),
        2600562=>Attribute(80,LocalAlchemistPotionKind.Intelligence,175,4,hasFixedStatMetadata:true),
        2600655=>new(3,20000,14,new(LocalAlchemistPotionKind.AttackBonusPercent,10,20000,6,0)),
        2600656=>new(1,60000,14,new(LocalAlchemistPotionKind.AttackBonusPercent,12,60000,6,0)),
        // 039E70D0 registers effect63 index 0x6A as signed percent -20.
        2600021=>new(1,600000,13,new(LocalAlchemistPotionKind.SkillCooldownPercent,-20,600000,0,0)),
        2600022=>new(1,60000,15,new(LocalAlchemistPotionKind.SuperArmor,5,30000,0,0)),
        2600011=>new(1,10000,null,new(LocalAlchemistPotionKind.FateCoin,50,0,0,0)),
        2600027=>new(1,600000,DivineProtectionCooldownGroup,new(LocalAlchemistPotionKind.DivineProtection,0,3000,0,0)),
        2600020=>new(1,1200000,SacredBlessingCooldownGroup,new(LocalAlchemistPotionKind.SacredBlessing,3,1200000,0,0)),
        _=>null
    };

    private static LocalAlchemistPotionContract Attribute(byte minimum,LocalAlchemistPotionKind kind,int amount,byte group,bool hasFixedStatMetadata=false)
        =>new(minimum,10000,null,new(kind,amount,1800000,group,0b0111),hasFixedStatMetadata);

    public static bool KeepsCooldownOnRevival(string key)
        =>key is "group:88" or "group:354";

    // Blessing has a native one-third revival notification and a once-spent server
    // permission. A source used in town can enter the first matching ordinary run.
    public static LocalCharacter ActivateBlessing(LocalAccountSnapshot account,LocalCharacter character,
        LocalDungeonState? run,long now,uint duration,LocalChannelTownScene? townScene=null)
    {
        bool activeDungeon=run is {Phase:not LocalDungeonPhase.Idle};
        if(now<=0||duration!=1200000||!LocalEntryRules.Owns(account,account.OwnerGuid)
            ||account.Selected?.Id!=character.Id
            ||(activeDungeon?!BlessingDungeon(account,run!):!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)))
            throw new InvalidDataException("Sacred Blessing requires a ready town or qualifying ordinary dungeon");
        var active=new LocalAlchemistBlessing(account.OwnerGuid,account.Epoch,run?.RunId??Guid.Empty,checked(now+duration));
        return character with {Gameplay=character.Gameplay with {AlchemistBlessing=active}};
    }

    public static bool TryBlessedRevival(LocalAccountSnapshot account,LocalDungeonState run,long now,
        out LocalProgressionState progression)
    {
        var character=account.Selected!;
        progression=character.Gameplay.Progression;
        if(character.Gameplay.AlchemistBlessing is not {} blessing||blessing.Owner!=account.OwnerGuid
            ||blessing.Epoch!=account.Epoch||now<=0||blessing.ExpiresAt<=now
            ||blessing.Run!=Guid.Empty&&blessing.Run!=run.RunId||!BlessingDungeon(account,run))return false;
        long hp=character.Stats.Get("hp_max"),mp=character.Stats.Get("mp_max");
        if(hp is <3 or >uint.MaxValue||mp is <0 or >int.MaxValue)
            throw new InvalidDataException("Sacred Blessing revival maxima are outside the native range");
        progression=progression with {Hp=(uint)(hp/3),Mp=(uint)(mp/3)};
        return true;
    }

    private static bool BlessingDungeon(LocalAccountSnapshot account,LocalDungeonState run)
        =>(account.Phase==LocalEntryPhase.TownReady||run.Client110SpecialLobbyEntry)&&LocalRevivalRules.Active(account,run)&&!run.DungeonCleared&&run.SharedPartyGeneration==Guid.Empty
            &&run.GuildParty is null&&run.PartyMemberCount==1&&!LocalRaidDungeonExecutor.IsRaidGate(run.Gate)
            &&run.Definition is {Abaddon:false,Tournament:null}
            &&!LocalRubyCurse.Supported(run.Definition.Id)
            &&run.EvildomWarProof is null&&run.EvildomChallengeProof is null
            &&run.ExileEntry is null&&run.BlackPurgatoryEntry is null;

    public static void Validate(LocalPotionDefinition definition)
    {
        var contract=Contract(definition.TemplateId);
        if(contract is null&&definition.AlchemistEffect is null)return;
        if(contract is not {} expected||expected.Effect!=definition.AlchemistEffect
            ||expected.MinimumLevel!=definition.MinimumLevel||definition.MaximumLevel!=byte.MaxValue||definition.UsableJobs!=ushort.MaxValue
            ||expected.CooldownMilliseconds!=definition.CooldownMilliseconds||expected.CooldownGroup!=definition.CooldownGroup
            ||definition.AcquisitionTemplate is not {} source||source.TemplateId!=definition.TemplateId||source.ResourceHash!=definition.ResourceHash
            ||source.MinimumLevel!=expected.MinimumLevel||source.UsableJobs!=ushort.MaxValue||source.Kind!=LocalItemKind.Stackable
            ||source.FirstBagSlot!=65||source.LastBagSlot!=120||source.InitialSealed||source.TradePolicy is not null
            ||source.ResourceExpiration is not null||source.RelativeLifetimeSeconds!=0||source.DailyDeletion
            ||source.WeeklyDeletionDay is not null||source.FatigueTimeMonthlyDeletion
            ||definition.Hp is not null||definition.Mp is not null||definition.NativeApcSummon is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStats is not null||definition.NativeSelfStatChanges is not null||definition.WeeklyDeletionDay is not null
            ||definition.WatcherGaugeAward!=0||definition.PrionEntries!=0||definition.WisdomEntries!=0
            ||definition.Dungeons is null||!definition.Dungeons.IsEmpty)
            throw new InvalidDataException("Alchemist potion differs from its complete native effect and resource qualification");
    }
}


public sealed record LocalAlchemistBlessing(Guid Owner,long Epoch,Guid Run,long ExpiresAt);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAlchemistBlessing? AlchemistBlessing {get;init;}
}

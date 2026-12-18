using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalAwakeningMaterialDropCatalog
{
    string Hash {get;}
    ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster);
    ImmutableArray<LocalDungeonDropReward> RollOculus(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>throw new InvalidDataException("Material catalog has no prepared Oculus sources");
}

public sealed record LocalAwakeningMaterialDropProof(string Policy,string OrdinaryHash,string MaterialHash,int FirstDrop,int Count)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectionHash {get;init;}
}

public static class LocalAwakeningMaterialDropRules
{
    public const string Policy="AwakeningSeals/v4;user-authorized-A21-port;complete-world-sources";
    private const string PreviousPolicy="AwakeningSeals/v3;user-authorized-A21-port;independent-plus-world";
    // Retain the v1 receipt qualification for already committed ground items.
    // This mapping does not establish which level the native world table uses.
    public static uint ItemForLevel(byte level)=>level is >=31 and <=40?3051U:level is >=41 and <=100?3052U:0;
    public static bool Eligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.Definition is {DisableDrops:false,Tournament:null}&&monster is {AiScriptIndex:null,Dummy:false,BlocksRoom:true,HellPhase:not 8}
            &&monster.Type<=3
            &&(!Client110AdvancedClearCards.IsBossOnlyDropDungeon(run.Definition.Id)||monster.Type==3);
    public static bool LegacyEligible(LocalDungeonState run,LocalDungeonMonster monster)=>Eligible(run,monster)&&ItemForLevel(monster.Level)!=0;
    public static bool IsMaterialTemplate(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Stackable}
            &&LocalItemRules.ValidTemplate(template)
            &&!template.CashPackage&&!template.CashPackageReward
            &&!template.FateCollection&&!template.AccountCommonInventory&&!template.AccountAfterFirstTrade&&!template.PetConsumable
            &&!LocalDungeonDropRules.HasLifetime(template)
            &&template.FirstBagSlot>=65&&template.LastBagSlot<=360;
    private static bool PreviousMaterialTemplate(LocalItemTemplate template)
        =>template is {Kind:LocalItemKind.Stackable}&&LocalItemRules.ValidTemplate(template)
            &&!template.CashPackage&&!template.CashPackageReward&&!template.PvfGiftItem
            &&!template.FateCollection&&!template.AccountCommonInventory&&template.ResourceExpiration is null
            &&template.FirstBagSlot>=65&&template.LastBagSlot<=344;
    public static void ValidateSelection(ImmutableArray<LocalDungeonDropReward> rewards)=>ValidateSelection(rewards,false);
    private static void ValidateSelection(ImmutableArray<LocalDungeonDropReward> rewards,bool previous)
    {
        if(rewards.IsDefault||rewards.Length>3||rewards.Any(reward=>!(previous?PreviousWorldReward(reward):IsWorldMaterialReward(reward)))
            ||rewards.GroupBy(reward=>reward.Template!.TemplateId).Any(group=>group.Count()>2))
            throw new InvalidDataException("A21 world-material selection exceeds its independent and world reward bounds");
    }
    public static void ValidateCommitted(LocalDungeonState run,LocalDungeonMonster monster,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(result.MaterialPolicy is not {} proof)
        {
            // Preserve the historical null grammar and its narrower v1 source
            // qualification; old receipts cannot acquire the new level policy.
            if(!run.Definition!.UsesOrdinaryRewards&&(result.Drops.Any(drop=>!IsSealReward(drop.Reward)
                    ||drop.Reward.Template!.TemplateId!=ItemForLevel(monster.Level))
                ||result.DropRuleHash.Length!=0&&(input.Source!=LocalDungeonCombatRules.Source||input.Version!=LocalDungeonCombatRules.Version
                    ||!LegacyEligible(run,monster))))
                throw new InvalidDataException("Restricted dungeon death contains an unqualified historical material reward");
            return;
        }
        bool previous=proof.Policy==PreviousPolicy;
        if(proof.Policy!=Policy&&!previous||!Eligible(run,monster)||input.Source!=LocalDungeonCombatRules.Source
            ||input.Version!=LocalDungeonCombatRules.Version||input.ScriptTerminal is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||proof.FirstDrop<0||proof.Count<0||proof.Count>3||proof.FirstDrop>result.Drops.Length
            ||proof.Count!=result.Drops.Length-proof.FirstDrop||proof.MaterialHash is not {Length:64}
            ||proof.OrdinaryHash is null||!proof.MaterialHash.All(Uri.IsHexDigit)
            // Match death planning's monster-drop qualification. Quest mazes
            // can keep native monster drops while disabling clear/card rewards.
            ||!run.Definition!.AllowsOrdinaryMonsterDrops&&(proof.FirstDrop!=0||proof.OrdinaryHash.Length!=0)
            ||proof.FirstDrop>0&&proof.OrdinaryHash.Length==0
            // The same intact item can legitimately be selected by the
            // ordinary and world channels. Its type does not identify origin;
            // the frozen segment and both source hashes do. Preserve the old
            // exclusion only when validating a historical v3 receipt.
            ||previous&&result.Drops.Take(proof.FirstDrop).Any(drop=>PreviousWorldReward(drop.Reward))
            ||CombineHash(proof.OrdinaryHash,proof.MaterialHash)!=result.DropRuleHash)
            throw new InvalidDataException("Committed A21 material policy differs from its frozen source and reward segment");
        var selected=result.Drops.Skip(proof.FirstDrop).Select(drop=>drop.Reward).ToImmutableArray();
        ValidateSelection(selected,previous);
        if(previous?proof.SelectionHash is not null:proof.SelectionHash is not {Length:64}
            ||SelectionHash(proof,selected)!=proof.SelectionHash)
            throw new InvalidDataException("World material selection differs from its frozen segment proof");
    }
    public static LocalAwakeningMaterialDropProof CreateProof(string ordinary,string material,int first,
        ImmutableArray<LocalDungeonDropReward> rewards)
    {
        ValidateSelection(rewards);
        if(first<0||material.Length!=64||!material.All(Uri.IsHexDigit)
            ||ordinary.Length!=0&&(ordinary.Length!=64||!ordinary.All(Uri.IsHexDigit)))
            throw new InvalidDataException("World material proof lacks its frozen source identity");
        var proof=new LocalAwakeningMaterialDropProof(Policy,ordinary,material,first,rewards.Length);
        return proof with {SelectionHash=SelectionHash(proof,rewards)};
    }
    private static string SelectionHash(LocalAwakeningMaterialDropProof proof,ImmutableArray<LocalDungeonDropReward> rewards)
    {
        string text="world-material-selection/v1\n"+proof.Policy+"\n"+proof.OrdinaryHash+"\n"+proof.MaterialHash+"\n"
            +proof.FirstDrop.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"
            +proof.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\n"+JsonSerializer.Serialize(rewards);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static bool IsSealReward(LocalDungeonDropReward reward)
        =>reward is not null&&reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0&&reward.StackCount==0
            &&reward.Template is {TemplateId:3051 or 3052,Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,
                MinimumLevel:1,UsableJobs:ushort.MaxValue,CashPackage:false,CashPackageReward:false,ResourceExpiration:null} template
            &&LocalItemRules.ValidTemplate(template);
    public static bool IsWorldMaterialReward(LocalDungeonDropReward reward)
        =>reward is not null&&reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0&&reward.Mythology is null
            &&reward.Artifact is null&&reward.ExpiresAt is null
            &&reward.Template is {} template&&IsMaterialTemplate(template)
            &&reward.StackCount==(template.PvfGiftItem?1u:0u)&&reward.PvfDungeonReward==template.PvfGiftItem;
    private static bool PreviousWorldReward(LocalDungeonDropReward reward)
        =>reward is not null&&reward.Gold==0&&reward.QualitySeed==0&&reward.Durability==0&&reward.StackCount==0
            &&reward.Template is {} template&&PreviousMaterialTemplate(template);
    public static string CombineHash(string ordinary,string material)
    {
        foreach(string hash in new[]{ordinary,material})
            if(hash.Length!=0&&(hash.Length!=64||!hash.All(Uri.IsHexDigit)))throw new InvalidDataException("Drop rule hash is malformed");
        if(material.Length==0)return ordinary;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("local100-combined-drop/v1\n"+ordinary+"\n"+material)));
    }
}

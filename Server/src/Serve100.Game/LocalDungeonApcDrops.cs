using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonApcDropCatalog
{
    bool SupportsApcIndependent(LocalDungeonState run,LocalDungeonMonster monster);
}
public sealed record LocalDungeonApcDropProof(string Policy,string SourceHash);
public static class LocalDungeonApcDropRules
{
    public const string Policy="PVFApcIndependent/hostile-generated-solo;owner1;no-ordinary-random-channels/v1";
    public static bool Eligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.PartyMemberCount==1&&run.Definition is {AllowsOrdinaryMonsterDrops:true,TowerOfGrief:false,Tournament:null}
            &&monster is {AiScriptIndex:<64,BlocksRoom:true,Dummy:false,HellPhase:0,Type:0 or 3};
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool Intact(LocalDungeonDropReward? reward)=>reward is not null&&reward.Gold==0&&reward.Artifact is null&&reward.Mythology is null
        &&reward.Reinforcement==0&&reward.AmplificationType==0&&reward.AmplificationValue==0
        &&reward.Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable};
    public static LocalDungeonApcDropProof Create(LocalDungeonState run,LocalDungeonMonster monster,string hash,
        ImmutableArray<LocalDungeonDropReward> rewards)
    {
        if(!Eligible(run,monster)||!Hash(hash)||rewards.IsDefault||rewards.Any(row=>!Intact(row)))
            throw new InvalidDataException("APC independent rewards lack their prepared intact source");
        return new(Policy,hash);
    }
    public static void ValidateShape(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(result.ApcIndependentPolicy is not {} proof)return;
        if(proof.Policy!=Policy||!Hash(proof.SourceHash)||proof.SourceHash!=result.DropRuleHash
            ||input.AiScriptIndex is not <64||input.Dummy||!input.BlocksRoom||input.Type is not (0 or 3)
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||input.ScriptTerminal is not null
            ||input.CleanupBossActor!=0||input.Version==LocalDungeonCombatRules.UnattributedVersion
            ||result.Luck is not null||result.MaterialPolicy is not null||result.OculusBossPolicy is not null
            ||result.Drops.IsDefault||result.Drops.Any(row=>row is null||!Intact(row.Reward)))
            throw new InvalidDataException("Committed APC independent rewards differ from their scoped source");
    }
    public static void ValidateCommitted(LocalDungeonState run,LocalDungeonMonster monster,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(result.ApcIndependentPolicy is null)return;
        ValidateShape(input,result);
        if(!Eligible(run,monster)||monster.AiScriptIndex!=input.AiScriptIndex||monster.Code!=input.Code)
            throw new InvalidDataException("APC independent reward is outside its frozen ordinary encounter");
    }
}

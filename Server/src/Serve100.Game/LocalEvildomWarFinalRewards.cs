using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// The first final-clear plan remains the source. Final C39 and complete frozen
// acquisitions share one transaction; C1645 only displays the saved result.
public sealed record LocalEvildomWarFinalRewardProof(LocalEvildomWarCombatMember Combat,LocalEvildomWarModeDefinition Mode,
    LocalEvildomWarProgress Progress,byte Slot,long SelectionGeneration)
{
    public void Validate(LocalEvildomWarCombatMember combined)
    {
        var expected=LocalEvildomWarRewardClaimRules.CombineFinal(Combat,Mode,Progress,Slot,SelectionGeneration);
        if(!LocalItemRules.SameAssets(expected.Assets,combined.Assets)
            ||JsonSerializer.Serialize(expected.Character)!=JsonSerializer.Serialize(combined.Character)
            ||combined.Outcome.Run!=Combat.Outcome.Run||combined.BattlePass!=Combat.BattlePass||combined.PetGrowth!=Combat.PetGrowth)
            throw new InvalidDataException("Evildom final reward differs from its complete first final-clear plan");
    }
    public void ValidateMaterialized(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
        =>_=LocalEvildomWarRewardClaimRules.ReadCommitted(account,assets,Mode,Progress,Combat.Outcome.Run,Slot,SelectionGeneration);
}

public static partial class LocalEvildomWarRewardClaimRules
{
    internal static LocalEvildomWarCombatMember CombineFinal(LocalEvildomWarCombatMember combat,LocalEvildomWarModeDefinition mode,
        LocalEvildomWarProgress progress,byte slot,long selectionGeneration)
    {
        combat.ValidateQualification();
        if(combat.FinalRewards is not null||combat.BattlePass is null||!combat.Outcome.Run.DungeonCleared)
            throw new InvalidDataException("Evildom final rewards require their unchanged first complete combat source");
        _=combat.BattlePass.Events(combat.Expected,combat.Before,combat.Assets);
        var run=combat.Outcome.Run;
        var (admission,clear)=RequireClear(combat.Expected,combat.Assets,mode,progress,run,slot,selectionGeneration,pending:true);
        if(combat.Before.Receipts.ContainsKey(clear.Key)||combat.Assets.Receipts.ContainsKey(Key(progress.ChallengeId)))
            throw new InvalidDataException("Evildom final reward source was already committed or consumed");
        var bundle=admission.Rewards!;var character=WithSpecials(combat.Character,bundle);
        var added=character.Gameplay.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
        var receipt=new LocalRewardReceipt(Key(progress.ChallengeId),JsonSerializer.Serialize(Input(combat.Expected,combat.Before,admission,
            progress,run,slot,selectionGeneration,clear)),JsonSerializer.Serialize(new LocalEvildomWarRewardClaimResult(progress.CompletedElapsedMilliseconds,bundle.Cards)))
            {SpecialGrants=added.IsEmpty?default:added};
        var basis=combat.Assets with {Receipts=combat.Assets.Receipts.SetItem(clear.Key,clear with {NoAssetGrants=true})};
        var assets=LocalAssetMutations.PlanChange(combat.Expected,basis,[],bundle.Grants,bundle.Wallet,receipt,character);
        return LocalEvildomWarCombatMember.Freeze(new(combat.Expected,combat.Before,character,assets,
            combat.Outcome with {Assets=assets},combat.BattlePass,combat.PetGrowth)
            {FinalRewards=new(combat,mode,progress,slot,selectionGeneration)});
    }
}

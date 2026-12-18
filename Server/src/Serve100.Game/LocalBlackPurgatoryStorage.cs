using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBlackPurgatoryMemberCommit(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState Run,LocalBlackPurgatoryEntryPlan? Admission=null)
{
    public LocalBattlePassCombatProof? BattlePassCombat {get;init;}
    public LocalPetGrowthPlan? PetGrowth {get;init;}
    public bool ReturnToLobby {get;init;}
}
public interface ILocalBlackPurgatoryStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members,CancellationToken token);
}
public static class LocalBlackPurgatoryStorageRules
{
    public static void Validate(LocalBlackPurgatoryMemberCommit member)
    {
        LocalAssetsRules.Validate(member.Before,member.Expected);
        if(member.Expected.Phase!=LocalEntryPhase.Selected||!LocalEntryRules.Owns(member.Expected,member.Expected.OwnerGuid)
            ||member.Run.BlackPurgatoryEntry is not {} marker||!marker.Matches(member.Run))throw new InvalidDataException("Black Purgatory transaction requires its original selected-channel owner");
        if(member.Admission is {} entry)
        {
            LocalBlackPurgatoryEntryRules.ValidatePlan(member.Expected,member.Before,entry);
            if(member.Character!=entry.Character||!LocalItemRules.SameAssets(member.Assets,entry.Assets)
                ||member.Run!=entry.Run)throw new InvalidDataException("Black Purgatory writer differs from complete admission proof");
        }
        else
        {
            _=LocalBlackPurgatoryEntryRules.Require(member.Expected,member.Before,member.Run);
            foreach(var old in member.Before.Receipts)
                if(!member.Assets.Receipts.TryGetValue(old.Key,out var next)||old.Value!=next)throw new InvalidDataException("Black Purgatory event cannot rewrite durable history");
            if(member.Assets.Receipts.Keys.Any(key=>key.StartsWith("black-purgatory-entry:",StringComparison.Ordinal)&&!member.Before.Receipts.ContainsKey(key)))
                throw new InvalidDataException("Black Purgatory event cannot add another admission");
            if(member.ReturnToLobby&&(member.Character!=LocalBlackPurgatoryRecoveryRules.Character(member.Expected.Selected!)
                ||!LocalItemRules.SameAssets(member.Before,member.Assets)))
                throw new InvalidDataException("Black Purgatory return changed facts beyond full HP MP recovery and state0");
        }
        if(member.BattlePassCombat is {} combat)_=combat.Events(member.Expected,member.Before,member.Assets);
        LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
            LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
    }
}
public static class LocalBlackPurgatoryRecoveryRules
{
    public static LocalCharacter Character(LocalCharacter before)=>before with {State=0,Gameplay=before.Gameplay with
        {Progression=before.Gameplay.Progression with {Hp=checked((uint)before.Stats.Get("hp_max")),Mp=checked((uint)before.Stats.Get("mp_max"))}}};
}

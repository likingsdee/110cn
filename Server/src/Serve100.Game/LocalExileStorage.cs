using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalExileWriteKind { Admission,Event,Personal,Reward,Return }
public sealed record LocalExileMemberCommit(LocalPartyIdentity Identity,LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState BeforeRun,LocalDungeonState NextRun)
{
    public LocalBattlePassCombatProof? BattlePassCombat {get;init;}
    public LocalPetGrowthPlan? PetGrowth {get;init;}
}
public sealed record LocalExileWritePlan(LocalExileWriteKind Kind,LocalExileState Challenge,LocalExileModeDefinition Mode,
    SessionCommand Command,DateTimeOffset ObservedAt,ImmutableArray<LocalExileMemberCommit> Members);
public interface ILocalExileStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan,CancellationToken token);
}
public static class LocalExileWriteRules
{
    public static void Validate(LocalExileWritePlan plan)
    {
        var members=plan.Members;var state=plan.Challenge;var mode=plan.Mode;
        bool personal=plan.Kind==LocalExileWriteKind.Personal;bool returning=plan.Kind==LocalExileWriteKind.Return;
        if(members.IsDefault||(!personal&&!returning&&!LocalExileEntryRules.AllowsMemberCount(mode,members.Length))||personal&&members.Length!=1||members.Length is <1 or >4
            ||members.Select(m=>m.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=members.Length
            ||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length
            ||members.Select(m=>m.Character.Id).Distinct().Count()!=members.Length
            ||state.Mode!=mode.Mode||state.SourceHash!=mode.SourceHash||!LocalExileEntryRules.AllowsMemberCount(mode,state.Roster.Members.Length)
            ||(!personal&&!returning&&!state.Roster.Members.Select(m=>m.Identity).SequenceEqual(members.Select(m=>m.Identity)))
            ||(personal||returning)&&members.Any(member=>!state.Roster.Members.Any(m=>m.Identity==member.Identity)))
            throw new InvalidDataException("Exile transaction does not contain its exact real party cohort");
        foreach(var member in members)
        {
            var account=member.Expected;var before=member.Before;
            if(account.Phase!=LocalEntryPhase.Selected||!LocalEntryRules.Owns(account,member.Identity.Session.Id)
                ||account.Selected?.Id!=member.Identity.Character||member.Identity.RaidChannel!=72
                ||member.Character.Id!=member.Identity.Character)
                throw new InvalidDataException("Exile transaction requires each current special-channel owner");
            LocalAssetsRules.Validate(before,account);
            LocalAssetsRules.ValidateGameplayPlan(account,before,
                LocalPetGrowthRules.ValidateAndRestore(account,before,member.Character,member.PetGrowth),member.Assets);
            if(plan.Kind==LocalExileWriteKind.Admission)
            {
                var expected=LocalExileEntryRules.Plan(account,before,state,mode,member.Identity,plan.ObservedAt);
                if(!LocalItemRules.SameProfile(expected.Character.Gameplay,member.Character.Gameplay)
                    ||!LocalItemRules.SameAssets(expected.Assets,member.Assets))
                    throw new InvalidDataException("Exile admission differs from its exact fatigue and counter plan");
            }
            else if(returning)
            {
                if(state.Admitted)LocalExileEntryRules.Require(account,before,state,mode,member.Identity);
                var expected=state.Admitted?LocalExileRecoveryRules.Character(account.Selected!):account.Selected!;
                if(member.Character!=expected||!LocalItemRules.SameAssets(before,member.Assets)||member.NextRun.Phase!=LocalDungeonPhase.Idle)
                    throw new InvalidDataException("Exile return changed facts beyond the existing HP MP recovery policy");
            }
            else if(plan.Kind==LocalExileWriteKind.Reward)
            {
                LocalExileEntryRules.Require(account,before,state,mode,member.Identity);
                if(plan.Command is not (LocalOculusMovieCompletedCommand or LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand)||state.RewardsClaimed
                    ||!state.PendingRewards.TryGetValue(member.Character.Id,out var reward)
                    ||!state.RewardClearProofs.TryGetValue(member.Character.Id,out string? proof)
                    ||LocalExileClearRules.Proof(account,before,state,mode,member.Identity)!=proof)
                    throw new InvalidDataException("Exile reward has no frozen plan and current complete clear proof");
                var run=state.Run with {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=member.Character.Id,RewardLevel=account.Selected!.Level};
                var expected=LocalBlackExileRewardRules.PlanClaim(account,before,state.Challenge,run,reward,plan.ObservedAt,proof);
                if(!LocalItemRules.SameProfile(expected.Character.Gameplay,member.Character.Gameplay)||!LocalItemRules.SameAssets(expected.Assets,member.Assets))
                    throw new InvalidDataException("Exile reward transaction differs from its complete frozen award");
            }
            else
            {
                LocalExileEntryRules.Require(account,before,state,mode,member.Identity);
                if(member.BeforeRun.ExileEntry?.Matches(member.BeforeRun)!=true
                    ||member.NextRun.ExileEntry?.Matches(member.NextRun)!=true||member.BeforeRun.RunId!=member.NextRun.RunId
                    ||member.BeforeRun.Definition!=member.NextRun.Definition)
                    throw new InvalidDataException("Exile event changed its retained admitted dungeon source");
                if(plan.Command is not (LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalDungeonLoadedCommand
                    or LocalDungeonMoveCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDeathExpiryCommand))
                    throw new InvalidDataException("Exile event transaction has no supported native event source");
            }
        }
    }
}

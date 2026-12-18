using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

public sealed class LocalGuildProgressChangedException():Exception("Guild progress changed before its locked commit");

public sealed record LocalGuildPartyDungeonIdentity(Guid PartyGeneration,Guid RunId,uint GuildId,uint Dungeon,string ResourceHash,
    byte MonsterLevel,ImmutableArray<ushort> MemberCharacters)
{
    public bool Matches(LocalDungeonState run)=>PartyGeneration!=Guid.Empty&&RunId!=Guid.Empty&&GuildId is >0 and <uint.MaxValue
        &&run.Gate==LocalGuildDungeonRules.Gate&&run.RunId==RunId&&run.SharedPartyGeneration==PartyGeneration
        &&run.Definition is {} dungeon&&dungeon.Id==Dungeon&&dungeon.ResourceHash==ResourceHash&&dungeon.BasisLevel==MonsterLevel
        &&LocalGuildDungeonRules.Supported(Dungeon)&&MonsterLevel is >=50 and <=100&&ResourceHash.Length==64
        &&!MemberCharacters.IsDefault&&MemberCharacters.Length is >=2 and <=4&&MemberCharacters.All(id=>id is >0 and <ushort.MaxValue)
        &&MemberCharacters.Distinct().Count()==MemberCharacters.Length&&MemberCharacters.Contains(run.CharacterId)
        &&run.PartyMemberCount==MemberCharacters.Length;
}
public static class LocalGuildPartyDungeonCombatRules
{
    public static bool Member(LocalDungeonState run,ushort character)
        =>run.GuildParty is {} source&&source.Matches(run)&&source.MemberCharacters.Contains(character)
            ||LocalOperationHopeAdmission.IsSharedCombatRun(run)&&run.PartyCombatMembers.Contains(character);
    public static bool SharedOwner(LocalDungeonState run,LocalDungeonDeathCommand report)=>Member(run,report.ReportedOwnerKey)
        &&LocalDungeonCombatRules.BodyMatches(report);
    public static bool PeerCombat(LocalDungeonState run,LocalDungeonDeathCommand report,LocalCharacter character)
        =>Member(run,character.Id)&&SharedOwner(run,report);
    public static bool DefeatedMember(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
        =>account.Selected is {Gameplay.Progression.Hp:0} selected&&run.Current(account)&&Member(run,selected.Id)
            &&assets.BelongsTo(account)&&LocalRevivalRules.HasCommittedPlayerDeath(assets,run);
}
public sealed record LocalGuildPartyDungeonMemberCommit(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState BeforeRun,LocalDungeonState NextRun)
{
    public LocalGuildDungeonEntryPlan? Admission {get;init;}
    public LocalGuildDungeonClearPlan? Clear {get;init;}
    public LocalBattlePassCombatProof? BattlePassCombat {get;init;}
    public LocalPetGrowthPlan? PetGrowth {get;init;}
}
public sealed record LocalGuildPartyDungeonWritePlan(LocalPartyRoster Roster,SessionCommand Command,
    ImmutableArray<LocalGuildPartyDungeonMemberCommit> Members)
{public LocalGuildDungeonResources Resources {get;init;}=null!;}
public sealed record LocalGuildPartyDungeonPendingEvent(LocalGuildPartyDungeonWritePlan Plan,
    ImmutableArray<LocalPartyDungeonMemberProjection> Projections);
public sealed record LocalGuildPartyDungeonReturnCommand(Guid Run,ushort Character,uint DeathCycle,long ObservedTimestamp,
    SessionCommand Original):SessionCommand
{
    internal void Validate(ImmutableArray<LocalGuildPartyDungeonMemberCommit> members)
    {
        var source=members.SingleOrDefault(m=>m.Character.Id==Character);
        if(source is null||source.BeforeRun.DeathCycle!=DeathCycle||Original is not (LocalDeathExpiryCommand or LocalCoinRevivalCommand)
            ||Original is LocalDeathExpiryCommand deadline&&(deadline.Run!=Run||deadline.Cycle!=DeathCycle)
            ||Original is LocalCoinRevivalCommand coin&&coin.Target!=Character
            ||members.Any(m=>m.BeforeRun.RunId!=Run||m.BeforeRun.Phase!=LocalDungeonPhase.Ready||m.BeforeRun.DungeonCleared
                ||m.NextRun.Phase!=LocalDungeonPhase.Idle||!LocalGuildPartyDungeonCombatRules.DefeatedMember(m.Expected,m.Before,m.BeforeRun)
                ||!LocalRevivalRules.Due(m.BeforeRun,ObservedTimestamp,Stopwatch.Frequency)))
            throw new InvalidDataException("Shared death return requires every committed member death and expired revival window");
    }
}
public interface ILocalGuildPartyDungeonStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan plan,CancellationToken token);
}
public static class LocalGuildPartyDungeonWriteRules
{
    public static LocalGuildProgressState Validate(LocalGuildPartyDungeonWritePlan plan,LocalGuildDungeonSnapshot current)
    {
        var members=plan.Members;
        if(plan.Resources is null||plan.Command is not (LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand
            or LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand or LocalDungeonBossConfirmationCommand or LocalDungeonTryConfirmPendingCommand
            or LocalDungeonPlayResultCommand or LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand or LocalPlayerDeathCommand or LocalCoinRevivalCommand
            or LocalDeathExpiryCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonCardSkipCommand
            or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonSettlementExitCommand or LocalGuildPartyDungeonReturnCommand or LocalDungeonLuckTickCommand))
            throw new InvalidDataException("Guild party transaction has no complete prepared native event source");
        if(members.IsDefault||members.Length is <1 or >4||plan.Roster.Members.Length is <2 or >4
            ||members.Select(m=>m.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=members.Length
            ||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length||members.Select(m=>m.Character.Id).Distinct().Count()!=members.Length
            ||members.Any(m=>!plan.Roster.Members.Any(r=>r.Identity.Session.Id==m.Expected.OwnerGuid&&r.Identity.Character==m.Character.Id)))
            throw new InvalidDataException("Guild party write lacks its exact distinct real account cohort");
        bool peerAssist=plan.Command is LocalCoinRevivalCommand {IsPeerAssist:true};
        bool personal=!peerAssist&&(plan.Command is LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDeathExpiryCommand
            or LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand
            or LocalDungeonCardTimeoutCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonCardSkipCommand
            or LocalDungeonSettlementExitCommand {Action:2} or LocalDungeonLuckTickCommand);
        if(peerAssist?members.Length!=2:(personal?members.Length!=1:members.Length!=plan.Roster.Members.Length))
            throw new InvalidDataException("Guild party event must contain every shared participant or its sole personal owner");
        var next=current.Progress;bool changed=false;
        if(plan.Command is LocalGuildPartyDungeonReturnCommand expired)expired.Validate(members);
        foreach(var member in members)
        {
            LocalAssetsRules.Validate(member.Before,member.Expected);
            LocalGuildGrowthRules.RequireMember(member.Expected,current.Guild,current.Progress,town:false);
            LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
            var identified=(plan.Command is LocalDungeonSettlementExitCommand {Action:1} or LocalGuildPartyDungeonReturnCommand)&&member.NextRun.Phase==LocalDungeonPhase.Idle?member.BeforeRun:member.NextRun;
            if(identified.GuildParty is not {} identity||!identity.Matches(identified)||identity.GuildId!=current.Guild.Id
                ||identity.PartyGeneration!=plan.Roster.Generation||!identity.MemberCharacters.Order().SequenceEqual(plan.Roster.Members.Select(m=>m.Identity.Character).Order()))
                throw new InvalidDataException("Guild party event lost its immutable guild, run or member identity");
            if(member.Admission is {} admission)
            {
                if(plan.Command is not LocalDungeonEnterCommand||member.Clear is not null)throw new InvalidDataException("Guild party admission has an invalid event kind");
                LocalGuildDungeonProgressRules.ValidateEntry(member.Expected,current,admission);
                var receipt=LocalGuildDungeonProgressRules.EntryReceipt(admission);
                if(!member.Assets.Receipts.TryGetValue(receipt.Key,out var supplied)||supplied.Input!=receipt.Input||supplied.Result!=receipt.Result)
                    throw new InvalidDataException("Guild party admission omitted its permanent exact source receipt");
            }
            else
            {
                LocalGuildDungeonProgressRules.ReadEntry(member.Expected,member.Before,member.BeforeRun,
                    plan.Resources);
            }
            if(member.Clear is {} clear)
            {
                if(plan.Command is not LocalDungeonPlayResultCommand)throw new InvalidDataException("Guild party clear has an invalid event kind");
                // Every member chooses the tier against the same pre-event
                // gauge. Credits and gauge increments are then aggregated once.
                LocalGuildDungeonProgressRules.ValidateClear(member.Expected,member.Before,current,clear);
                next=LocalGuildGrowthRules.Credit(next,member.Character.Id,clear.Clear.ContributionMonth,clear.Clear.GuildPoints,clear.Clear.Reward.Contribution,0);
                next=next with {DungeonGauges=LocalGuildDungeonRules.AddClear(clear.Resources,next.DungeonGauges,clear.Clear.Entry.Dungeon)};changed=true;
            }
        }
        return changed?next with {Revision=checked(current.Progress.Revision+1)}:next;
    }
}

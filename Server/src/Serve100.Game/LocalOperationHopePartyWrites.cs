using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalOperationHopePartyWrites
{
    public static void Validate(LocalPartyRoster roster,SessionCommand command,ImmutableArray<LocalGuildPartyDungeonMemberCommit> members)
    {
        if(command is not (LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand or LocalDungeonDeathCommand
            or LocalDungeonDrainCleanupCommand or LocalDungeonBossConfirmationCommand or LocalDungeonTryConfirmPendingCommand
            or LocalDungeonPlayResultCommand or LocalDungeonSettlementExitCommand or LocalGuildPartyDungeonReturnCommand or LocalCoinRevivalCommand {IsPeerAssist:true})&&!LocalPartyDungeonCoordinator.PersonalEvent(command))
            throw new InvalidDataException("Unrecognized Operation Hope party event");
        int maximum=roster.Settings.Client110UnknownForest&&!members.IsDefaultOrEmpty
            &&members.All(m=>LocalPartyDungeonEntryRules.MaximumMembers((command is LocalDungeonEnterCommand?m.NextRun:m.BeforeRun).Definition)==6)?6:4;
        int expectedMembers=command is LocalCoinRevivalCommand {IsPeerAssist:true}?2
            :LocalPartyDungeonCoordinator.PersonalEvent(command)?1:roster.Members.Length;
        if(roster.Generation==Guid.Empty||roster.Members.Length<1||roster.Members.Length>maximum||members.IsDefaultOrEmpty
            ||roster.Members.Length==1&&(command is LocalDungeonEnterCommand||!LocalOperationHopeAdmission.IsOrdinaryPartyRun(members[0].BeforeRun))
            ||members.Length!=expectedMembers
            ||members.Select(m=>m.Character.Id).Distinct().Count()!=members.Length)
            throw new InvalidDataException("Operation Hope needs its admitted participants");
        bool entering=command is LocalDungeonEnterCommand;
        if(command is LocalGuildPartyDungeonReturnCommand expired)expired.Validate(members);
        var common=entering?members[0].NextRun:members[0].BeforeRun;
        foreach(var member in members)
        {
            var admitted=entering?member.NextRun:member.BeforeRun;
            if(!LocalOperationHopeAdmission.IsSharedCombatRun(admitted)||admitted.RunId!=common.RunId||admitted.Seed!=common.Seed
                ||admitted.Gate!=common.Gate||admitted.Definition?.Id!=common.Definition?.Id||admitted.Definition?.ResourceHash!=common.Definition?.ResourceHash
                ||admitted.SharedPartyGeneration!=roster.Generation||admitted.StormWrathWeek!=common.StormWrathWeek
                ||member.Expected.Selected is not {} original||admitted.CharacterId!=original.Id||admitted.Owner!=member.Expected.OwnerGuid||admitted.Epoch!=member.Expected.Epoch
                ||!roster.Members.Any(m=>m.Identity.Character==original.Id&&m.Identity.Session.Id==member.Expected.OwnerGuid)
                ||!admitted.PartyCombatMembers.Zip(admitted.PartyCombatSlots).Order().SequenceEqual(roster.Members.Select(m=>(m.Identity.Character,m.Slot)).Order())
                ||member.Admission is not null||member.Clear is not null)
                throw new InvalidDataException("Operation Hope party write lost its source run or roster");
            if(LocalOperationHopeAdmission.IsWisdomPartyRun(admitted))
            {
                if(admitted.Definition!.WisdomReward!.Pool!=common.Definition!.WisdomReward!.Pool||
                    admitted.Definition.Difficulty!=common.Definition.Difficulty||admitted.Definition.ResourceVariant!=common.Definition.ResourceVariant)
                    throw new InvalidDataException("Wisdom party members disagree on the shared pillar or difficulty");
                LocalWisdomRules.ValidatePartyWrite(member,command,admitted);
                continue;
            }
            if(LocalOperationHopeAdmission.IsWeiyangPartyRun(admitted))
            {
                if(entering||member.Character.Id!=original.Id||admitted.WeiyangEntry!.RunPlan.Hash!=common.WeiyangEntry?.RunPlan.Hash)
                    throw new InvalidDataException("Weiyang party event lost its shared admission");
                LocalWeiyangEntryRules.RequireCommitted(member.Expected,member.Before,admitted);
                string key=admitted.WeiyangEntry.ReceiptKey;
                if(!member.Assets.Receipts.TryGetValue(key,out var receipt)||receipt!=member.Before.Receipts[key])
                    throw new InvalidDataException("Weiyang party event changed the admission receipt");
                var next=member.NextRun;
                if(next.Phase==LocalDungeonPhase.Idle
                    ?command is not (LocalDungeonSettlementExitCommand {Action:1} or LocalGuildPartyDungeonReturnCommand)
                    :!LocalOperationHopeAdmission.IsWeiyangPartyRun(next)||!next.Current(member.Expected)
                        ||next.RunId!=admitted.RunId||next.Seed!=admitted.Seed||next.SharedPartyGeneration!=admitted.SharedPartyGeneration
                        ||next.WeiyangEntry?.RunPlan.Hash!=admitted.WeiyangEntry.RunPlan.Hash
                        ||!next.PartyCombatMembers.SequenceEqual(admitted.PartyCombatMembers)||!next.PartyCombatSlots.SequenceEqual(admitted.PartyCombatSlots))
                    throw new InvalidDataException("Weiyang party event changed the run or participants");
                LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                    LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
                continue;
            }
            if(LocalOperationHopeAdmission.IsOrdinaryPartyRun(admitted))
            {
                if(!LocalOperationHopeAdmission.IsOrdinaryPartyRun(common)||!LocalOperationHopeAdmission.SameOrdinaryDefinition(admitted.Definition,common.Definition))
                    throw new InvalidDataException("Ordinary party members disagree on their complete dungeon source");
                var next=member.NextRun;
                if(entering||member.Character.Id!=original.Id||member.Character.Gameplay.OperationHopeEntries!=original.Gameplay.OperationHopeEntries)
                    throw new InvalidDataException("Ordinary party event changed the admitted character");
                if(next.Phase==LocalDungeonPhase.Idle
                        ?command is not (LocalDungeonSettlementExitCommand {Action:1} or LocalGuildPartyDungeonReturnCommand)
                        :!LocalOperationHopeAdmission.IsOrdinaryPartyRun(next)||!next.Current(member.Expected)
                            ||next.RunId!=admitted.RunId||next.Seed!=admitted.Seed||next.Gate!=admitted.Gate
                            ||next.PartyMemberCount!=admitted.PartyMemberCount||next.StormWrathWeek!=admitted.StormWrathWeek
                            ||!LocalOperationHopeAdmission.SameOrdinaryDefinition(next.Definition,admitted.Definition)
                            ||next.SharedPartyGeneration!=admitted.SharedPartyGeneration
                            ||!next.PartyCombatMembers.SequenceEqual(admitted.PartyCombatMembers)||!next.PartyCombatSlots.SequenceEqual(admitted.PartyCombatSlots))
                    throw new InvalidDataException("Ordinary party event changed its admitted character, source or roster");
                LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                    LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
                continue;
            }
            if(admitted.Gate==LocalStormLaneRules.Gate)
            {
                if(entering||member.Character.Id!=original.Id||member.Character.Gameplay.OperationHopeEntries!=original.Gameplay.OperationHopeEntries)
                    throw new InvalidDataException("Storm Lane event differs from its admitted character");
                LocalStormLaneRules.RequireEntry(member.Before,admitted);
                if(!member.Assets.Receipts.TryGetValue(LocalStormLaneRules.EntryKey(admitted.RunId),out var receipt)
                    ||receipt!=member.Before.Receipts[LocalStormLaneRules.EntryKey(admitted.RunId)])
                    throw new InvalidDataException("Storm Lane event changed the admission receipt");
                var next=member.NextRun;
                if(next.Phase==LocalDungeonPhase.Idle
                    ?command is not (LocalDungeonSettlementExitCommand {Action:1} or LocalGuildPartyDungeonReturnCommand)
                    :!LocalOperationHopeAdmission.IsSharedCombatRun(next)||next.RunId!=admitted.RunId||next.Gate!=admitted.Gate
                        ||next.Seed!=admitted.Seed||next.Definition?.Id!=admitted.Definition?.Id||next.Definition?.ResourceHash!=admitted.Definition?.ResourceHash
                        ||next.SharedPartyGeneration!=admitted.SharedPartyGeneration||!next.Current(member.Expected)
                        ||!next.PartyCombatMembers.SequenceEqual(admitted.PartyCombatMembers)||!next.PartyCombatSlots.SequenceEqual(admitted.PartyCombatSlots))
                    throw new InvalidDataException("Storm Lane event changed the shared run or roster");
                LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                    LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
                continue;
            }
            var usage=member.Character.Gameplay.OperationHopeEntries;
            if(usage is null||usage.LastRun!=admitted.RunId)
                throw new InvalidDataException("Operation Hope party write lacks the member's entry debit");
            if(entering)
            {
                if(command is not LocalDungeonEnterCommand {Dungeon:8523,Difficulty:2}||member.BeforeRun is not {Gate:77,Phase:LocalDungeonPhase.Selecting}
                    ||member.BeforeRun.SharedPartyGeneration!=roster.Generation||original.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6170)==0
                    ||original.Level<95||original.Gameplay.OperationHopeEntries?.LastRun==usage.LastRun
                    ||LocalOperationHopeAdmission.Enter(original.Gameplay,admitted.Definition!.OperationHopeQuota!,admitted.RunId,
                        DateTimeOffset.FromUnixTimeSeconds(usage.Day)).OperationHopeEntries!=usage)
                    throw new InvalidDataException("Operation Hope party entry debit differs from its original quota");
            }
            else if(original.Gameplay.OperationHopeEntries!=usage||member.NextRun.Phase!=LocalDungeonPhase.Idle
                &&(!LocalOperationHopeAdmission.IsPartyRun(member.NextRun)||member.NextRun.RunId!=admitted.RunId
                    ||member.NextRun.SharedPartyGeneration!=admitted.SharedPartyGeneration
                    ||!member.NextRun.PartyCombatMembers.SequenceEqual(admitted.PartyCombatMembers)
                    ||!member.NextRun.PartyCombatSlots.SequenceEqual(admitted.PartyCombatSlots)))
                throw new InvalidDataException("Operation Hope event changed its admission or party");
            LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
        }
    }
}

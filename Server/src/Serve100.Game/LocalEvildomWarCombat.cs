using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomClearCondition(bool DestroyObject,uint Code,ushort Count)
{
    public bool Satisfied(LocalDungeonState run)
    {
        if(Code==0||Count==0||run.Definition is null)throw new InvalidDataException("Evildom clear objective is incomplete");
        var rooms=LocalDungeonNavigation.OrderedRooms(run.Definition);
        if(DestroyObject)return rooms.Sum(room=>run.InitializedRooms.Contains((room.X,room.Y))
            &&run.DeadPassiveObjects.Contains((room.X,room.Y,Code))?room.PassiveObjectCodes.Count(code=>code==Code):0)>=Count;
        return rooms.Sum(room=>!run.InitializedRooms.Contains((room.X,room.Y))?0:room.Monsters.Select((monster,index)=>(monster,index))
            .Count(row=>row.monster.Code==Code&&row.monster.Type==3
                &&run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+row.index)))))>=Count;
    }
}

// This explicit local trust policy credits a complete authenticated cohort's
// client report. It preserves the original C39 body and its actual attribution.
public sealed record LocalEvildomWarCombatWitness(Guid ChallengeId,Guid PartyGeneration,long PartyVersion,
    long RoomGeneration,uint ElapsedMilliseconds,Guid ReporterOwner,ushort ReporterCharacter,ImmutableArray<LocalEvildomWarAdmissionPartyMember> Members)
{
    public const string Version="TrustedLocalEvildomCohortCombat/v1";
    public void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonDeathCommand report)
    {
        var admission=LocalEvildomWarAdmissionRules.Committed(account,assets,ChallengeId);
        var own=Members.SingleOrDefault(m=>m.Account==account.Account&&m.Owner==account.OwnerGuid&&m.Epoch==account.Epoch&&m.CharacterId==account.Selected!.Id);
        bool objectReport=run.Definition?.EvildomClearCondition is {DestroyObject:true} objective&&objective.Code==report.ActorKey
            &&LocalEvildomWarObjectClearProof.ValidReport(report);
        if(!run.Current(account)||run.EvildomWarProof is not {} proof||proof.ChallengeId!=ChallengeId
            ||proof.PartyGeneration!=PartyGeneration||run.SharedPartyGeneration!=PartyGeneration||run.RunId==Guid.Empty
            ||ElapsedMilliseconds>3000000||PartyVersion!=admission.PartyVersion||PartyGeneration!=admission.PartyGeneration||RoomGeneration<=0
            ||own is null||own.SelectionGeneration!=proof.SelectionGeneration||!Members.SequenceEqual(admission.Members)
            ||!Members.Any(m=>m.Owner==ReporterOwner&&m.CharacterId==ReporterCharacter)
            ||report.GmAuthorized||!LocalDungeonCombatRules.BodyMatches(report)
            ||!objectReport&&(report.ActorKey is 0 or >=ushort.MaxValue||report.ReportedOwnerKey is 0 or ushort.MaxValue
                ||!Members.Any(m=>m.CharacterId==report.ReportedOwnerKey)))
            throw new InvalidDataException("Evildom combat differs from its committed real cohort and actual report");
    }
    public static bool Shape(LocalDungeonDeathReceiptInput input)=>input.Source==LocalDungeonCombatRules.Source&&input.Version==Version
        &&input.Class==1&&input.Opcode==39&&input.CleanupBossActor==0&&input.CompanionActor==0
        &&input.ScriptTerminal is null&&input.SummonedActor is null&&input.StormCleanup is null;
}

public sealed record LocalEvildomWarCombatMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonCombatOutcome Outcome,
    LocalBattlePassCombatProof? BattlePass,LocalPetGrowthPlan? PetGrowth)
{
    public LocalEvildomWarFinalRewardProof? FinalRewards {get;internal init;}
    private LocalEvildomWarCombatMember? _qualification;
    // The Game planner freezes the complete immutable proposal before giving it
    // to Infrastructure. Copying a DTO cannot authorize incidental asset writes.
    internal static LocalEvildomWarCombatMember Freeze(LocalEvildomWarCombatMember source)=>source with {_qualification=source};
    public void ValidateQualification()
    {
        var source=_qualification;
        if(source is null||!ReferenceEquals(source.Expected,Expected)||!ReferenceEquals(source.Before,Before)
            ||!ReferenceEquals(source.Character,Character)||!ReferenceEquals(source.Assets,Assets)||!ReferenceEquals(source.Outcome,Outcome)
            ||!ReferenceEquals(source.BattlePass,BattlePass)||!ReferenceEquals(source.PetGrowth,PetGrowth)||!ReferenceEquals(source.FinalRewards,FinalRewards))
            throw new InvalidDataException("Evildom storage requires the complete unchanged Game-planned combat qualification");
    }
}

public sealed record LocalEvildomWarCombatServices(ILocalQuestCatalog Quests,ILocalProgressionCatalog Progression,
    ILocalDungeonExperienceCatalog Experience,ILocalSkillCatalog? Skills=null,Func<uint,LocalItemTemplate?>? QuestItems=null,
    ILocalPetGrowthCatalog? PetGrowth=null);

public static class LocalEvildomWarCombatRules
{
    public static void ValidateMembers(ImmutableArray<LocalEvildomWarCombatMember> members)
    {
        if(members.IsDefaultOrEmpty||members.Length>4)throw new InvalidDataException("Evildom combat requires the complete cohort");
        string? body=null;LocalEvildomWarCombatWitness? witness=null;
        foreach(var member in members)
        {
            member.ValidateQualification();
            member.FinalRewards?.Validate(member);
            var outcome=member.Outcome;var run=outcome.Run;var room=run.Scene??throw new InvalidDataException("Evildom combat room is absent");
            LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,
                LocalPetGrowthRules.ValidateAndRestore(member.Expected,member.Before,member.Character,member.PetGrowth),member.Assets);
            bool objectSource=member.BattlePass?.EvildomObject is not null;
            string key=objectSource?LocalEvildomWarObjectClearProof.Key(run,outcome.PassiveObjectCode??0):LocalDungeonCombatRules.DeathKey(run,room,outcome.Actor);
            if(outcome.Result!=LocalDungeonCombatStatus.Accepted||!member.Assets.Receipts.TryGetValue(key,out var receipt)
                ||receipt.Revision!=0||member.Before.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom combat requires a first pending complete death");
            LocalEvildomWarCombatWitness proof;string completeBody;
            if(objectSource)
            {
                var input=JsonSerializer.Deserialize<LocalEvildomWarObjectClearInput>(receipt.Input)??throw new InvalidDataException("Evildom object input is absent");
                if(input.Policy!=LocalEvildomWarObjectClearProof.Policy)throw new InvalidDataException("Evildom object lacks its explicit source");
                proof=input.Cohort;completeBody=input.Body;
                var expected=LocalEvildomWarObjectClearProof.Plan(member.Expected,member.Before,member.BattlePass!.BeforeRun,
                    member.BattlePass.EvildomObject!.Report,proof,member.BattlePass.Quests,member.BattlePass.EvildomObject.RecoverDeadOnClear);
                if(JsonSerializer.Serialize(expected.Character)!=JsonSerializer.Serialize(member.Character))
                    throw new InvalidDataException("Evildom object plan changed unrelated character facts");
            }
            else
            {
                var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)??throw new InvalidDataException("Evildom death input is absent");
                proof=input.EvildomParty??throw new InvalidDataException("Evildom death lacks its cohort source");completeBody=input.Body;
                if(!LocalEvildomWarCombatWitness.Shape(input))throw new InvalidDataException("Evildom death lacks its explicit source");
            }
            if(body is not null&&(body!=completeBody||JsonSerializer.Serialize(witness)!=JsonSerializer.Serialize(proof)))
                throw new InvalidDataException("Evildom cohort cannot commit different reports");
            body=completeBody;witness=proof;
            if(member.BattlePass is {} battlePass)_=battlePass.Events(member.Expected,member.Before,member.Assets);
            else throw new InvalidDataException("Evildom player death requires the existing complete combat planner proof");
        }
        if(witness!.Members.Length!=members.Length||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length
            ||members.Any(m=>!witness.Members.Any(p=>p.Account==m.Expected.Account&&p.Owner==m.Expected.OwnerGuid
                &&p.Epoch==m.Expected.Epoch&&p.CharacterId==m.Expected.Selected!.Id)))
            throw new InvalidDataException("Evildom combat omitted or duplicated a real admitted member");
    }
}

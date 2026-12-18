using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomChallengeSceneFact(Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    LocalDungeonPhase Phase,byte X,byte Y,uint MapId,bool Loaded);
public sealed record LocalEvildomChallengeDeathInput(string Policy,LocalEvildomChallengeContext Context,Guid Reporter,
    ushort ReporterCharacter,byte X,byte Y,uint MapId,ushort Actor,uint MonsterCode,string CompleteBody,
    ImmutableArray<LocalEvildomChallengeSceneFact> ActualScenes);
public sealed record LocalEvildomChallengeDeathResult(bool RoomCleared,bool DungeonCleared,uint Experience,uint Gold);
public sealed record LocalEvildomChallengeMaterialReceipt(string Policy,Guid RunId,string ResourceHash,string DeathKey,
    uint ItemId,uint Count,string MaterialHash,long? ExpiresAt);

// Explicit local trust: the authenticated reporter supplies the complete native
// death body. Every recipient retains its own actual coordinates and load state.
public sealed class LocalEvildomChallengeCombatProof
{
    public const string Policy="TrustedLocalCNChallengeCohort/v1";
    public const string MaterialPolicy="LocalCNChallengeThreeMaterialsPerActualClear/v1";
    public const uint Material=490014021;
    private readonly LocalAccountSnapshot _account;
    private readonly LocalAssetsSnapshot _before;
    private readonly LocalDungeonState _beforeRun;
    private readonly LocalDungeonState _nextRun;
    private readonly LocalDungeonState _sourceRun;
    private readonly LocalDungeonRoom _reportedRoom;
    private readonly LocalDungeonDeathCommand _report;
    private readonly LocalEvildomChallengeDeathInput _input;
    private readonly LocalCharacter _character;
    private readonly LocalAssetsSnapshot _planned;
    private readonly bool _roomCleared;
    private readonly bool _dungeonCleared;
    internal LocalEvildomChallengeCombatProof(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonState beforeRun,
        LocalDungeonState nextRun,LocalDungeonState sourceRun,LocalDungeonRoom reportedRoom,LocalDungeonDeathCommand report,LocalEvildomChallengeDeathInput input,
        LocalCharacter character,LocalAssetsSnapshot planned,bool roomCleared,bool dungeonCleared)
        =>(_account,_before,_beforeRun,_nextRun,_sourceRun,_reportedRoom,_report,_input,_character,_planned,_roomCleared,_dungeonCleared)=
            (account,before,beforeRun,nextRun,sourceRun,reportedRoom,report,input,character,planned,roomCleared,dungeonCleared);
    public Guid RunId=>_input.Context.RunId;
    public static string DeathKey(Guid run,ushort actor)=>$"cn-challenge:death:v1:{run:N}:{actor}";
    public static string MaterialKey(Guid run)=>$"cn-challenge:materials:v1:{run:N}";
    public ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        ValidatePending(account,before,next);
        var monster=_reportedRoom.Monsters[_input.Actor-LocalDungeonNavigation.ActorBase(_sourceRun)];
        var events=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();
        if(!monster.Dummy&&monster.AiScriptIndex is null){events.Add(new(1));if(monster.Type==3)events.Add(new(2));}
        if(_dungeonCleared&&!before.Receipts.Keys.Any(k=>k.StartsWith($"revive:{RunId:N}:",StringComparison.Ordinal)))events.Add(new(5));
        return events.ToImmutable();
    }
    public void ValidatePending(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        ValidateSource(account,before);
        if(!LocalItemRules.SameAssets(_planned,next))throw new InvalidDataException("CN combat changed the complete frozen inventory and receipt plan");
        if(!ReferenceEquals(_planned.Receipts,next.Receipts)&&!LocalReceiptChanges.NewReceipts(_before,_planned)
            .All(r=>next.Receipts.TryGetValue(r.Key,out var actual)&&LocalItemRules.SameReceipt(r,actual)))
            throw new InvalidDataException("CN combat changed its complete receipt inputs");
    }
    public void ValidateMaterialized(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot materialized)
    {
        ValidateSource(account,before);
        string key=DeathKey(RunId,_input.Actor);
        if(materialized.Revision!=before.Revision+1||!materialized.Receipts.TryGetValue(key,out var death)
            ||death.Revision!=materialized.Revision||death.Input!=JsonSerializer.Serialize(_input)
            ||death.Result!=JsonSerializer.Serialize(new LocalEvildomChallengeDeathResult(_roomCleared,_dungeonCleared,0,0))
            ||!death.Grants.IsEmpty||!death.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("CN combat lost its jointly committed complete actual death");
        if(_dungeonCleared)
        {
            if(!materialized.Receipts.TryGetValue(MaterialKey(RunId),out var material)
                ||material.Revision!=death.Revision||material.Input!=_planned.Receipts[MaterialKey(RunId)].Input
                ||material.Result!="granted"||material.Grants.IsDefaultOrEmpty
                ||material.Grants.Any(g=>g.TemplateId!=Material||g.Granted==0||g.InstanceId==Guid.Empty)
                ||material.Grants.Sum(g=>(long)g.Granted)!=3||!material.SpecialGrants.IsDefaultOrEmpty)
                throw new InvalidDataException("CN clear and its three materials were not committed together");
        }
    }
    private void ValidateSource(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        bool returned=ReferenceEquals(_beforeRun,LocalDungeonState.Empty)&&ReferenceEquals(_nextRun,_beforeRun);
        bool actual=returned||_beforeRun.Current(account)&&_nextRun.Current(account)&&_beforeRun.RunId==_nextRun.RunId
            &&_beforeRun.Definition==_nextRun.Definition&&_beforeRun.Room==_nextRun.Room&&_beforeRun.Phase==_nextRun.Phase
            &&_beforeRun.InitializedRooms==_nextRun.InitializedRooms&&_nextRun.DeadActors.SetEquals(_beforeRun.DeadActors.Add(_input.Actor));
        if(account.Account!=_account.Account||account.OwnerGuid!=_account.OwnerGuid||account.Epoch!=_account.Epoch
            ||account.Selected?.Id!=_account.Selected?.Id||before.Revision!=_before.Revision||before.AccountRevision!=_before.AccountRevision
            ||!actual||_sourceRun.Phase!=LocalDungeonPhase.Ready||_sourceRun.RunId!=RunId||_sourceRun.SharedPartyGeneration!=_input.Context.PartyGeneration
            ||_sourceRun.Scene!=_reportedRoom||!_sourceRun.InitializedRooms.Contains((_reportedRoom.X,_reportedRoom.Y))
            ||!LocalDungeonCombatRules.BodyMatches(_report)
            ||_report.GmAuthorized||_input.CompleteBody!=Convert.ToBase64String(_report.CompleteBody.AsSpan())
            ||_sourceRun.Death is not null)
            throw new InvalidDataException("CN combat lost its source owner or changed an actual member scene");
        var entryMember=_input.Context.Members.SingleOrDefault(m=>m.Owner==account.OwnerGuid&&m.CharacterId==account.Selected!.Id)
            ??throw new InvalidDataException("CN combat source omitted its actual admitted recipient");
        _=LocalEvildomChallengeEntryRules.Committed(account,before,_sourceRun.Definition!,_input.Context,entryMember.SelectionGeneration);
        var reporter=_input.ActualScenes.SingleOrDefault(s=>s.Owner==_input.Reporter&&s.CharacterId==_input.ReporterCharacter);
        var own=_input.ActualScenes.SingleOrDefault(s=>s.Owner==account.OwnerGuid&&s.CharacterId==account.Selected!.Id);
        if(_input.Policy!=Policy||_input.Context.Members.Length!=4||_input.ActualScenes.Length!=4
            ||reporter is not {Loaded:true,Phase:LocalDungeonPhase.Ready}||reporter.X!=_input.X||reporter.Y!=_input.Y||reporter.MapId!=_input.MapId
            ||own is null||own.X!=(_beforeRun.Scene?.X??0)||own.Y!=(_beforeRun.Scene?.Y??0)||own.MapId!=(_beforeRun.Scene?.MapId??0)
            ||own.Phase!=_beforeRun.Phase||own.Loaded!=(_beforeRun.Phase==LocalDungeonPhase.Ready&&_beforeRun.InitializedRooms.Contains((own.X,own.Y)))
            ||!_input.Context.Members.Any(m=>m.Owner==_input.Reporter&&m.CharacterId==_input.ReporterCharacter)
            ||!_input.Context.Members.Any(m=>m.CharacterId==_report.ReportedOwnerKey))
            throw new InvalidDataException("CN combat report does not match the actual loaded reporter and complete cohort");
        ushort first=LocalDungeonNavigation.ActorBase(_sourceRun);int index=_input.Actor-first;
        if(index<0||index>=_reportedRoom.Monsters.Length||_reportedRoom.Monsters[index].Code!=_input.MonsterCode
            ||_sourceRun.DeadActors.Contains(_input.Actor)||_before.Receipts.ContainsKey(DeathKey(RunId,_input.Actor))
            ||_dungeonCleared&&(_input.MonsterCode!=407000556||!_sourceRun.Definition!.EvildomClearCondition!.Satisfied(_sourceRun with
                {DeadActors=_sourceRun.DeadActors.Add(_input.Actor)})))
            throw new InvalidDataException("CN combat actor is not a first native generated spawn");
    }
    internal bool Owns(LocalCharacter character,LocalAssetsSnapshot assets)=>ReferenceEquals(_character,character)&&ReferenceEquals(_planned,assets);
}

public sealed record LocalEvildomChallengeCombatMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonCombatOutcome Outcome,LocalBattlePassCombatProof BattlePass,
    LocalEvildomChallengeCombatProof Proof)
{
    private LocalEvildomChallengeCombatMember? _source;
    internal static LocalEvildomChallengeCombatMember Freeze(LocalEvildomChallengeCombatMember source)=>source with {_source=source};
    public void Validate()
    {
        if(_source is not {} s||!ReferenceEquals(s.Expected,Expected)||!ReferenceEquals(s.Before,Before)||!ReferenceEquals(s.Character,Character)
            ||!ReferenceEquals(s.Assets,Assets)||!ReferenceEquals(s.Outcome,Outcome)||!ReferenceEquals(s.BattlePass,BattlePass)
            ||!ReferenceEquals(s.Proof,Proof)||!Proof.Owns(Character,Assets)||BattlePass.EvildomChallenge!=Proof)
            throw new InvalidDataException("CN storage requires the unchanged complete Game-planned member proof");
        LocalAssetsRules.ValidateGameplayPlan(Expected,Before,Character,Assets);Proof.ValidatePending(Expected,Before,Assets);
    }
    public static void ValidateMembers(ImmutableArray<LocalEvildomChallengeCombatMember> members)
    {
        if(members.IsDefault||members.Length!=4||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=4)
            throw new InvalidDataException("CN combat requires all four actual admitted members");
        string? input=null;
        foreach(var member in members)
        {
            member.Validate();
            string current=member.Assets.Receipts[LocalEvildomChallengeCombatProof.DeathKey(member.Proof.RunId,member.Outcome.Actor)].Input;
            if(input is not null&&input!=current)throw new InvalidDataException("CN cohort differs about the complete native report");
            input=current;
        }
    }
}

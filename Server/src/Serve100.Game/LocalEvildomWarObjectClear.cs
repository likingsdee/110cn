using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomWarObjectClearInput(string Policy,string Account,Guid Owner,long Epoch,ushort Character,
    Guid Scene,uint Dungeon,byte Maze,byte X,byte Y,uint Map,uint Object,string ResourceHash,string Body,LocalEvildomWarCombatWitness Cohort);
public sealed record LocalEvildomWarObjectClearResult(uint Object,bool RoomCleared,bool DungeonCleared,uint ElapsedMilliseconds);

// A distinct passive-object source: it cannot manufacture a monster kill, EXP,
// drop or U16 actor from the resource's wide template identity.
public sealed record LocalEvildomWarObjectClearProof(LocalDungeonState BeforeRun,LocalDungeonState NextRun,
    LocalDungeonDeathCommand Report,LocalEvildomWarCombatWitness Cohort,ILocalQuestCatalog Quests)
{
    public bool RecoverDeadOnClear {get;internal init;}
    public const string Policy="TrustedLocalEvildomDestroyObject/v1";
    public static bool ValidReport(LocalDungeonDeathCommand report)=>report.ActorKey>=ushort.MaxValue
        &&LocalDungeonCombatRules.BodyMatches(report)&&report.ReportedOwnerKey==ushort.MaxValue
        &&report.CompleteBody.Length==74&&report.CompleteBody[30]==0&&report.CompleteBody.AsSpan(6,24).IndexOfAnyExcept((byte)0)<0;
    public static string Key(LocalDungeonState run,uint code)=>$"evildom-object-clear:v1:{run.RunId:N}:{run.Definition!.MazeIndex}:{run.Room!.X}:{run.Room.Y}:{code}";

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState Run) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalDungeonState run,LocalDungeonDeathCommand report,LocalEvildomWarCombatWitness cohort,ILocalQuestCatalog quests,bool recoverDeadOnClear=false)
    {
        cohort.Validate(account,before,run,report);
        if(!ValidReport(report)||run.Phase!=LocalDungeonPhase.Ready||run.InCinematicLayer||run.Room is not {} room||run.RunId==Guid.Empty
            ||run.Definition?.EvildomClearCondition is not {DestroyObject:true,Count:1} objective||objective.Code!=report.ActorKey
            ||room.PassiveObjectCodes.Count(code=>code==report.ActorKey)!=1||!run.InitializedRooms.Contains((room.X,room.Y))
            ||run.DeadPassiveObjects.Contains((room.X,room.Y,report.ActorKey))||run.DungeonCleared)
            throw new InvalidDataException("Evildom destroy report does not bind a first loaded frozen objective");
        string key=Key(run,report.ActorKey);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom destroy source was already committed");
        var next=run with {DeadPassiveObjects=run.DeadPassiveObjects.Add((room.X,room.Y,report.ActorKey))};
        if(!objective.Satisfied(next))throw new InvalidDataException("Evildom complete objective is unsatisfied");
        next=next with {DungeonCleared=true,ClearElapsedMilliseconds=cohort.ElapsedMilliseconds,ClearedRooms=next.ClearedRooms.Add((room.X,room.Y))};
        var character=LocalQuestsRules.AdvanceDungeon(account.Selected!,before,
            new(key,checked((int)run.Definition.Id),LocalQuestDungeonEventKind.MonsterKilled,checked((int)report.ActorKey),3,room.MapId,run.Definition.Difficulty),quests);
        if(!run.ClearedRooms.Contains((room.X,room.Y)))character=LocalDungeonCombatRules.AdvanceRoom(character,before,next,room,quests);
        character=LocalQuestsRules.AdvanceDungeon(character,before,
            new($"dungeon-clear:{run.RunId:N}",checked((int)run.Definition.Id),LocalQuestDungeonEventKind.DungeonCleared,MapId:room.MapId,Difficulty:run.Definition.Difficulty),quests);
        if(recoverDeadOnClear&&(run.Death is not null||account.Selected!.Gameplay.Progression.Hp==0))
            character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))}}};
        var input=Input(account,run,report,cohort);
        var result=new LocalEvildomWarObjectClearResult(report.ActorKey,true,true,cohort.ElapsedMilliseconds);
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(),new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)),character);
        return(character,assets,next);
    }
    public void ValidatePending(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot planned)
    {
        var expected=Plan(account,before,BeforeRun,Report,Cohort,Quests,RecoverDeadOnClear);
        if(JsonSerializer.Serialize(expected.Run)!=JsonSerializer.Serialize(NextRun)||!LocalItemRules.SameAssets(expected.Assets,planned))
            throw new InvalidDataException("Evildom destroy proof differs from its complete accepted plan");
    }
    public void ValidateMaterialized(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot actual)
    {
        var expected=Plan(account,before,BeforeRun,Report,Cohort,Quests,RecoverDeadOnClear);string key=Key(BeforeRun,Report.ActorKey);
        if(actual.Revision!=checked(before.Revision+1)||!actual.Receipts.TryGetValue(key,out var receipt)
            ||receipt.Revision!=actual.Revision||receipt.Input!=expected.Assets.Receipts[key].Input||receipt.Result!=expected.Assets.Receipts[key].Result
            ||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("Evildom destroy proof was not materialized with its complete objective");
    }
    public static void ReadCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonDeathCommand report)
    {
        string key=Key(run,report.ActorKey);
        if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Key!=key
            ||!run.DeadPassiveObjects.Contains((run.Room!.X,run.Room.Y,report.ActorKey))||!run.DungeonCleared
            ||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("Evildom committed destroy objective is absent");
        var input=JsonSerializer.Deserialize<LocalEvildomWarObjectClearInput>(receipt.Input)??throw new InvalidDataException("Evildom destroy input is absent");
        input.Cohort.Validate(account,assets,run,report);
        if(JsonSerializer.Serialize(Input(account,run,report,input.Cohort))!=receipt.Input
            ||receipt.Result!=JsonSerializer.Serialize(new LocalEvildomWarObjectClearResult(report.ActorKey,true,true,run.ClearElapsedMilliseconds)))
            throw new InvalidDataException("Evildom repeated destroy report differs from its permanent complete source");
    }
    private static LocalEvildomWarObjectClearInput Input(LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonDeathCommand report,
        LocalEvildomWarCombatWitness cohort)=>new(Policy,account.Account,account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,
            run.Definition!.Id,run.Definition.MazeIndex,run.Room!.X,run.Room.Y,run.Room.MapId,report.ActorKey,run.Definition.ResourceHash,
            Convert.ToBase64String(report.CompleteBody.AsSpan()),cohort);
}

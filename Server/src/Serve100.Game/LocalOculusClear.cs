namespace Serve100.Game;

public sealed record LocalOculusClearQualification(string Policy,Guid RunId,ushort Mode,uint Dungeon,
    string ModeHash,string SceneHash,uint SceneGeneration,ushort ActorFirst,string AdmissionInput,
    LocalOculusRitualProof Ritual,LocalOculusCoinState Coins);
public sealed record LocalOculusPendingReward(string Body,LocalOculusClearQualification Qualification,
    long AssetRevision,long CharacterRevision,long AccountRevision,LocalOculusClearRewardPlan Plan);

/// <summary>The shared card exchange may consume only an already committed
/// Oculus completion. The retained scene owner supplies historical deaths;
/// client result reports never manufacture a clear or extend its deadline.</summary>
public static class LocalOculusClearRules
{
    public const string Policy="OculusCommittedClear/v1";
    public static LocalOculusClearQualification Qualify(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run)
    {
        if(party.Phase!=LocalOculusPhase.Cleared||party.ClearedAtTimestamp<=0||party.Ritual is not {} ritual
            ||!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||run.Death is not null
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||run.Definition is not {} definition||definition.Id!=mode.Dungeon.Id||definition.UsesOrdinaryRewards
            ||run.Room is not {} room||room.MapId!=mode.ClearMapId||room.X!=definition.BossX||room.Y!=definition.BossY
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!LocalDungeonCombatRules.RoomCleared(run,room)
            ||!room.Monsters.Any(monster=>monster.Type==3&&monster.Code==mode.Rules.BossMonsterId))
            throw new InvalidDataException("Oculus result requires its committed terminal boss and retained challenge");
        var clock=LocalOculusRitualRules.Proof(account,assets,party,mode,run,party.ClearedAtTimestamp,ritual.Frequency,completed:true);
        if(clock.Expired)throw new InvalidDataException("Oculus clear was not observed before its ritual deadline");
        var coins=LocalOculusCoinRules.Read(account,assets,party,mode,run);
        if(party.Coins is {} cached&&cached!=coins)
            throw new InvalidDataException("Oculus completion counters differ from committed revival facts");
        return new(Policy,run.RunId,mode.Mode,definition.Id,mode.SourceHash,definition.ResourceHash,
            party.Scenes?.Generation??1,run.ActorFirst,assets.Receipts[LocalOculusEntryRules.RunKey(run.RunId)].Input,clock,coins);
    }

    public static void Validate(LocalOculusClearQualification qualification,LocalDungeonState run)
    {
        if(qualification is null||qualification.Ritual is null||qualification.Coins is null
            ||qualification.Policy!=Policy||qualification.RunId!=run.RunId||run.Definition is not {} definition
            ||!LocalOculusRewardRules.Supported(definition.Id)||qualification.Dungeon!=definition.Id
            ||qualification.SceneHash!=definition.ResourceHash||qualification.SceneGeneration is <1 or >129
            ||qualification.ActorFirst!=run.ActorFirst||string.IsNullOrWhiteSpace(qualification.AdmissionInput)
            ||qualification.ModeHash is not {Length:64}||qualification.ModeHash.Any(c=>!Uri.IsHexDigit(c))
            ||qualification.Ritual.RunId!=run.RunId||qualification.Ritual.Mode!=qualification.Mode
            ||qualification.Ritual.Dungeon!=definition.Id||qualification.Ritual.ResourceHash!=qualification.ModeHash
            ||qualification.Ritual.StartedAt!=run.StartedAtTimestamp||qualification.Ritual.Expired
            ||qualification.Coins.Total==0||qualification.Coins.Used>qualification.Coins.Total)
            throw new InvalidDataException("Oculus clear qualification differs from the current source and scene");
        LocalOculusRitualRules.ValidateProof(qualification.Ritual);
    }
}

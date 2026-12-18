using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Immutable scene provenance; Selected is valid only for this qualified native special channel admission.</summary>
public sealed record LocalBlackPurgatoryRunIdentity(Guid ChallengeId,Guid SceneRunId,Guid PartyGeneration,
    ushort Mode,uint DungeonId,byte MazeIndex,string SourceHash,string ModeHash,uint Seed,ushort ActorFirst,
    byte StartX,byte StartY,uint StartMap,ImmutableArray<ushort> MemberCharacters)
{
    public const int Gate=-73;
    public bool Valid=>ChallengeId!=Guid.Empty&&SceneRunId!=Guid.Empty&&PartyGeneration!=Guid.Empty&&ActorFirst>=402&&StartMap>0
        &&SourceHash is {Length:64}&&SourceHash.All(Uri.IsHexDigit)&&ModeHash is {Length:64}&&ModeHash.All(Uri.IsHexDigit)
        &&(Mode switch {0=>DungeonId==100000521,2=>DungeonId==100000526,5=>DungeonId==100000527,6=>DungeonId==100002663,_=>false})
        &&!MemberCharacters.IsDefault&&MemberCharacters.Length is >=1 and <=4&&MemberCharacters.Distinct().Count()==MemberCharacters.Length
        &&MemberCharacters.All(id=>id>0);
    public bool Matches(LocalDungeonState run)=>Valid
        &&run.Gate==Gate&&run.RunId==SceneRunId&&run.SharedPartyGeneration==PartyGeneration&&run.Seed==Seed&&run.ActorFirst==ActorFirst
        &&run.Definition is {} dungeon&&dungeon.Id==DungeonId&&dungeon.MazeIndex==MazeIndex&&dungeon.ResourceHash==SourceHash
        &&dungeon.Start.X==StartX&&dungeon.Start.Y==StartY&&dungeon.Start.MapId==StartMap&&run.RequestedDungeon==DungeonId
        &&MemberCharacters.Contains(run.CharacterId)&&run.PartyMemberCount==MemberCharacters.Length;
}
public static class LocalBlackPurgatoryCombatRules
{
    public static bool SharedOwner(LocalDungeonState run,LocalDungeonDeathCommand report)
        =>run.BlackPurgatoryEntry is {} entry&&entry.Matches(run)&&entry.MemberCharacters.Contains(report.ReportedOwnerKey)
            &&LocalDungeonCombatRules.BodyMatches(report);
    public static bool PeerCombat(LocalDungeonState run,LocalDungeonDeathCommand report,LocalCharacter character)
        =>run.BlackPurgatoryEntry is {} entry&&entry.Matches(run)&&entry.MemberCharacters.Contains(character.Id)
            &&report.ReportedOwnerKey!=character.Id&&entry.MemberCharacters.Contains(report.ReportedOwnerKey)&&LocalDungeonCombatRules.BodyMatches(report);
}

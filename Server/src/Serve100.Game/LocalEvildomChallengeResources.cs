using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEvildomChallengeResource(byte NativeDungeonType,byte MinimumPartyCount,
    byte DesignatedDifficulty,bool IndividualMapMovement,bool EnterWithoutFatigue,bool GoldCardEnabled,
    bool BlackDiamondRewardEnabled,int CharacterCoinLimitTime,ImmutableArray<byte> CoinLimits)
{
    public void Validate(LocalDungeonDefinition dungeon)
    {
        if(dungeon.Id!=400000105||NativeDungeonType!=92||MinimumPartyCount!=4||dungeon.MinimumLevel!=95
            ||DesignatedDifficulty!=2||dungeon.Difficulty!=2||dungeon.MaximumPartyMembers!=4||!IndividualMapMovement||!EnterWithoutFatigue
            ||GoldCardEnabled||BlackDiamondRewardEnabled||CharacterCoinLimitTime!=10000
            ||CoinLimits.IsDefault||!CoinLimits.SequenceEqual(new byte[]{6,6,6,6,6})
            ||dungeon.EntryFatigueCost!=0||dungeon.RoomFatigueCost!=0||!dungeon.DisableExperience||!dungeon.DisableDrops
            ||dungeon.EvildomClearCondition!=new LocalEvildomClearCondition(false,407000556,1)
            ||dungeon.ResourceHash is not {Length:64}||dungeon.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("CN challenge differs from its independent native resource contract");
    }
}
public interface ILocalEvildomChallengeCatalog {LocalDungeonDefinition Definition {get;}}

public sealed record LocalEvildomChallengeRunProof(Guid RunId,Guid PartyGeneration,Guid Owner,long Epoch,
    ushort CharacterId,long SelectionGeneration,string ResourceHash)
{
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>PartyGeneration!=Guid.Empty&&Owner==account.OwnerGuid
        &&Epoch==account.Epoch&&CharacterId==account.Selected?.Id&&account.Phase==LocalEntryPhase.Selected
        &&SelectionGeneration>0&&run.Gate==244&&run.SharedPartyGeneration==PartyGeneration&&RunId==run.RunId
        &&ResourceHash is {Length:64}&&ResourceHash.All(Uri.IsHexDigit)
        &&(run.Phase==LocalDungeonPhase.Selecting?RunId==Guid.Empty&&run.Definition is null:
            RunId!=Guid.Empty&&run.Definition is {Id:400000105,EvildomChallenge:not null}&&run.Definition.ResourceHash==ResourceHash);
}

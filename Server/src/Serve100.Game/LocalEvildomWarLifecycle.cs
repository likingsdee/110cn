using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEvildomWarLifeOutcome(LocalRevivalOutcome Personal,bool Subject) : IModuleOutcome
{
    public string Status=>Personal.Status;
    public ImmutableArray<IModuleState> StateChanges=>Subject?Personal.StateChanges:[];
}

public sealed record LocalEvildomWarLifeMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalDungeonState BeforeRun,SessionCommand Command,LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState Run)
{
    private LocalEvildomWarLifeMember? _qualification;
    internal static LocalEvildomWarLifeMember Freeze(LocalEvildomWarLifeMember source)=>source with {_qualification=source};
    public void Validate()
    {
        var source=_qualification;
        if(source is null||!ReferenceEquals(source.Expected,Expected)||!ReferenceEquals(source.Before,Before)
            ||!ReferenceEquals(source.BeforeRun,BeforeRun)||!ReferenceEquals(source.Command,Command)
            ||!ReferenceEquals(source.Character,Character)||!ReferenceEquals(source.Assets,Assets)||!ReferenceEquals(source.Run,Run)
            ||Command is not (LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand)
            ||!BeforeRun.Current(Expected)||BeforeRun.EvildomWarProof is not {} proof
            ||Expected.Phase!=LocalEntryPhase.Selected||BeforeRun.SharedPartyGeneration!=proof.PartyGeneration)
            throw new InvalidDataException("Evildom lifecycle requires its unchanged actual Game-planned player operation");
        _=LocalEvildomWarAdmissionRules.Committed(Expected,Before,proof.ChallengeId);
        LocalAssetsRules.ValidateGameplayPlan(Expected,Before,Character,Assets);
    }
}

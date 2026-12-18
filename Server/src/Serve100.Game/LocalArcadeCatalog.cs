using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalArcadeDefinition(byte Difficulty,int Rounds,int MaximumRevives,
    ImmutableHashSet<uint> Opponents,string SourceHash)
{
    public byte Index {get;init;}=Difficulty;
    public ImmutableDictionary<int,uint> FixedOpponents {get;init;}=ImmutableDictionary<int,uint>.Empty;
    public ImmutableHashSet<uint>? RandomOpponents {get;init;}
}

public interface ILocalArcadeCatalog
{
    LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty);
    LocalArcadeDefinition? GetTraining(LocalCharacter character,ushort questId)=>null;
}

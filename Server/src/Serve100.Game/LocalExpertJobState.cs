using System.Collections.Immutable;

namespace Serve100.Game;

// Durable character gameplay, owned by the existing GameSession and transaction.
public sealed record LocalExpertJobState(byte Job,byte Level,uint Experience,ushort Durability,
    ImmutableHashSet<uint> Recipes)
{
    public byte MachineLevel {get;init;}=1;
}

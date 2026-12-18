using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalMarriageBonuses(byte RingLevel,uint RoomScore,
    ImmutableDictionary<string,int> RingEffects,ImmutableDictionary<string,int> RoomEffects);

public sealed partial record LocalAccountSnapshot
{
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalMarriageBonuses? MarriageBonuses {get;init;}
}

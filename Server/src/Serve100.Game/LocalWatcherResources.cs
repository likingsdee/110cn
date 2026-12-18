using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWatcherIntruder(uint Code,byte Kind,uint Weight);
public sealed record LocalWatcherResources(string Hash,LocalWatcherTickets Tickets,int RequiredGauge,int MaximumGauge,
    ImmutableDictionary<uint,int> GaugeAwards,ImmutableArray<LocalWatcherIntruder> Intruders)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndGuide {get;init;}
}

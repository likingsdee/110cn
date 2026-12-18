using Serve100.Game;
namespace Serve100.Infrastructure.Storage;
public sealed partial class SqliteStateStore
{
    private LocalBattlePassDefinition? _battlePassDefinition;
    private Func<DateTimeOffset> _battlePassClock=()=>DateTimeOffset.UtcNow;
    // Startup binding, before sessions begin. Tests can supply the same frozen clock
    // to the owner and writer; production uses actual UTC with China reset rules.
    public void BindBattlePassDefinition(LocalBattlePassDefinition? definition,Func<DateTimeOffset>? clock=null)
    { _battlePassDefinition=definition;_battlePassClock=clock??(()=>DateTimeOffset.UtcNow); }
}

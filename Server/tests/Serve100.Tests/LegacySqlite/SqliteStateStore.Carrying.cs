using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private LocalAssetsSnapshot BindCarrySnapshot(LocalAccountSnapshot account,LocalAssetsSnapshot snapshot)
        =>_currentCarryPolicy is null?snapshot:snapshot with
        {CarryLimits=new(_currentCarryPolicy,LocalAssetCarryingRules.MaximumWeight(account.Selected??throw new LocalEntryLeaseException(),snapshot))};
}

using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalClient110AccountFlagStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountFlagUpgradeAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        LocalClient110AccountFlagPlan plan,
        Client110AccountFlagCatalog catalog,
        CancellationToken token)
        => PrepareGameplayChangeCore(
            expected,
            before,
            plan.Character,
            plan.Assets,
            null,
            token,
            accountFlag: plan,
            accountFlagCatalog: catalog);
}

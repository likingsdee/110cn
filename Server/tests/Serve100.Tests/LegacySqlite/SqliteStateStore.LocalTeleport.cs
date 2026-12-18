using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,teleport:plan);
}

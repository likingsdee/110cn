using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAradStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAradAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAradMutation plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,arad:plan);
}

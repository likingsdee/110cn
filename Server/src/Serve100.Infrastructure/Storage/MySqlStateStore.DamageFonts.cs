using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalDamageFontStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareDamageFontAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDamageFontPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,damageFont:plan);
}

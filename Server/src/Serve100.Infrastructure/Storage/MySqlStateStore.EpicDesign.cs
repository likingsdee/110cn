using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalEpicDesignStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicDesignAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEpicDesignPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,epicDesign:plan);
}

using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalMileageStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMileageItemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMileageItemPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,mileageItem:plan);
}

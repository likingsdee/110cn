using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalMidsummer2021Store
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMidsummer2021Async(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalMidsummer2021Plan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,midsummer:plan);
}

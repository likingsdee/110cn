using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAccountStoryStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountStoryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAccountStoryPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,accountStory:plan);
}

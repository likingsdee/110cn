using Serve100.Game;
namespace Serve100.Infrastructure.Storage;
public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCommunicatorAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCommunicatorPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,plan);
}

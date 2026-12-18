using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAuraEmblemMoveStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAuraEmblemMoveAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraEmblemMovePlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,auraEmblemMove:plan,townScene:plan.TownScene);
}

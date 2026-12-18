using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAdventurePurchaseStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAdventurePurchaseAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAdventurePurchasePlan plan,LocalAdventurePurchaseRules rules,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,adventurePurchase:plan,adventurePurchaseRules:rules);
}

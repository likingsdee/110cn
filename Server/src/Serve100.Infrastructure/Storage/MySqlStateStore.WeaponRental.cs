using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonRentalRewardAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalDungeonState run,
        ILocalWeaponRentalCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,character,next,null,token,rentalClear:run,rentalCatalog:catalog);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareWeaponRentalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeaponRentalPlan plan,ILocalWeaponRentalCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,rental:plan,rentalCatalog:catalog,townScene:plan.TownScene);
}

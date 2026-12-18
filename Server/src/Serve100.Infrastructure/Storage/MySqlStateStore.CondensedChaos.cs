using Serve100.Infrastructure.Resources;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private LocalCondensedChaosLegacyRecovery? _condensedChaosLegacy;
    public void BindCondensedChaosLegacyRecovery(LocalCondensedChaosLegacyRecovery recovery)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        var previous=Interlocked.CompareExchange(ref _condensedChaosLegacy,recovery,null);
        if(previous is not null&&!ReferenceEquals(previous,recovery))
            throw new InvalidOperationException("Condensed chaos legacy recovery is already bound.");
    }
}

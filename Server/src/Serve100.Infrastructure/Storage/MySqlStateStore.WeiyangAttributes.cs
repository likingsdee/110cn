using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private ILocalWeiyangOddCatalog? _weiyangAttributeCatalog;
    public void BindWeiyangAttributes(ILocalWeiyangOddCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var previous=Interlocked.CompareExchange(ref _weiyangAttributeCatalog,catalog,null);
        if(previous is not null&&!ReferenceEquals(previous,catalog))
            throw new InvalidOperationException("Weiyang attribute facts cannot change after the state store is bound");
    }
}

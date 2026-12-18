using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private ILocalAmalgamationCatalog? _amalgamationCatalog;

    public void BindAmalgamationCatalog(ILocalAmalgamationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var previous=Interlocked.CompareExchange(ref _amalgamationCatalog,catalog,null);
        if(previous is not null&&!ReferenceEquals(previous,catalog))
            throw new InvalidOperationException("Equipment amalgamation catalog is already bound.");
    }
}

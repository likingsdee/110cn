using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110AccountFlagResources
{
    public static Client110AccountFlagCatalog Read(PvfResourceProvider? pvf)
    {
        if (pvf is null || !pvf.BudgetPolicy.IsClient110)
            return Client110AccountFlagCatalog.Default;

        try
        {
            string text = pvf.ReadText(Client110AccountFlagCatalog.ResourcePath, 1024 * 1024);
            return Client110AccountFlagCatalog.ParseCos(text);
        }
        catch
        {
            return Client110AccountFlagCatalog.Default;
        }
    }
}

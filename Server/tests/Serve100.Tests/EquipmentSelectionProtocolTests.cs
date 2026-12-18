using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentSelectionProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment selection native1854 1855 1921 1922 have unique service routes", Routes);
    }

    private static Task Routes()
    {
        // Native C1B772 command-name table, independently cross-checked against
        // the senders at RVA396420/396560/396500/3965C0. These are synthetic
        // route expectations; no client UI result is claimed here.
        var routes = LocalEquipmentCraftModule.Routes().ToArray();
        foreach (ushort opcode in new ushort[] { 1854, 1855, 1921, 1922 })
        {
            var route = routes.Where(row => row.Key.Opcode == opcode).ToArray();
            Check.True(route.Length == 1, "Native equipment selection request has no unique handler: " + opcode);
            Check.Equal(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), route[0].Key);
        }
        return Task.CompletedTask;
    }
}

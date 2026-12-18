using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        internal static byte[][] BuildDragonLadyCleanupNotices(
            LocalDungeonState before, LocalDungeonState after, ushort bossActor, ushort sequence)
            => LocalDungeonCombatRules.BakalDragonLadyCleanupActors(before, after, bossActor)
                .Where(after.DeadActors.Contains)
                .Select(actor => EncodeNotice(38, sequence, Client110DungeonPackets.DropsN38(actor)))
                .ToArray();
    }
}

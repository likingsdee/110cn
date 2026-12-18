namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // This server counts its admitted normal and advanced world maps for the
    // PVF's category predicates. Mirror the corresponding gameplay directory.
    internal static IEnumerable<uint> Client110MainMissionNormalIds =>
        Client110NormalDungeonGateMap.SelectMany(row => row.DungeonIds);

    internal static IEnumerable<uint> Client110MainMissionAdvancedIds =>
        Client110AdvancedDungeonGateMap.SelectMany(row => row.DungeonIds);

    // The 110CN equipment guide's advanced category names the final stage of
    // multi-stage dungeons. The other routes can still serve explicit PVF missions.
    internal static ReadOnlySpan<int> Client110MainMissionAdvancedCompletions =>
        [400001978, 100003315, 100002627, 400001392, 100003312, 100003318, 100003325, 100003392, 100003393];

    // Recommended (proper) 110CN dungeons beyond plain world maps: Arbitrator, Storm's Wrath,
    // and final stages of admitted advanced dungeons.
    internal static IEnumerable<int> Client110MainMissionProperExtras =>
        new int[] { 100003305, 100003395 }
            .Concat(StormGuideDungeonIds.Select(id => checked((int)id)))
            .Concat(Client110MainMissionAdvancedCompletions.ToArray());
}

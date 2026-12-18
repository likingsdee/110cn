using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed record InactiveActivityNpcNote(uint Npc, ushort ActivityId, string Path, string References = "");

public sealed record TownMetadataNote(ushort Town, ushort Area, string Path, string Tag);

public sealed record TownProtocolNote(ushort Town, ushort Area, string Path, string Category, string Reason);

public sealed record MergedTownSceneGap(ushort Town, ushort Area, string Areas, string Path, string Affected, string Reason);

public static class TownStartupDiagnostics
{
    internal const string MissingRoutingMapReason = "Declared map is unavailable; the corresponding area or phase remains closed";
    internal const string MissingCommerceMapReason = "Map is unavailable; NPC placement stays closed";

    internal static bool IsProtocolBoundaryReason(string reason, out string category)
    {
        switch (reason)
        {
            case "Completed-quest phase uses a fresh-entry baseline; native cached phase state is not owned by the server":
                category = "completed-quest-phase";
                return true;
            case "Dungeon selector destination -1/-1 requires its own owner and does not authorize town36":
                category = "dungeon-selector";
                return true;
            case "[popup window] is a separate transfer/event category and does not authorize a town36 road":
                category = "popup-window";
                return true;
            case "Imported map assets are not expanded by the town36 catalog; only explicit source-map road declarations are used":
                category = "imported-map-assets";
                return true;
            case "Reserved destination -2/-2 has no confirmed town36 target and stays closed":
                category = "reserved-destination";
                return true;
            case "[teleport area option] is a separate transfer/event category and does not authorize a town36 road":
                category = "teleport-area-option";
                return true;
            case "Seria-room warp without move-town target belongs to bodyless1418 and is not a town36 road":
                category = "seria-room-warp";
                return true;
            case "Legend gate display rate is visual metadata and does not authorize a town36 road":
                category = "legend-gate-rate";
                return true;
            default:
                category = "";
                return false;
        }
    }

    public static ImmutableArray<MergedTownSceneGap> MergeSceneAndRoutingGaps(
        ImmutableArray<TownRoutingGap> routingGaps,
        ImmutableArray<TownRoutingGap> commerceSceneGaps)
    {
        var result = new List<MergedTownSceneGap>();
        var missingMaps = new Dictionary<string, (string DisplayPath, SortedSet<(ushort Town, ushort Area)> Areas, bool Roads, bool NpcPlacement)>(
            StringComparer.OrdinalIgnoreCase);

        void TrackMissingMap(TownRoutingGap gap, bool roads)
        {
            if (!missingMaps.TryGetValue(gap.Path, out var entry))
                entry = (gap.Path, new SortedSet<(ushort, ushort)>(), false, false);
            entry.Areas.Add((gap.Town, gap.Area));
            entry = (entry.DisplayPath, entry.Areas, entry.Roads || roads, entry.NpcPlacement || !roads);
            missingMaps[gap.Path] = entry;
        }

        var remainingRouting = new List<TownRoutingGap>();
        foreach (var gap in routingGaps)
        {
            if (gap.Reason == MissingRoutingMapReason) TrackMissingMap(gap, roads: true);
            else remainingRouting.Add(gap);
        }

        var commerceByAreaReason = new Dictionary<(ushort Town, ushort Area, string Reason), List<TownRoutingGap>>();
        foreach (var gap in commerceSceneGaps)
        {
            if (gap.Reason == MissingCommerceMapReason)
            {
                TrackMissingMap(gap, roads: false);
                continue;
            }
            if (IsProtocolBoundaryReason(gap.Reason, out _)) continue;
            var key = (gap.Town, gap.Area, gap.Reason);
            if (!commerceByAreaReason.TryGetValue(key, out var list))
                commerceByAreaReason[key] = list = [];
            list.Add(gap);
        }

        foreach (var entry in missingMaps.Values
                     .OrderBy(row => row.Areas.Min.Town)
                     .ThenBy(row => row.Areas.Min.Area)
                     .ThenBy(row => row.DisplayPath, StringComparer.OrdinalIgnoreCase))
        {
            var first = entry.Areas.Min;
            string areas = string.Join(", ", entry.Areas.Select(area => $"{area.Town}/{area.Area}"));
            string affected = FormatAffected(entry.Roads, entry.NpcPlacement);
            result.Add(new(first.Town, first.Area, areas, entry.DisplayPath, affected,
                "Declared map resource is unavailable (including regional (r) fallback); affected features stay closed"));
        }

        var matchedCommerceKeys = new HashSet<(ushort Town, ushort Area, string Reason)>();
        foreach (var gap in remainingRouting)
        {
            var key = (gap.Town, gap.Area, gap.Reason);
            bool sharedWithCommerce = commerceByAreaReason.ContainsKey(key);
            if (sharedWithCommerce) matchedCommerceKeys.Add(key);
            string areas = gap.Town == 0 && gap.Area == 0 && gap.Path.StartsWith("list/region.lst", StringComparison.OrdinalIgnoreCase)
                ? "region"
                : $"{gap.Town}/{gap.Area}";
            result.Add(new(gap.Town, gap.Area, areas, gap.Path, FormatAffected(roads: true, npcPlacement: sharedWithCommerce), gap.Reason));
        }

        foreach (var (key, list) in commerceByAreaReason)
        {
            if (matchedCommerceKeys.Contains(key)) continue;
            foreach (var gap in list)
                result.Add(new(gap.Town, gap.Area, $"{gap.Town}/{gap.Area}", gap.Path, "npc-placement", gap.Reason));
        }

        return result.ToImmutableArray();
    }

    private static string FormatAffected(bool roads, bool npcPlacement) =>
        roads && npcPlacement ? "roads, npc-placement" : roads ? "roads" : "npc-placement";
}

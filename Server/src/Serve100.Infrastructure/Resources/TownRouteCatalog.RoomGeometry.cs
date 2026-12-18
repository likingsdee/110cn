using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private sealed record RoomDoor(int X, int Y, int Width, int Height, Permission Permission, int Order)
    {
        public bool Marker => Width == 0 && Height == 0;
        public bool Door => Width > 0 && Height > 0;
        public bool Allows(byte level, LocalCharacter? character, bool relaxedQuestGates = false) => Permission.Allows(level, character, relaxedQuestGates);
        public bool Contains(int x, int y) => x >= X && y >= Y && (long)x <= (long)X + Width && (long)y <= (long)Y + Height;
    }

    // A map's ordinary links always use x,y,width,height,targetTown,targetArea,
    // including the shared room. Conditions qualify the immediately prior row.
    private static IEnumerable<(int[] Values, Permission Permission)> MapGeometryRows(
        string body, int width, string category, Action<string> issue)
    {
        var tokens = Tokens(body);
        int cursor = 0;
        while (cursor < tokens.Length)
        {
            if (cursor + width > tokens.Length || tokens.Skip(cursor).Take(width).Any(token => !TryNumber(token, out _)))
            {
                issue($"{category} has an unknown or truncated token boundary; remaining rows stay closed");
                yield break;
            }
            int[] row = tokens.Skip(cursor).Take(width).Select(Number).ToArray();
            cursor += width;
            string conditions = "";
            while (cursor < tokens.Length && tokens[cursor].StartsWith('['))
            {
                string tag = tokens[cursor].ToLowerInvariant();
                if (tag.StartsWith("[/", StringComparison.Ordinal))
                {
                    issue($"{category} condition has an unexpected closing boundary; remaining rows stay closed");
                    yield break;
                }
                // This native condition is a bare tag followed by two scalar
                // values, not a paired block. Keep its unknown qualification
                // closed on the prior road without swallowing the next road.
                if (tag == "[level acc level condition]")
                {
                    if (cursor + 2 >= tokens.Length || !TryNumber(tokens[cursor + 1], out _)
                        || !TryNumber(tokens[cursor + 2], out _))
                    {
                        issue($"{category} level-acc condition is truncated; remaining rows stay closed");
                        yield break;
                    }
                    conditions += string.Join(' ', tokens[cursor..(cursor + 3)]) + " [/level acc level condition] ";
                    cursor += 3;
                    continue;
                }
                string close = "[/" + tag[1..];
                int start = cursor++;
                while (cursor < tokens.Length && !tokens[cursor].Equals(close, StringComparison.OrdinalIgnoreCase))
                    cursor++;
                if (cursor == tokens.Length)
                {
                    issue($"{category} condition lacks a closing boundary; remaining rows stay closed");
                    yield break;
                }
                conditions += string.Join(' ', tokens[start..++cursor]) + " ";
            }
            yield return (row, ReadPermission(conditions, true, issue));
        }
    }

    private static ImmutableArray<RoomDoor> ReadWalkRegions(string text, Action<string> issue)
    {
        var blocks = Blocks(text, "virtual movable area");
        if (BareTagCount(text, "virtual movable area") != blocks.Count || BareTagCount(text, "/virtual movable area") != blocks.Count
            || blocks.Count > 1)
        {
            issue("Virtual walking geometry has an incomplete or duplicate boundary; unparsed regions stay closed");
            return [];
        }
        if (blocks.Count == 0)
            return [];
        var result = ImmutableArray.CreateBuilder<RoomDoor>();
        foreach (var (row, permission) in MapGeometryRows(blocks[0].Groups[1].Value, 4, "Virtual walking region", issue))
        {
            if (row[2] <= 0 || row[3] <= 0)
            {
                issue("Virtual walking region has no positive area; this region stays closed");
                continue;
            }
            result.Add(new(row[0], row[1], row[2], row[3], permission, result.Count));
        }
        return result.ToImmutable();
    }

    private static bool RoomStreetStanding(Map map, byte level, LocalCharacter? character, int x, int y, bool relaxedQuestGates = false)
    {
        if (!Coordinate(x, out _) || !Coordinate(y, out _))
            return false;
        // Native arrivals may be inside a qualified door above the walking
        // rectangles (actual West Coast gates), as in the 95 town geometry.
        return map.WalkRegions.Any(region => region.Allows(level, character, relaxedQuestGates) && region.Contains(x, y))
            || map.StreetGates.Any(gate => gate.Allows(level, character, relaxedQuestGates) && gate.Contains(x, y))
            || !map.HasWalkGeometry;
    }

    private static IEnumerable<LocalTownPoint> RoomStreetPoints(Map map, AreaKey source, byte level,
        LocalCharacter? character, ushort referenceX, ushort referenceY, bool relaxedQuestGates = false)
    {
        var candidates = new List<(RoomDoor Gate, LocalTownPoint Point)>();
        foreach (var door in map.RoomDoors.Where(door => door.Allows(level, character, relaxedQuestGates))
            .DistinctBy(door => (door.X, door.Y, door.Width, door.Height)))
        {
            long x = (long)door.X + door.Width / 2, y = (long)door.Y + door.Height / 2;
            if (x is < 0 or > short.MaxValue || y is < 0 or > short.MaxValue
                || door.Marker && !RoomStreetStanding(map, level, character, (int)x, (int)y, relaxedQuestGates))
                continue;
            candidates.Add((door, new(source.Town, source.Area, (ushort)x, (ushort)y, 5)));
        }
        // A usable zero-size row is the resource's explicit street arrival;
        // ordinary/animated door centres only supply maps without such a row.
        bool markers = candidates.Any(candidate => candidate.Gate.Marker);
        return candidates.Where(candidate => !markers || candidate.Gate.Marker)
            .OrderBy(candidate => (long)(candidate.Point.X - referenceX) * (candidate.Point.X - referenceX)
                + (long)(candidate.Point.Y - referenceY) * (candidate.Point.Y - referenceY))
            .ThenBy(candidate => candidate.Gate.Order).Select(candidate => candidate.Point).Distinct().ToArray();
    }

    private static bool AcceptsRoomStreetPoint(Map map, byte level, LocalCharacter? character, LocalTownPoint point, bool relaxedQuestGates = false)
    {
        if (point.Direction > 7 || !Coordinate(point.X, out _) || !Coordinate(point.Y, out _))
            return false;
        var doors = map.RoomDoors.Where(door => door.Allows(level, character, relaxedQuestGates))
            .DistinctBy(door => (door.X, door.Y, door.Width, door.Height)).ToArray();
        var markers = doors.Where(door => door.Marker && RoomStreetStanding(map, level, character, door.X, door.Y, relaxedQuestGates)).ToArray();
        return markers.Length != 0 ? markers.Any(marker => marker.X == point.X && marker.Y == point.Y)
            : doors.Any(door => door.Door && door.Contains(point.X, point.Y));
    }

    private static LocalTownPoint? SharedRoomStreetPoint(IReadOnlyList<Map> maps, AreaKey source, byte level,
        LocalCharacter? character, ushort referenceX, ushort referenceY, bool relaxedQuestGates = false)
    {
        if (maps.Count == 0)
            return null;
        if (maps.Count == 1 && RoomStreetPoints(maps[0], source, level, character, referenceX, referenceY, relaxedQuestGates)
            .FirstOrDefault() is { } single)
            return single;
        long Distance(LocalTownPoint point) => (long)(point.X - referenceX) * (point.X - referenceX)
            + (long)(point.Y - referenceY) * (point.Y - referenceY);
        bool Accepts(LocalTownPoint point) => maps.All(map => AcceptsRoomStreetPoint(map, level, character, point, relaxedQuestGates));
        var candidates = maps.SelectMany(map => RoomStreetPoints(map, source, level, character, referenceX, referenceY, relaxedQuestGates))
            .Distinct().OrderBy(Distance).Take(64).ToArray();
        foreach (var point in candidates)
        {
            if (Accepts(point))
                return point;
        }

        // Native integer coordinates have at most 32768 columns. Between two
        // X edges the active rectangles are constant; intersect their merged Y
        // intervals rather than multiplying rectangles across event phases.
        var rectangles = maps.Select(Rectangles).ToArray();
        if (rectangles.Any(rows => rows.Length == 0))
            return null;
        var edges = rectangles.SelectMany(rows => rows).SelectMany(rect => new[] { rect.X, rect.X + rect.Width + 1 })
            .Distinct().Order().ToArray();
        int work = 1_000_000;
        LocalTownPoint? best = null;
        long bestDistance = long.MaxValue;
        for (int at = 0; at + 1 < edges.Length; at++)
        {
            int x = edges[at] + (edges[at + 1] - edges[at] - 1) / 2;
            List<(int Start, int End)>? common = null;
            foreach (var rows in rectangles)
            {
                var active = new List<(int Start, int End)>();
                foreach (var rect in rows)
                {
                    if (--work < 0)
                        return ConfirmedBest();
                    if (x >= rect.X && x <= rect.X + rect.Width)
                        active.Add((rect.Y, rect.Y + rect.Height));
                }
                var merged = MergeIntervals(active);
                common = common is null ? merged : IntersectIntervals(common, merged, ref work);
                if (work < 0)
                    return ConfirmedBest();
                if (common.Count == 0)
                    break;
            }
            foreach (var (start, end) in common!)
            {
                var point = new LocalTownPoint(source.Town, source.Area, (ushort)x, (ushort)(start + (end - start) / 2), 5);
                long distance = Distance(point);
                if (distance < bestDistance)
                {
                    best = point;
                    bestDistance = distance;
                }
            }
        }
        return ConfirmedBest();

        LocalTownPoint? ConfirmedBest() => best is { } result && Accepts(result) ? result : null;

        (int X, int Y, int Width, int Height)[] Rectangles(Map map)
        {
            var qualified = map.RoomDoors.Where(door => door.Allows(level, character, relaxedQuestGates))
                .DistinctBy(door => (door.X, door.Y, door.Width, door.Height)).ToArray();
            var markers = qualified.Where(door => door.Marker && RoomStreetStanding(map, level, character, door.X, door.Y, relaxedQuestGates)).ToArray();
            return (markers.Length == 0 ? qualified.Where(door => door.Door) : markers)
                .Select(door => Intersection((door.X, door.Y, door.Width, door.Height), (0, 0, short.MaxValue, short.MaxValue)))
                .Where(rect => rect is not null).Select(rect => rect!.Value).Distinct().ToArray();
        }
    }

    private static List<(int Start, int End)> MergeIntervals(List<(int Start, int End)> intervals)
    {
        intervals.Sort(static (left, right) => left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.End.CompareTo(right.End));
        var result = new List<(int Start, int End)>();
        foreach (var interval in intervals)
        {
            if (result.Count == 0 || interval.Start > result[^1].End + 1)
                result.Add(interval);
            else
                result[^1] = (result[^1].Start, Math.Max(result[^1].End, interval.End));
        }
        return result;
    }

    private static List<(int Start, int End)> IntersectIntervals(List<(int Start, int End)> left,
        List<(int Start, int End)> right, ref int work)
    {
        var result = new List<(int Start, int End)>();
        int a = 0, b = 0;
        while (a < left.Count && b < right.Count)
        {
            if (--work < 0)
                return [];
            int start = Math.Max(left[a].Start, right[b].Start), end = Math.Min(left[a].End, right[b].End);
            if (start <= end)
                result.Add((start, end));
            if (left[a].End < right[b].End)
                a++;
            else
                b++;
        }
        return result;
    }

    private static (int X, int Y, int Width, int Height)? Intersection(
        (int X, int Y, int Width, int Height) left, (int X, int Y, int Width, int Height) right)
    {
        long x = Math.Max(left.X, right.X), y = Math.Max(left.Y, right.Y);
        long endX = Math.Min((long)left.X + left.Width, (long)right.X + right.Width);
        long endY = Math.Min((long)left.Y + left.Height, (long)right.Y + right.Height);
        return x > endX || y > endY ? null : ((int)x, (int)y, checked((int)(endX - x)), checked((int)(endY - y)));
    }
}

using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private static LocalTownPoint? StreetPoint(Snapshot snapshot, Area street, byte level, LocalCharacter? character,
        ushort referenceX, ushort referenceY, bool relaxedQuestGates = false)
    {
        bool areaAllowed = street.Permission.Allows(level, character, relaxedQuestGates)
            || PositionInOccupiedOffQuestArea(snapshot, street.Key, level, referenceX, referenceY, character, relaxedQuestGates);
        if (!IsReturnDistrict(street.Key) || !areaAllowed
            || !PhaseExempt(street.Key) && snapshot.Phases[street.Key.Town].Any(rule => rule.Kind is not
                ("completed quest" or "by event" or "depend townarea event")))
            return null;
        var maps = new List<Map>();
        foreach (string path in EffectiveMaps(snapshot, street, character))
        {
            if (!snapshot.Maps.TryGetValue(path, out var map) || map.RoomDoors.IsEmpty
                || !map.Routes.TryGetValue(Home, out var road) || !road.Allows(level, character, relaxedQuestGates))
                return null;
            maps.Add(map);
        }
        return SharedRoomStreetPoint(maps, street.Key, level, character, referenceX, referenceY, relaxedQuestGates);
    }

    private static bool ValidOrigin(Snapshot snapshot, LocalTownPoint point, byte level, LocalCharacter? character, bool relaxedQuestGates = false) =>
        point.Direction <= 7 && new AreaKey(point.Town, point.Area) != Home
        && Position(snapshot, new(point.Town, point.Area), level, point.X, point.Y, character, relaxedQuestGates);

    private static bool IsClosedOffQuestOrigin(Snapshot snapshot, LocalTownPoint point, byte level, LocalCharacter? character, bool relaxedQuestGates)
    {
        if (!relaxedQuestGates || character is null || point.Direction > 7 || point.X > short.MaxValue || point.Y > short.MaxValue)
            return false;
        var key = new AreaKey(point.Town, point.Area);
        return key != Home && snapshot.Areas.TryGetValue(key, out var area)
            && !area.Permission.Except.IsEmpty
            && (area.Permission with { Except = [] }).Allows(level, character, relaxedQuestGates)
            && EffectiveMaps(snapshot, area, character).All(path => snapshot.Maps.ContainsKey(path));
    }

    private static LocalTownPoint? DistrictPoint(Snapshot snapshot, LocalTownPoint origin, LocalTownPoint? previous,
        byte level, LocalCharacter? character, bool relaxedQuestGates = false)
    {
        var key = new AreaKey(origin.Town, origin.Area);
        if (!IsReturnDistrict(key) || !ValidOrigin(snapshot, origin, level, character, relaxedQuestGates))
            return null;
        // On the airship the qualified captain's menu takes the place of a physical street door.
        if (HasActiveAirshipRoomMenu(snapshot, key, character, relaxedQuestGates))
            return origin;
        if (!snapshot.RoomStreets.TryGetValue(origin.Town, out var streets))
            return null;

        var exact = StreetPoint(snapshot, snapshot.Areas[key], level, character, origin.X, origin.Y, relaxedQuestGates);
        if (exact is not null)
            return exact;
        ushort? previousArea = null;
        if (previous is not null && previous.Town == key.Town && previous.Area != key.Area
            && ValidOrigin(snapshot, previous, level, character, relaxedQuestGates))
        {
            previousArea = previous.Area;
            var remembered = StreetPoint(snapshot, snapshot.Areas[new(previous.Town, previous.Area)], level, character,
                previous.X, previous.Y, relaxedQuestGates);
            if (remembered is not null)
                return remembered;
        }
        foreach (var street in streets)
            if (street.Key.Area != key.Area && street.Key.Area != previousArea
                && StreetPoint(snapshot, street, level, character, 0, 0, relaxedQuestGates) is { } other)
                return other;
        return null;
    }

    private static LocalTownPoint? DefaultExit(Snapshot snapshot, byte level, LocalCharacter? character, bool relaxedQuestGates = false) =>
        snapshot.Maps[snapshot.Areas[Home].Path].Routes[Outdoor].Allows(level, character, relaxedQuestGates)
            ? StreetPoint(snapshot, snapshot.Areas[Outdoor], level, character, 0, 0, relaxedQuestGates) : null;

    private static LocalTownPoint? RememberedExit(Snapshot snapshot, LocalTownPoint? saved, byte level, LocalCharacter? character, bool relaxedQuestGates = false)
    {
        if (saved is not null)
        {
            if (!ValidOrigin(snapshot, saved, level, character, relaxedQuestGates))
                return IsClosedOffQuestOrigin(snapshot, saved, level, character, relaxedQuestGates)
                    ? DefaultExit(snapshot, level, character, relaxedQuestGates)
                    : null;
            if (DistrictPoint(snapshot, saved, null, level, character, relaxedQuestGates) is { } street)
                return street;
        }
        return DefaultExit(snapshot, level, character, relaxedQuestGates);
    }

    public LocalTownPoint? RoomReturnPoint(LocalCharacter character)
    {
        var snapshot = Current();
        var origin = LocalTownRules.Point(character);
        var saved = character.RoomReturnPoint;
        if (IsReturnDistrict(new(origin.Town, origin.Area)))
        {
            if (!ValidOrigin(snapshot, origin, character.Level, character, RelaxedClient110QuestGates))
                return saved is not null && !ValidOrigin(snapshot, saved, character.Level, character, RelaxedClient110QuestGates)
                    && IsClosedOffQuestOrigin(snapshot, saved, character.Level, character, RelaxedClient110QuestGates)
                    ? DefaultExit(snapshot, character.Level, character, RelaxedClient110QuestGates)
                    : saved;
            if (DistrictPoint(snapshot, origin, saved, character.Level, character, RelaxedClient110QuestGates) is { } street)
                return street;
        }
        // Keep a corrupt complete tuple visible to the existing selection/exit rejection paths.
        if (saved is not null && !ValidOrigin(snapshot, saved, character.Level, character, RelaxedClient110QuestGates)
            && !IsClosedOffQuestOrigin(snapshot, saved, character.Level, character, RelaxedClient110QuestGates))
            return saved;
        return RememberedExit(snapshot, saved, character.Level, character, RelaxedClient110QuestGates);
    }

    public LocalTownPoint? RoomReturnAfterTravel(LocalCharacter character, LocalTownPoint destination)
    {
        var saved = character.RoomReturnPoint;
        if (new AreaKey(destination.Town, destination.Area) == Home)
            return RecordsRoomReturnFrom(character.Town, character.Area) ? RoomReturnPoint(character) : saved;
        var snapshot = Current();
        var arrival = DistrictPoint(snapshot, destination, saved, character.Level, character, RelaxedClient110QuestGates);
        if (arrival is not null)
            return arrival;
        return DistrictPoint(snapshot, LocalTownRules.Point(character), saved, character.Level, character, RelaxedClient110QuestGates) ?? saved;
    }
}

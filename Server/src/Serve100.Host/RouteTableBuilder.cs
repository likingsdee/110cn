using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Explicit route-table builder that enforces unique ownership by default, requires explicit declarations
/// for route replacements, and makes decorator wrapping order readable and verifiable.
/// </summary>
internal sealed class RouteTableBuilder
{
    private readonly Dictionary<RouteKey, (IFrameHandler Handler, string Owner)> _entries = [];
    private readonly List<RouteKey> _order = [];

    public static RouteKey GameKey(ushort opcode)
        => new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode);

    public bool Contains(RouteKey key) => _entries.ContainsKey(key);

    public void AddUnique(RouteKey key, IFrameHandler handler, string owner)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (_entries.TryGetValue(key, out var existing))
        {
            throw new InvalidOperationException(
                $"Duplicate route {key}: already owned by '{existing.Owner}', cannot add from '{owner}'.");
        }

        _entries[key] = (handler, owner);
        _order.Add(key);
    }

    public void AddRangeUnique(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> routes, string owner)
    {
        ArgumentNullException.ThrowIfNull(routes);
        foreach (var route in routes)
            AddUnique(route.Key, route.Value, owner);
    }

    public void Replace(RouteKey key, IFrameHandler handler, string newOwner, string expectedPreviousOwner)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!_entries.TryGetValue(key, out var existing))
        {
            throw new InvalidOperationException(
                $"Cannot replace route {key} from '{newOwner}': expected previous owner '{expectedPreviousOwner}', but route is not registered.");
        }

        if (!string.Equals(existing.Owner, expectedPreviousOwner, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot replace route {key} from '{newOwner}': expected previous owner '{expectedPreviousOwner}', actual owner '{existing.Owner}'.");
        }

        _entries[key] = (handler, newOwner);
    }

    public void Wrap(RouteKey key, Func<IFrameHandler, IFrameHandler> decorator)
    {
        ArgumentNullException.ThrowIfNull(decorator);
        if (!_entries.TryGetValue(key, out var existing))
            throw new InvalidOperationException($"Cannot wrap unregistered route {key}.");

        _entries[key] = (decorator(existing.Handler), existing.Owner);
    }

    public void WrapIfPresent(RouteKey key, Func<IFrameHandler, IFrameHandler> decorator)
    {
        ArgumentNullException.ThrowIfNull(decorator);
        if (_entries.TryGetValue(key, out var existing))
            _entries[key] = (decorator(existing.Handler), existing.Owner);
    }

    public void WrapOrAdd(RouteKey key, Func<IFrameHandler?, IFrameHandler> factory, string owner)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_entries.TryGetValue(key, out var existing))
        {
            _entries[key] = (factory(existing.Handler), existing.Owner);
            return;
        }

        _entries[key] = (factory(null), owner);
        _order.Add(key);
    }

    public void WrapManyGame(IEnumerable<ushort> opcodes, Func<IFrameHandler, IFrameHandler> decorator)
    {
        ArgumentNullException.ThrowIfNull(opcodes);
        ArgumentNullException.ThrowIfNull(decorator);
        foreach (ushort opcode in opcodes)
            WrapIfPresent(GameKey(opcode), decorator);
    }

    public void ApplyAdapter(
        Func<IEnumerable<KeyValuePair<RouteKey, IFrameHandler>>, IEnumerable<KeyValuePair<RouteKey, IFrameHandler>>> adapter,
        string owner)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        var previousOwners = _entries.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Owner);
        var transformed = adapter(Build()).ToArray();

        _entries.Clear();
        _order.Clear();
        foreach (var route in transformed)
        {
            string resolvedOwner = previousOwners.TryGetValue(route.Key, out var prior) ? prior : owner;
            AddUnique(route.Key, route.Value, resolvedOwner);
        }
    }

    public IReadOnlyList<KeyValuePair<RouteKey, IFrameHandler>> Build()
    {
        var result = new List<KeyValuePair<RouteKey, IFrameHandler>>(_order.Count);
        for (int i = 0; i < _order.Count; i++)
        {
            var key = _order[i];
            result.Add(new(key, _entries[key].Handler));
        }

        return result;
    }
}

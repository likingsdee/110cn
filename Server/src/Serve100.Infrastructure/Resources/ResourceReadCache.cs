using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Serve100.Tests")]

namespace Serve100.Infrastructure.Resources;

internal readonly record struct ResourceReadCacheInfo(long Loads, long Hits, int Entries, long Size, int Loading, int Waiting, bool Closed);

// Adapted from Serve100 fd59e68, Server/Serve100/GameWorld/ResourceReadCache.cs.
// Only metadata and admission use the lock; callers share one in-flight result per key.
internal sealed class ResourceReadCache<TKey, TValue> : IDisposable where TKey : notnull
{
    private sealed class Flight { public Lazy<TValue> Result = null!; }
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, long Size)>> _entries;
    private readonly Dictionary<TKey, Flight> _flights;
    private readonly LinkedList<(TKey Key, TValue Value, long Size)> _lru = new();
    private readonly long _budget, _maximumItem;
    private readonly int _maximumEntries, _maximumLoads;
    private readonly Func<TValue, long> _measure;
    private long _retained, _loads, _hits;
    private int _waiting;
    private bool _closed;

    public ResourceReadCache(long budget, int maximumEntries, int maximumLoads,
        Func<TValue, long> measure, long? maximumItem = null, IEqualityComparer<TKey>? comparer = null)
    {
        if (budget < 0 || maximumEntries < 1 || maximumLoads < 1 || maximumItem < 0)
            throw new ArgumentOutOfRangeException(nameof(budget));
        ArgumentNullException.ThrowIfNull(measure);
        _budget = budget;
        _maximumEntries = maximumEntries;
        _maximumLoads = maximumLoads;
        _measure = measure;
        _maximumItem = Math.Min(budget, maximumItem ?? budget);
        _entries = new(comparer);
        _flights = new(comparer);
    }

    public ResourceReadCacheInfo Info
    {
        get { lock (_gate) return new(_loads, _hits, _entries.Count, _retained, _flights.Count, _waiting, _closed); }
    }

    public TValue Get(TKey key, Func<TValue> load)
    {
        Flight flight;
        lock (_gate)
        {
            while (true)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                if (_entries.TryGetValue(key, out var entry))
                {
                    _lru.Remove(entry);
                    _lru.AddLast(entry);
                    _hits++;
                    return entry.Value.Value;
                }
                if (_flights.TryGetValue(key, out flight!)) { _hits++; break; }
                if (_flights.Count < _maximumLoads)
                {
                    flight = new Flight();
                    flight.Result = new(() => Load(key, flight, load), LazyThreadSafetyMode.ExecutionAndPublication);
                    _flights.Add(key, flight);
                    break;
                }
                _waiting++;
                try { Monitor.Wait(_gate); }
                finally { _waiting--; }
            }
        }
        return flight.Result.Value;
    }

    private TValue Load(TKey key, Flight flight, Func<TValue> load)
    {
        try
        {
            lock (_gate) { ObjectDisposedException.ThrowIf(_closed, this); _loads++; }
            TValue value = load();
            long size = _measure(value);
            if (size < 0) throw new InvalidDataException("Resource cache size cannot be negative");
            lock (_gate)
            {
                if (!_closed && _budget > 0 && size <= _maximumItem)
                {
                    while (size > _budget - _retained || _entries.Count >= _maximumEntries)
                    {
                        var oldest = _lru.First!;
                        _retained -= oldest.Value.Size;
                        _entries.Remove(oldest.Value.Key);
                        _lru.RemoveFirst();
                    }
                    _entries.Add(key, _lru.AddLast((key, value, size)));
                    _retained += size;
                }
            }
            return value;
        }
        finally
        {
            lock (_gate)
            {
                if (_flights.TryGetValue(key, out var current) && ReferenceEquals(current, flight)) _flights.Remove(key);
                Monitor.PulseAll(_gate);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            Monitor.PulseAll(_gate);
            while (_flights.Count != 0) Monitor.Wait(_gate);
            _entries.Clear();
            _lru.Clear();
            _retained = 0;
        }
    }
}

// Small budgets and controlled pauses let synthetic tests exercise the actual adapter.
// Production uses Default and never installs callbacks or background loading tasks.
internal sealed record ResourceCacheSettings(long TextCharacters = 4 * 1024 * 1024, int TextEntries = 4096,
    int TextLoads = 8, long MaximumTextCharacters = 1024 * 1024,
    long ChunkBytes = 32L * 1024 * 1024, int ChunkEntries = 4096, int ChunkLoads = 2)
{
    internal static ResourceCacheSettings Default { get; } = new();
}

internal sealed record ResourceLoadObserver(Action<int>? Text = null, Action<int>? Chunk = null, Action? Opening = null);
internal readonly record struct ResourceProviderCacheInfo(ResourceReadCacheInfo Text, ResourceReadCacheInfo Chunk,
    int Readers, bool Closing, bool Closed);

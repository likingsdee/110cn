using System.Text.Json;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Independent of the gameplay-profile memo. Keys are the complete current
    // SQL text and its parsed type; no owner, validation or commit is memoized.
    // Both asset types contain only immutable values/records. Their nested
    // qualification jobs are an ImmutableArray of value types, not mutable rows.
    private const int AssetJsonEntryLimit = 8192;
    private const int AssetJsonCharacterLimit = 32 * 1024;
    private const int AssetJsonTotalCharacterLimit = 8 * 1024 * 1024;
    private sealed record AssetJsonMemo(Type Type, string Json, object Value);
    private readonly object _assetJsonGate = new();
    private readonly Dictionary<(Type Type, string Json), LinkedListNode<AssetJsonMemo>> _assetJson = new();
    private readonly LinkedList<AssetJsonMemo> _assetJsonLru = new();
    private int _assetJsonCharacters;

    private T ReadAssetJson<T>(string json, string absentMessage) where T : class
    {
        var key = (typeof(T), json);
        lock (_assetJsonGate)
        {
            if (_assetJson.TryGetValue(key, out var cached))
            {
                _assetJsonLru.Remove(cached);
                _assetJsonLru.AddLast(cached);
                return (T)cached.Value.Value;
            }
        }
        var parsed = JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException(absentMessage);
        if (json.Length > AssetJsonCharacterLimit)
            return parsed;
        lock (_assetJsonGate)
        {
            // Another read may finish parsing the same document concurrently.
            // Reuse its immutable value and keep one source-budget charge.
            if (_assetJson.TryGetValue(key, out var cached))
            {
                _assetJsonLru.Remove(cached);
                _assetJsonLru.AddLast(cached);
                return (T)cached.Value.Value;
            }
            while (_assetJsonLru.First is { } oldest &&
                (_assetJson.Count >= AssetJsonEntryLimit ||
                 _assetJsonCharacters + json.Length > AssetJsonTotalCharacterLimit))
            {
                _assetJson.Remove((oldest.Value.Type, oldest.Value.Json));
                _assetJsonLru.RemoveFirst();
                _assetJsonCharacters -= oldest.Value.Json.Length;
            }
            _assetJson.Add(key, _assetJsonLru.AddLast(new AssetJsonMemo(typeof(T), json, parsed)));
            _assetJsonCharacters += json.Length;
        }
        return parsed;
    }
}

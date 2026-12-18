using System.Collections.Frozen;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed record GmWebItem(uint ItemId, string Name, string Kind, string Tag, int Level, int Rarity, string Path)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int StackLimit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubType { get; init; }
}

public sealed record GmWebCategorySummary(string Key, string Kind, int Total, int Real);
public sealed record GmWebCatalogCategories(GmWebCategorySummary[] Tags, GmWebCategorySummary[] WeaponSubs);

/// <summary>Search metadata only. The live server remains the authority for creating an item.</summary>
public sealed partial class GmWebCatalog
{
    private GmWebItem[] _items = [];
    private FrozenDictionary<uint, GmWebItem> _byId = FrozenDictionary<uint, GmWebItem>.Empty;
    private GmWebCatalogCategories _categories = new([], []);
    private int _loaded;
    private volatile bool _ready;
    private volatile string? _error;
    public int Loaded => Volatile.Read(ref _loaded);
    public bool Ready => _ready;
    public string? Error => _error;
    public IReadOnlyList<GmWebItem> Items => _items;
    public GmWebCatalogCategories Categories => _categories;
    public GmWebItem? FindById(uint itemId) => _byId.TryGetValue(itemId, out var row) ? row : null;
    public GmWebItem? FindItem(uint itemId) => FindById(itemId);

    public static string? ResolveSubType(GmWebItem item)
        => string.IsNullOrWhiteSpace(item.SubType) ? InferSubType(item.Kind, item.Tag, item.Path) : item.SubType;

    public static int ResolveStackLimit(GmWebItem item)
        => item.StackLimit > 0 ? item.StackLimit : (item.Kind == "equipment" ? 1 : 0);

    private void IndexItems(GmWebItem[] raw)
    {
        var map = new Dictionary<uint, GmWebItem>(raw.Length);
        var tagCounts = new Dictionary<(string Kind, string Tag), (int Total, int Real)>();
        var subCounts = new Dictionary<string, (int Total, int Real)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < raw.Length; i++)
        {
            var item = raw[i];
            string? sub = ResolveSubType(item);
            map[item.ItemId] = item;
            bool real = !IsPlaceholder(item);
            var key = (item.Kind, item.Tag);
            tagCounts.TryGetValue(key, out var tc);
            tagCounts[key] = (tc.Total + 1, tc.Real + (real ? 1 : 0));
            if (!string.IsNullOrEmpty(sub))
            {
                subCounts.TryGetValue(sub, out var sc);
                subCounts[sub] = (sc.Total + 1, sc.Real + (real ? 1 : 0));
            }
        }
        _items = raw;
        _byId = map.ToFrozenDictionary();
        _categories = new(
            tagCounts.OrderByDescending(p => p.Value.Real).ThenBy(p => p.Key.Tag, StringComparer.Ordinal)
                .Select(p => new GmWebCategorySummary(p.Key.Tag, p.Key.Kind, p.Value.Total, p.Value.Real)).ToArray(),
            subCounts.OrderByDescending(p => p.Value.Real).ThenBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new GmWebCategorySummary(p.Key, "equipment", p.Value.Total, p.Value.Real)).ToArray());
    }

    public static string? InferSubType(string kind, string tag, string path)
    {
        if (kind != "equipment" || string.IsNullOrWhiteSpace(path)) return null;
        string normalized = path.Replace('\\', '/');
        int idx = normalized.IndexOf("/weapon/", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string tail = normalized[(idx + 8)..];
            int slash = tail.IndexOf('/');
            if (slash > 0) return tail[..slash].ToLowerInvariant();
        }
        if (normalized.StartsWith("weapon/", StringComparison.OrdinalIgnoreCase))
        {
            string tail = normalized[7..];
            int slash = tail.IndexOf('/');
            if (slash > 0) return tail[..slash].ToLowerInvariant();
        }
        return null;
    }

    public static bool IsPlaceholder(GmWebItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Name)) return true;
        string name = item.Name.Trim();
        if (name.Equals(item.Path, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.EndsWith(".equ", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".stk", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("name_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("chn_name_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("dummy", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("test_", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public async Task LoadAsync(string pvf, string? profile, string pvfSha256, CancellationToken token,
        string? cachePath = null, bool includeWeiyang = false, ResourceBudgetPolicy? budgetPolicy = null)
    {
        try
        {
            if (cachePath is not null)
            {
                await LoadCacheAsync(cachePath, pvf, profile, pvfSha256, token);
                return;
            }
            await Task.Run(() =>
            {
                using var resources = new PvfResourceProvider(pvf, profile, sourceSha256: pvfSha256, stableSource: true, budgetPolicy: budgetPolicy);
                int maxScriptBytes = Math.Max(budgetPolicy?.MaxScriptBytes ?? ResourceBudgetPolicy.Default100MaxScriptBytes, 1024 * 1024);
                var items = new List<GmWebItem>();
                foreach (string kind in new[] { "equipment", "stackable" })
                foreach (var entry in resources.ReadCommerceIndex(kind).Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Key <= 2 || entry.Key > uint.MaxValue) continue;
                    GmWebItem item;
                    try
                    {
                        var text = resources.ReadText(entry.Value, maxScriptBytes);
                        item = Parse((uint)entry.Key, kind, entry.Value, text);
                        item = item with { Name = resources.LocalizedText(item.Name) };
                    }
                    catch (Exception error) when (error is FileNotFoundException or InvalidDataException)
                    {
                        // Retired or malformed list entries stay searchable by ID/path without aborting the entire 110CN index.
                        item = new((uint)entry.Key, entry.Value, kind, kind, 0, 0, entry.Value);
                    }
                    items.Add(item);
                    Interlocked.Increment(ref _loaded);
                }
                IndexItems(items.OrderBy(row => row.ItemId).ToArray());
                if (includeWeiyang)
                {
                    _weiyang = BuildWeiyang(resources, _items, token);
                    ValidateWeiyang(_weiyang, _items);
                }
                _ready = true;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _error = error.Message; }
    }
    public static GmWebItem Parse(uint id, string kind, string path, string text)
    {
        string Field(string key) => Regex.Match(text, @"(?m)^\s*\[" + Regex.Escape(key) + @"\]\s*\r?\n([^\r\n]*)", RegexOptions.CultureInvariant).Groups[1].Value.Trim();
        int Number(string key) => int.TryParse(Field(key), out int value) ? value : 0;
        string name = Field("name").Trim('`');
        string tag = Field(kind == "equipment" ? "equipment type" : "stackable type");
        var match = Regex.Match(tag, @"`\[([^\]]+)\]`");
        string resolvedTag = match.Success ? match.Groups[1].Value : kind;
        int stackLimit = kind == "equipment" ? 1 : Math.Max(1, Number("stack limit"));
        return new(id, string.IsNullOrWhiteSpace(name) ? path : name, kind,
            resolvedTag, Number("minimum level"), Number("rarity"), path)
        {
            StackLimit = stackLimit,
            SubType = InferSubType(kind, resolvedTag, path)
        };
    }
}

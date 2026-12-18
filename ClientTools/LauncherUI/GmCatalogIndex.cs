using System.Globalization;
using System.Text;

namespace S9A1.LauncherUI;

internal sealed record GmCatalogItem(uint Id, string Kind, string Group, string Path, string Name);
internal sealed record GmSearchResult(int Total, GmCatalogItem[] Items);

internal sealed class GmCatalogIndex
{
    private readonly GmCatalogItem[] items;
    private readonly string[] searchable;
    private readonly string[] names;
    private readonly Dictionary<char, List<int>> postings = [];
    private readonly HashSet<uint> ids;
    public GmCatalogIndex(IEnumerable<GmCatalogItem> source, CancellationToken cancellationToken = default)
    {
        items = source.ToArray();
        if (items.Length > 600_000 || items.Sum(i => (long)i.Name.Length + i.Path.Length) > 64L * 1024 * 1024)
            throw new InvalidDataException("物品搜索索引超过容量，请检查 PVF。");
        ids = items.Select(i => i.Id).ToHashSet();
        names = items.Select(i => Normalize(i.Name)).ToArray();
        searchable = items.Select(i => Normalize($"{i.Name}\n{i.Id.ToString(CultureInfo.InvariantCulture)}\n{i.Path}")).ToArray();
        for (int i = 0; i < searchable.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (char c in searchable[i].Distinct())
            {
                if (!postings.TryGetValue(c, out var rows)) postings[c] = rows = [];
                rows.Add(i);
            }
        }
    }
    public bool Contains(uint id) => ids.Contains(id);
    public GmSearchResult Search(string query, string category, int limit = 200)
    {
        string[] words = Normalize(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<int> candidates = Enumerable.Range(0, items.Length);
        List<int>? smallest = null;
        foreach (char c in words.SelectMany(w => w).Distinct())
        {
            if (!postings.TryGetValue(c, out var rows)) return new(0, []);
            if (smallest is null || rows.Count < smallest.Count) smallest = rows;
        }
        if (smallest is not null) candidates = smallest;
        string exact = Normalize(query.Trim());
        var matches = candidates.Where(i => (category is "" or "all" || items[i].Kind == category)
            && words.All(w => searchable[i].Contains(w, StringComparison.Ordinal))).ToArray();
        var selected = matches.OrderBy(i => names[i] == exact ? 0
                : names[i].StartsWith(exact, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(i => items[i].Id).Take(limit).Select(i => items[i]).ToArray();
        return new(matches.Length, selected);
    }
    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}

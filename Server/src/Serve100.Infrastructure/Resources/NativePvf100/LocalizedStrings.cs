#nullable disable
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources.NativePvf100.NativePvf100;

// Adapted from DNF-100CN-PVF/Tool/PvfTool/LocalizedStrings.cs. Resolution is
// display-only: the original PVF and its type-8 token bytes are never rewritten.
internal static class LocalizedStrings
{
    private sealed class Cache
    {
        internal readonly object Sync = new();
        internal readonly Dictionary<int, string> Paths = [];
        internal readonly Dictionary<int, Dictionary<string, string>> Tables = [];
    }
    private static readonly ConditionalWeakTable<PvfArchive, Cache> Caches = new();
    private static readonly Regex Reference = new(@"^<(?<id>\d+)::(?<key>[^>]+)>$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string Resolve(PvfArchive archive, string value)
    {
        var match = Reference.Match(value.Trim());
        if (!match.Success) return value;
        int id = int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture);
        string key = match.Groups["key"].Value;
        var cache = Caches.GetOrCreateValue(archive);
        lock (cache.Sync)
        {
            if (!cache.Tables.TryGetValue(id, out var table))
            {
                string path = ResolveTablePath(archive, id, cache);
                int index = archive.Find(path);
                string text = archive.DecodeText(archive.ReadRaw(index), archive.Items[index].DataType).Replace("\r\n", "\n").Replace('\r', '\n');
                if (string.IsNullOrEmpty(text)) throw new InvalidDataException("PVF localization table is unreadable: " + path);
                table = new(StringComparer.Ordinal);
                foreach (string line in text.Split('\n'))
                {
                    if (line.StartsWith("//", StringComparison.Ordinal)) continue;
                    int delimiter = line.IndexOf('>'); if (delimiter <= 0) continue;
                    string tableKey = line[..delimiter].Trim().Trim('\uFEFF');
                    string tableValue = line[(delimiter + 1)..].TrimEnd('\0').Replace("\\n", "\n");
                    if (!table.TryAdd(tableKey, tableValue) && table[tableKey] != tableValue)
                        throw new InvalidDataException($"Conflicting localization key {tableKey}: {path}");
                }
                cache.Tables[id] = table;
            }
            return table.TryGetValue(key, out string result) ? result : value;
        }
    }

    private static string ResolveTablePath(PvfArchive archive, int id, Cache cache)
    {
        if (cache.Paths.TryGetValue(id, out string known)) return known;
        foreach (string registryPath in new[] { "list/n_string.lst", "n_string.lst", "string/string.lst", "string.lst", "strings.lst" })
        {
            int registry = archive.Find(registryPath); if (registry < 0 || archive.Items[registry].DataType != 1) continue;
            byte[] raw = archive.ReadRaw(registry);
            for (int p = 0; p + 5 < raw.Length; p += 5)
            {
                if (raw[p] != 0 || Value(raw, p) != id || raw[p + 5] is not (6 or 8)) continue;
                string candidate = archive.ResolveString(Value(raw, p + 5)).Replace('\\', '/');
                if (archive.Find(candidate) < 0)
                {
                    int slash = registryPath.LastIndexOf('/');
                    candidate = (slash < 0 ? "" : registryPath[..(slash + 1)]) + candidate;
                }
                candidate = candidate.TrimStart('/');
                if (archive.Find(candidate) >= 0) { cache.Paths[id] = candidate; return candidate; }
            }
        }
        throw new InvalidDataException($"Missing PVF localization registry {id}.");
    }
    private static int Value(byte[] raw, int p) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p + 1, 4));
}

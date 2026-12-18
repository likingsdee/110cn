using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

public sealed record GmCatalogItem(uint Id, string Kind, string Group, string Path, string Name);
public sealed record GmCatalogResult(string Sha256, bool CacheHit, GmCatalogItem[] Items, int UnnamedCount);

/// <summary>A replaceable, read-only resource projection. Character and mailbox state never enter this cache.</summary>
public static class GmItemCatalog
{
    private const int MaximumItems = 600_000;
    private const long MaximumFileBytes = 256L * 1024 * 1024, MaximumCharacters = 64L * 1024 * 1024;
    private sealed record Snapshot(int Version, string Source, string Profile, Guid Parser, GmCatalogItem[] Items);

    public static async Task<GmCatalogResult> LoadAsync(string pvf, string? profile, string cachePath,
        CancellationToken cancellationToken = default, ResourceBudgetPolicy? budgetPolicy = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
        // One writer per cache. Readers never see partially written JSON; keep only the current PVF index.
        using var lease = new FileStream(cachePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var source = new FileStream(pvf, FileMode.Open, FileAccess.Read, FileShare.Read);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
        using var profileSource = profile is null ? null : new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read);
        string profileHash = profileSource is null ? "" : Convert.ToHexString(await SHA256.HashDataAsync(profileSource, cancellationToken));
        Guid parser = typeof(PvfResourceProvider).Module.ModuleVersionId;
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length <= MaximumFileBytes)
        {
            try
            {
                await using var input = File.OpenRead(cachePath);
                var saved = await JsonSerializer.DeserializeAsync<Snapshot>(input, cancellationToken: cancellationToken);
                if (saved is { Version: 1, Items: { Length: > 0 and <= MaximumItems } } && saved.Source == hash && saved.Profile == profileHash
                    && saved.Parser == parser && saved.Items.All(i => i is not null && i.Name is not null
                        && i.Name.Length <= 4096 && i.Path is { Length: <= 2048 } && i.Group is not null && i.Kind is "equipment" or "stackable")
                    && saved.Items.Sum(i => (long)i.Name.Length + i.Path.Length) <= MaximumCharacters)
                    return new(hash, true, saved.Items, saved.Items.Count(i => i.Name.Length == 0));
            }
            catch (JsonException) { /* A damaged disposable cache is rebuilt from the PVF. */ }
        }

        using var resources = new PvfResourceProvider(pvf, profile, budgetPolicy: budgetPolicy);
        int maxScriptBytes = Math.Max(budgetPolicy?.MaxScriptBytes ?? ResourceBudgetPolicy.Default100MaxScriptBytes, 1024 * 1024);
        var rows = new List<GmCatalogItem>();
        long characters = 0;
        foreach (string kind in new[] { "equipment", "stackable" })
        foreach (var entry in resources.ReadCommerceIndex(kind).Entries.OrderBy(e => e.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rows.Count >= MaximumItems || entry.Value.Length > 2048)
                throw new InvalidDataException("GM item index exceeds its resource capacity");
            string name = "";
            try
            {
                string raw = new GiftResourceScript(resources.ReadText(entry.Value, maxScriptBytes)).Section("name").Trim();
                if (raw.Length >= 2 && raw[0] == '`' && raw[^1] == '`') raw = raw[1..^1];
                name = resources.LocalizedText(raw).Trim();
                if (name.StartsWith('<') && name.Contains("::", StringComparison.Ordinal)) name = "";
                if (name.Length > 4096) name = "";
            }
            catch (FileNotFoundException) { /* Retired list entries remain searchable by ID/path. */ }
            catch (InvalidDataException) { /* Unsupported names do not prevent other items being searched. */ }
            characters += name.Length + entry.Value.Length;
            if (characters > MaximumCharacters) throw new InvalidDataException("GM item index text exceeds its resource capacity");
            rows.Add(new(checked((uint)entry.Key), kind, kind == "equipment" ? "装备" : "道具 / 材料", entry.Value, name));
        }
        var items = rows.OrderBy(i => i.Id).ThenBy(i => i.Kind, StringComparer.Ordinal).ToArray();
        string temporary = cachePath + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, new Snapshot(1, hash, profileHash, parser, items), cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(temporary).Length > MaximumFileBytes) throw new InvalidDataException("GM item index file exceeds its resource capacity");
            File.Move(temporary, cachePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(hash, false, items, items.Count(i => i.Name.Length == 0));
    }
}

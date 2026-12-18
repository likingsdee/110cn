using System.Text.Json;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

/// <summary>Builds a read-only client resource index for the launcher GM catalog.</summary>
internal static class GmClientIndexCommand
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private sealed record Catalog(string Version, DateTimeOffset GeneratedUtc, string ClientPath,
        PvfInfo Pvf, ImagePackInfo ImagePacks2, DatabaseInfo Database, GmCatalogItem[] Items, bool Ready);
    private sealed record PvfInfo(string Path, long Size, string Sha256, int EquipmentCount, int StackableCount, bool CacheHit, int UnnamedCount);
    private sealed record ImagePackInfo(int FileCount, long Bytes);
    private sealed record CharacterInfo(ushort Id, string Account, string Name, byte Level, byte Job);
    private sealed record DatabaseInfo(string Status, Guid? DatabaseId, CharacterInfo[] Characters);

    public static async Task<int> RunAsync(string[] args)
    {
        string? client = null, output = null, serverRoot = null;
        for (int at = 0; at < args.Length; at++)
        {
            string name = args[at];
            if (name == "--gm-index") continue;
            if (name is not ("--client" or "--output" or "--server-root") || at + 1 >= args.Length)
                throw new ArgumentException("GM index arguments require --client and --output, with optional --server-root");
            string value = args[++at];
            if (name == "--client") client ??= value;
            else if (name == "--output") output ??= value;
            else serverRoot ??= value;
        }
        if (string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(output))
            throw new ArgumentException("Missing --client or --output");
        client = Path.GetFullPath(client);
        output = Path.GetFullPath(output);
        string pvf = Path.Combine(client, "Script.pvf");
        string imageRoot = Path.Combine(client, "ImagePacks2");
        if (!File.Exists(pvf)) throw new FileNotFoundException("Script.pvf was not found", pvf);
        if (!Directory.Exists(imageRoot)) throw new DirectoryNotFoundException("ImagePacks2 was not found: " + imageRoot);

        bool serverRootSpecified = !string.IsNullOrWhiteSpace(serverRoot);
        string? configurationRoot = null;
        if (serverRootSpecified)
        {
            try { configurationRoot = Path.GetFullPath(serverRoot!); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { }
        }
        string? profile = null;
        ResourceBudgetPolicy? budgetPolicy = null;
        if (configurationRoot is not null)
        {
            try
            {
                using var effective = EffectiveConfiguration.Load(configurationRoot);
                budgetPolicy = effective.ResourceBudget;
                if (effective.ClientProfilePath is { } configuredProfile && File.Exists(configuredProfile))
                    profile = configuredProfile;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or IOException or InvalidOperationException or ArgumentException) { }
        }
        profile ??= new[]
        {
            Path.Combine(client, "Client110Profile.json"),
            Path.Combine(client, "Client100Profile.json"),
            configurationRoot is not null ? Path.Combine(configurationRoot, "Server", "Data", "Pvf", "Client110Profile.json") : "",
            configurationRoot is not null ? Path.Combine(configurationRoot, "Data", "Pvf", "Client110Profile.json") : "",
            configurationRoot is not null ? Path.Combine(configurationRoot, "Server", "Data", "Pvf", "Client100Profile.json") : "",
            configurationRoot is not null ? Path.Combine(configurationRoot, "Data", "Pvf", "Client100Profile.json") : ""
        }.FirstOrDefault(File.Exists);
        if (budgetPolicy is null && profile is not null && Path.GetFileName(profile).Contains("110", StringComparison.OrdinalIgnoreCase))
            budgetPolicy = ResourceBudgetPolicy.Client110;
        var indexed = await GmItemCatalog.LoadAsync(pvf, profile, Path.Combine(Path.GetDirectoryName(output)!, "item-index.json"), budgetPolicy: budgetPolicy);
        var items = indexed.Items;
        int equipment = items.Count(i => i.Kind == "equipment"), stackable = items.Count(i => i.Kind == "stackable");
        var imageFiles = Directory.EnumerateFiles(imageRoot, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".npk", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".im2", StringComparison.OrdinalIgnoreCase)).ToArray();
        var database = configurationRoot is null
            ? new DatabaseInfo(serverRootSpecified ? "unavailable" : "notConfigured", null, [])
            : await ReadDatabaseAsync(configurationRoot);
        var catalog = new Catalog("s7-gm-catalog-v3", DateTimeOffset.UtcNow, client,
            new(Path.GetFileName(pvf), new FileInfo(pvf).Length, indexed.Sha256, equipment, stackable, indexed.CacheHit, indexed.UnnamedCount),
            new(imageFiles.Length, imageFiles.Sum(path => new FileInfo(path).Length)),
            database, items, true);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temporary = output + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(catalog, new JsonSerializerOptions(Json) { WriteIndented = true }));
        File.Move(temporary, output, true);
        Console.WriteLine(JsonSerializer.Serialize(new { catalog.Version, catalog.ClientPath, Items = catalog.Items.Length, catalog.Ready }, Json));
        return 0;
    }

    private static async Task<DatabaseInfo> ReadDatabaseAsync(string root)
    {
        try
        {
            using var effective = EffectiveConfiguration.Load(root);
            if (!effective.Settings.GetSection("Storage").GetChildren().Any())
                return new("notConfigured", null, []);

            var configuration = MySqlRuntimeConfiguration.Load(effective.Settings);
            var directory = new MySqlCharacterDirectory(configuration.Factory, configuration.DatabaseId);
            var snapshot = await directory.ReadAsync(CancellationToken.None);
            return new(JsonNamingPolicy.CamelCase.ConvertName(snapshot.Status.ToString()), configuration.DatabaseId,
                snapshot.Characters.Select(row => new CharacterInfo(row.CharacterId, row.Account, row.Name, row.Level, row.Job)).ToArray());
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new("notConfigured", null, []);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException or FormatException or JsonException)
        {
            return new("unavailable", null, []);
        }
    }
}

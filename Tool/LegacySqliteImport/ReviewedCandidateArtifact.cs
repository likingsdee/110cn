using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.LegacySqliteImport;

internal sealed record CutoverCandidateProof(string Format, string ManifestSha256, string SourceCommit, string SourceDigest,
    string BuildId, string HostAssemblySha256, string HostExecutableSha256, string PvfSha256, int Files);

internal sealed class ReviewedCandidateArtifact : IDisposable
{
    private const string ManifestName = "release-manifest.json";
    private const string HostAssembly = "Serve100.Host.dll";
    private const string HostExecutable = "Serve100.Host.exe";
    private const string Pvf = "Data/Pvf/Script.pvf";
    private const int MaxMetadata = 2 * 1024 * 1024;
    private const int MaxFiles = 4096;
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record FileEntry(string? Path, long? Bytes, string? SHA256);
    private sealed record ReleaseManifest(int Schema, string? Rid, bool SelfContained, string? SourceCommit,
        string? SourceDigest, string? BuildId, bool? SourceDirty, string? TopLevelLicense, string? ActualResourceStartup,
        string? ClientUI, string? StorageProvider, string? InitialAccountPolicy, FileEntry?[]? Files);

    private readonly string root;
    private readonly Dictionary<string, FileStream> opened;
    internal CutoverCandidateProof Proof { get; }

    private ReviewedCandidateArtifact(string root, Dictionary<string, FileStream> opened, CutoverCandidateProof proof)
    {
        this.root = root;
        this.opened = opened;
        Proof = proof;
    }

    internal static async Task<ReviewedCandidateArtifact> OpenAsync(string path, string reviewedManifestSha256, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal) || !IsHash(reviewedManifestSha256))
            throw new ArgumentException("Use an absolute release candidate directory and reviewed manifest SHA-256.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (string? part = root; part is not null; part = Path.GetDirectoryName(part))
            RequireRegular(part, directory: true);
        var opened = new Dictionary<string, FileStream>(StringComparer.Ordinal);
        try
        {
            string manifestPath = Path.Combine(root, ManifestName);
            RequireRegular(manifestPath, directory: false);
            var manifestFile = File.OpenRead(manifestPath);
            opened.Add(ManifestName, manifestFile);
            if (manifestFile.Length is <= 0 or > MaxMetadata)
                throw new InvalidDataException("The candidate manifest has an invalid size.");
            byte[] bytes = new byte[(int)manifestFile.Length];
            await manifestFile.ReadExactlyAsync(bytes, token);
            string manifestSha256 = Convert.ToHexString(SHA256.HashData(bytes));
            if (manifestFile.ReadByte() != -1 || !manifestSha256.Equals(reviewedManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The candidate manifest differs from the reviewed digest.");
            ReleaseManifest? manifest;
            try { manifest = JsonSerializer.Deserialize<ReleaseManifest>(bytes, ManifestJson); }
            catch (JsonException) { throw new InvalidDataException("The reviewed candidate manifest is malformed."); }
            if (manifest is null || manifest.Schema != 1 || manifest.Rid != "win-x64" || !manifest.SelfContained ||
                manifest.SourceDirty != false || manifest.StorageProvider != "MySql" ||
                manifest.InitialAccountPolicy != "release-local-account/v1" ||
                !IsCommit(manifest.SourceCommit) || !IsHash(manifest.SourceDigest) ||
                !Guid.TryParseExact(manifest.BuildId, "N", out Guid buildId) || buildId == Guid.Empty ||
                manifest.Files is not { Length: > 0 and < MaxFiles })
                throw new InvalidDataException("The candidate is not a frozen MySQL release package.");

            var entries = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in manifest.Files)
            {
                if (entry is null || !ValidRelativePath(entry.Path) || entry.Bytes is not >= 0 || !IsHash(entry.SHA256) ||
                    string.Equals(entry.Path, ManifestName, StringComparison.OrdinalIgnoreCase) || !entries.TryAdd(entry.Path!, entry))
                    throw new InvalidDataException("The candidate manifest contains an invalid or duplicate path.");
            }
            string[] required = [HostAssembly, HostExecutable, Pvf, "Serve100.Host.deps.json", "config/server.json",
                "config/local.example.json", "Licenses/MySqlConnector-MIT.txt"];
            if (required.Any(name => !entries.TryGetValue(name, out var entry) || entry.Path != name))
                throw new InvalidDataException("The candidate is missing a required Host, resource, configuration or license artifact.");

            var actual = ReadPaths(root, token);
            if (actual.Count != entries.Count + 1 || !actual.Contains(ManifestName) ||
                entries.Values.Any(entry => !actual.Contains(entry.Path!)))
                throw new InvalidDataException("The candidate directory differs from the reviewed manifest.");
            foreach (var (name, entry) in entries)
            {
                token.ThrowIfCancellationRequested();
                string filePath = Path.Combine(root, name);
                RequireRegular(filePath, directory: false);
                var file = File.OpenRead(filePath);
                opened.Add(name, file);
                if (file.Length != entry.Bytes ||
                    !Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(entry.SHA256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The candidate file differs from its reviewed manifest: {name}.");
                if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                    await VerifyDependenciesAsync(file, name == "Serve100.Host.deps.json", token);
            }
            await VerifyConfigurationAsync(opened["config/server.json"], opened["config/local.example.json"], token);
            var proof = new CutoverCandidateProof("S9A1-CutoverCandidateVerification/v1", manifestSha256,
                manifest.SourceCommit!, manifest.SourceDigest!, buildId.ToString("N"),
                entries[HostAssembly].SHA256!.ToUpperInvariant(), entries[HostExecutable].SHA256!.ToUpperInvariant(),
                entries[Pvf].SHA256!.ToUpperInvariant(), opened.Count);
            var verified = new ReviewedCandidateArtifact(root, opened, proof);
            verified.RequireCurrentPaths(token);
            return verified;
        }
        catch
        {
            foreach (var file in opened.Values)
                file.Dispose();
            throw;
        }
    }

    internal void RequireCurrentPaths(CancellationToken token)
    {
        if (!ReadPaths(root, token).SetEquals(opened.Keys))
            throw new InvalidDataException("The reviewed candidate directory changed during verification.");
    }

    private static HashSet<string> ReadPaths(string root, CancellationToken token)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var folders = new Stack<string>();
        folders.Push(root);
        int directoryCount = 1;
        while (folders.TryPop(out string? folder))
        {
            RequireRegular(folder, directory: true);
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                bool directory = attributes.HasFlag(FileAttributes.Directory);
                string relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || !ValidRelativePath(relative) || IsPrivateOrSqlite(relative))
                    throw new InvalidDataException("The candidate contains a private, SQLite or reparse artifact.");
                if (directory)
                {
                    if (++directoryCount > MaxFiles)
                        throw new InvalidDataException("The candidate contains too many directories.");
                    folders.Push(path);
                }
                else if (!paths.Add(relative) || paths.Count > MaxFiles)
                    throw new InvalidDataException("The candidate contains too many or duplicate files.");
            }
        }
        return paths;
    }

    private static bool IsPrivateOrSqlite(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return path.Split('/').Any(segment => segment.Equals("runtime", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("private-inputs", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("local.json", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("client.local.json", StringComparison.OrdinalIgnoreCase)) ||
            IsSqliteName(name) ||
            Path.GetExtension(name).ToLowerInvariant().Split('-')[0] is ".db" or ".db3" or ".sqlite" or ".sqlite3" or ".sql" or ".npk" or ".pcap" or ".pcapng" or ".dmp" ||
            name.EndsWith(".pvf", StringComparison.OrdinalIgnoreCase) && path != Pvf;
    }

    private static async Task VerifyDependenciesAsync(FileStream file, bool host, CancellationToken token)
    {
        using var json = await ReadMetadataAsync(file, token);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object ||
            libraries.EnumerateObject().Any(library => IsSqliteName(library.Name)) ||
            host && !libraries.TryGetProperty("MySqlConnector/2.6.2", out _))
            throw new InvalidDataException("The candidate dependency graph is not the approved MySQL graph.");
    }

    private static async Task VerifyConfigurationAsync(FileStream defaults, FileStream example, CancellationToken token)
    {
        using var published = await ReadMetadataAsync(defaults, token);
        using var template = await ReadMetadataAsync(example, token);
        if (published.RootElement.ValueKind != JsonValueKind.Object ||
            !published.RootElement.TryGetProperty("Storage", out var storage) || storage.ValueKind != JsonValueKind.Object ||
            storage.EnumerateObject().Count() != 1 || !IsString(storage, "Provider", "MySql") ||
            template.RootElement.ValueKind != JsonValueKind.Object ||
            !template.RootElement.TryGetProperty("Storage", out var exampleStorage) || exampleStorage.ValueKind != JsonValueKind.Object ||
            exampleStorage.EnumerateObject().Count() != 1 || !exampleStorage.TryGetProperty("MySql", out var mysql) ||
            mysql.ValueKind != JsonValueKind.Object || mysql.EnumerateObject().Count() != 5 ||
            !IsString(mysql, "Database", "") || !IsString(mysql, "ServerUuid", "") || !IsString(mysql, "DatabaseId", "") ||
            !IsString(mysql, "ConnectionStringEnvironmentVariable", "S9A1_MYSQL_RUNTIME_CONNECTION") ||
            !IsString(mysql, "MaintenanceConnectionStringEnvironmentVariable", "S9A1_MYSQL_MAINTENANCE_CONNECTION"))
            throw new InvalidDataException("The candidate must contain only the published MySQL configuration template.");

        static bool IsString(JsonElement element, string key, string value) =>
            element.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String && property.GetString() == value;
    }

    private static async Task<JsonDocument> ReadMetadataAsync(FileStream file, CancellationToken token)
    {
        if (file.Length is <= 0 or > MaxMetadata)
            throw new InvalidDataException("The candidate metadata has an invalid size.");
        file.Position = 0;
        try { return await JsonDocument.ParseAsync(file, new JsonDocumentOptions { AllowDuplicateProperties = false }, token); }
        catch (JsonException) { throw new InvalidDataException("The candidate metadata is malformed."); }
    }

    private static bool IsSqliteName(string name) => name.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("SQLitePCLRaw", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("e_sqlite3", StringComparison.OrdinalIgnoreCase) || name.StartsWith("libsqlite3", StringComparison.OrdinalIgnoreCase);

    private static bool ValidRelativePath(string? path) => path is { Length: > 0 and <= 1024 } &&
        !path.Any(c => char.IsControl(c) || "\\:<>|\"?*".Contains(c)) &&
        path.Split('/').All(segment => segment.Length > 0 && segment[^1] is not ('.' or ' '));

    private static void RequireRegular(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new InvalidDataException("The candidate must use regular paths without reparse points.");
    }

    private static bool IsHash(string? value) => value?.Length == 64 && value.All(char.IsAsciiHexDigit);
    private static bool IsCommit(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);

    public void Dispose()
    {
        foreach (var file in opened.Values)
            file.Dispose();
    }
}

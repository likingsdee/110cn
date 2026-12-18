using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF100.Updates;

namespace HF100.CloudGateway;

internal static class ClientUpdateEndpoints
{
    internal static void Map(WebApplication app)
    {
        LauncherUpdateEndpoints.Map(app);
        string? configured = Environment.GetEnvironmentVariable("HF100_CLIENT_UPDATES_ROOT");
        string? baseUrl = Environment.GetEnvironmentVariable("HF100_CLIENT_UPDATE_HTTP_BASE_URL");
        if (!string.IsNullOrWhiteSpace(baseUrl) && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0))
            throw new InvalidOperationException("HF100_CLIENT_UPDATE_HTTP_BASE_URL must be an HTTP origin URL.");
        string expectedProfile = string.Equals(Environment.GetEnvironmentVariable("HF100_GATEWAY_CLIENT110"), "true", StringComparison.OrdinalIgnoreCase)
            ? UpdateRules.Profile110
            : UpdateRules.Profile;
        Map(app, string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "..", "client-updates") : configured,
            !string.IsNullOrWhiteSpace(configured), ReadHttpPort(), baseUrl, expectedProfile);
    }

    internal static int ReadHttpPort()
    {
        string raw = Environment.GetEnvironmentVariable("HF100_CLIENT_UPDATE_HTTP_PORT") ?? "7080";
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            throw new InvalidOperationException("HF100_CLIENT_UPDATE_HTTP_PORT must be a port from 1 to 65535.");
        return port;
    }

    internal static bool IsHttpBlobRequest(HttpContext context, int port)
    {
        const string prefix = "/api/v1/updates/files/";
        string path = context.Request.Path.Value ?? "";
        return HttpMethods.IsGet(context.Request.Method) && context.Connection.LocalPort == port &&
            path.StartsWith(prefix, StringComparison.Ordinal) && path.Length == prefix.Length + 64 &&
            path.AsSpan(prefix.Length).ContainsAnyExcept("0123456789abcdefABCDEF") == false;
    }

    internal static void Map(WebApplication app, string root, bool configured, int? httpPort = null, string? baseUrl = null, string expectedProfile = UpdateRules.Profile)
    {
        bool invalidRoot = false;
        try { root = Path.GetFullPath(root); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            invalidRoot = true;
            root = AppContext.BaseDirectory;
        }
        var store = new UpdateStore(root, configured, httpPort, baseUrl, invalidRoot, expectedProfile);
        app.MapGet("/api/v1/updates/manifest.json", (Delegate)store.ManifestAsync);
        app.MapGet("/api/v1/updates/files/{hash}", store.FileAsync);
        app.Lifetime.ApplicationStopped.Register(store.Dispose);
    }

    private sealed class UpdateStore(string root, bool configured, int? httpPort, string? baseUrl, bool invalidRoot, string expectedProfile) : IDisposable
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        // One bounded snapshot (<=4096 files + 8 PVF deltas) belongs to this store; replacing it discards all stamps.
        private readonly SemaphoreSlim gate = new(1, 1);
        private Snapshot? snapshot;

        internal async Task<IResult> ManifestAsync(HttpContext context)
        {
            if (invalidRoot) return Unavailable();
            try
            {
                await gate.WaitAsync(context.RequestAborted);
                try
                {
                    string manifestPath = UpdateRules.ResolvePath(root, "manifest.json");
                    UpdateRules.RejectLinks(root, manifestPath);
                    if (System.IO.File.Exists(root) || Directory.Exists(manifestPath))
                        throw new InvalidDataException("Invalid manifest location.");
                    if (!configured && !System.IO.File.Exists(manifestPath))
                        return Results.NoContent();
                    await using var input = Open(manifestPath);
                    if (input.Length is <= 0 or > UpdateRules.MaximumManifestBytes)
                        throw new InvalidDataException("Invalid manifest size.");
                    byte[] bytes = new byte[checked((int)input.Length)];
                    await input.ReadExactlyAsync(bytes, context.RequestAborted);
                    if (input.ReadByte() != -1) throw new InvalidDataException("Manifest changed while reading.");
                    string identity = Convert.ToHexString(SHA256.HashData(bytes));
                    UpdateManifest manifest = JsonSerializer.Deserialize<UpdateManifest>(bytes, Json)
                        ?? throw new InvalidDataException("Missing manifest.");
                    UpdateRules.Validate(manifest, expectedProfile);
                    var stamps = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
                    foreach (UpdateFile file in UpdateRules.Blobs(manifest))
                    {
                        if (stamps.ContainsKey(file.Sha256)) continue;
                        string path = BlobPath(file.Sha256);
                        UpdateRules.RejectLinks(root, path);
                        var info = new FileInfo(path);
                        Stamp stamp = new(info.Length, info.LastWriteTimeUtc.Ticks);
                        if (stamp.Length != file.Size) throw new InvalidDataException("Update blob size mismatch.");
                        if (snapshot?.Identity != identity || !snapshot.Stamps.TryGetValue(file.Sha256, out Stamp previous) || previous != stamp)
                        {
                            await using var blob = Open(path);
                            await VerifyAsync(blob, file.Sha256, file.Size, context.RequestAborted);
                        }
                        stamps.Add(file.Sha256, stamp);
                    }
                    snapshot = new Snapshot(identity, stamps);
                    context.Response.Headers.CacheControl = "no-store";
                    if (httpPort is int port)
                    {
                        string downloadBase = string.IsNullOrWhiteSpace(baseUrl)
                            ? new UriBuilder(Uri.UriSchemeHttp, context.Request.Host.Host, port).Uri.AbsoluteUri
                            : new Uri(baseUrl).AbsoluteUri;
                        return Results.Json(manifest with { DownloadBaseUrl = downloadBase }, Json);
                    }
                    return Results.Bytes(bytes, "application/json; charset=utf-8");
                }
                finally { gate.Release(); }
            }
            catch (Exception error) when (IsInvalidUpdate(error))
            {
                return Unavailable();
            }
        }

        internal async Task<IResult> FileAsync(string hash, HttpContext context)
        {
            if (!ValidHash(hash)) return Results.NotFound();
            if (invalidRoot) return Unavailable();
            FileStream? file = null;
            try
            {
                string path = BlobPath(hash);
                UpdateRules.RejectLinks(root, path);
                if (!System.IO.File.Exists(path)) return Results.NotFound();
                file = Open(path);
                // Verify the same open handle that is sent, including old blobs from an in-flight manifest.
                await VerifyAsync(file, hash, file.Length, context.RequestAborted);
                file.Position = 0;
                context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                IResult result = Results.Stream(file, "application/octet-stream", enableRangeProcessing: false);
                file = null; // The streaming result owns and disposes the handle.
                return result;
            }
            catch (Exception error) when (IsInvalidUpdate(error)) { return Unavailable(); }
            finally { if (file is not null) await file.DisposeAsync(); }
        }

        private string BlobPath(string hash) => UpdateRules.ResolvePath(root, "files/" + hash.ToUpperInvariant());
        private static bool ValidHash(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigit);
        private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        private static async Task VerifyAsync(FileStream file, string hash, long size, CancellationToken cancellation)
        {
            if (size is <= 0 or > 4L * 1024 * 1024 * 1024 || file.Length != size ||
                !Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Update blob digest mismatch.");
        }
        private static bool IsInvalidUpdate(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;
        private static IResult Unavailable() => Results.Json(new ApiError("ClientUpdateUnavailable", "客户端更新暂时不可用，请联系服主检查发布包。"), statusCode: 503);
        public void Dispose() => gate.Dispose();
        private sealed record Snapshot(string Identity, Dictionary<string, Stamp> Stamps);
        private readonly record struct Stamp(long Length, long WriteTicks);
    }
}

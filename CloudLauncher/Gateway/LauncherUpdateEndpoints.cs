using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF100.Updates;

namespace HF100.CloudGateway;

internal static class LauncherUpdateEndpoints
{
    internal static void Map(WebApplication app)
    {
        string? supplied=Environment.GetEnvironmentVariable("HF100_LAUNCHER_UPDATES_ROOT");
        bool configured=!string.IsNullOrWhiteSpace(supplied),invalidRoot=false;
        string root=Path.Combine(AppContext.BaseDirectory,"..","launcher-updates");
        if(configured)
        {
            try
            {
                if(!Path.IsPathFullyQualified(supplied!))throw new ArgumentException("Launcher update root must be absolute.");
                root=Path.GetFullPath(supplied!);
            }
            catch(Exception error) when(error is ArgumentException or NotSupportedException or IOException)
            {invalidRoot=true;}
        }
        string expectedProfile=string.Equals(Environment.GetEnvironmentVariable("HF100_GATEWAY_CLIENT110"),"true",StringComparison.OrdinalIgnoreCase)
            ?UpdateRules.Profile110
            :LauncherUpdateRules.Profile;
        var store=new LauncherStore(root,configured,invalidRoot,expectedProfile);
        app.MapGet("/api/v1/launcher/manifest.json",(Delegate)store.ManifestAsync);
        app.MapGet("/api/v1/launcher/files/{hash}",store.FileAsync);
        app.Lifetime.ApplicationStopped.Register(store.Dispose);
    }

    private sealed class LauncherStore(string root,bool configured,bool invalidRoot,string expectedProfile):IDisposable
    {
        private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive=false,
            UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
        };
        // One parsed <=16KiB manifest per endpoint owner. No blob bytes or
        // successful hash checks are cached; each response verifies current data.
        private readonly SemaphoreSlim gate=new(1,1);
        private Snapshot? snapshot;

        internal async Task<IResult> ManifestAsync(HttpContext context)
        {
            context.Response.Headers.CacheControl="no-store";
            if(!configured)return Results.NoContent();
            if(invalidRoot)return Unavailable();
            try
            {
                var (bytes,manifest)=await ReadManifestAsync(context.RequestAborted);
                await using var blob=OpenBlob(manifest.Sha256);
                await VerifyAsync(blob,manifest,context.RequestAborted);
                context.Response.Headers.XContentTypeOptions="nosniff";
                return Results.Bytes(bytes,"application/json; charset=utf-8");
            }
            catch(Exception error) when(IsInvalid(error)){return Unavailable();}
        }

        internal async Task<IResult> FileAsync(string hash,HttpContext context)
        {
            if(hash is not {Length:64} || hash.Any(c=>!char.IsAsciiHexDigit(c)))return Results.NotFound();
            if(!configured)return Results.NotFound();
            if(invalidRoot)return Unavailable();
            FileStream? blob=null;
            try
            {
                var (_,manifest)=await ReadManifestAsync(context.RequestAborted);
                if(!hash.Equals(manifest.Sha256,StringComparison.OrdinalIgnoreCase))return Results.NotFound();
                blob=OpenBlob(manifest.Sha256);
                // Hash and stream the same handle, including across an atomic
                // publisher rename. Only the current manifest's hash is allowed.
                await VerifyAsync(blob,manifest,context.RequestAborted);
                blob.Position=0;
                context.Response.Headers.CacheControl="public, max-age=31536000, immutable";
                context.Response.Headers.XContentTypeOptions="nosniff";
                IResult result=Results.Stream(blob,"application/octet-stream",enableRangeProcessing:false);
                blob=null;return result;
            }
            catch(Exception error) when(IsInvalid(error)){return Unavailable();}
            finally{if(blob is not null)await blob.DisposeAsync();}
        }

        private async Task<(byte[] Bytes,LauncherUpdateManifest Manifest)> ReadManifestAsync(CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                string path=UpdateRules.ResolvePath(root,"manifest.json");UpdateRules.RejectLinks(root,path);
                if(System.IO.File.Exists(root) || Directory.Exists(path))throw new InvalidDataException("Invalid launcher manifest location.");
                await using var input=Open(path);
                if(input.Length is <=0 or >LauncherUpdateRules.MaximumManifestBytes)throw new InvalidDataException("Launcher manifest exceeds its bound.");
                byte[] bytes=new byte[checked((int)input.Length)];
                await input.ReadExactlyAsync(bytes,token);
                if(input.ReadByte()!=-1)throw new InvalidDataException("Launcher manifest changed while reading.");
                string identity=Convert.ToHexString(SHA256.HashData(bytes));
                if(snapshot is { } cached && cached.Identity==identity)return(bytes,cached.Manifest);
                using var document=JsonDocument.Parse(bytes);
                if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Launcher manifest is not an object.");
                var names=new HashSet<string>(StringComparer.Ordinal);
                foreach(var property in document.RootElement.EnumerateObject())
                    if(!names.Add(property.Name))throw new InvalidDataException("Duplicate launcher manifest field.");
                var manifest=JsonSerializer.Deserialize<LauncherUpdateManifest>(bytes,Json)
                    ??throw new InvalidDataException("Launcher manifest is absent.");
                LauncherUpdateRules.Validate(manifest,expectedProfile);snapshot=new(identity,manifest);
                return(bytes,manifest);
            }
            finally{gate.Release();}
        }

        private FileStream OpenBlob(string hash)
        {
            string path=UpdateRules.ResolvePath(root,"files/"+hash.ToUpperInvariant());
            UpdateRules.RejectLinks(root,path);return Open(path);
        }
        private static FileStream Open(string path)=>new(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,
            128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        private static async Task VerifyAsync(FileStream blob,LauncherUpdateManifest manifest,CancellationToken token)
        {
            if(blob.Length!=manifest.Size || !Convert.ToHexString(await SHA256.HashDataAsync(blob,token))
                .Equals(manifest.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Launcher update blob differs from the manifest.");
        }
        private static bool IsInvalid(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException;
        private static IResult Unavailable()=>Results.Json(new ApiError("LauncherUpdateUnavailable","登录器更新暂时不可用，请联系服主检查发布包。"),statusCode:503);
        public void Dispose()=>gate.Dispose();
        private sealed record Snapshot(string Identity,LauncherUpdateManifest Manifest);
    }
}

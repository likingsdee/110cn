using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace HF100.CloudGateway;

internal static class LauncherUpdateSelfTest
{
    internal static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"hf100-launcher-update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"files"));
        string[] variables=["HF100_LAUNCHER_UPDATES_ROOT","HF100_CLIENT_UPDATES_ROOT","HF100_CLIENT_UPDATE_HTTP_BASE_URL","HF100_CLIENT_UPDATE_HTTP_PORT","HF100_GATEWAY_CLIENT110"];
        string?[] previous=variables.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            Environment.SetEnvironmentVariable(variables[0],null);
            Environment.SetEnvironmentVariable(variables[1],Path.Combine(root,"resource-updates"));
            Environment.SetEnvironmentVariable(variables[2],null);
            Environment.SetEnvironmentVariable(variables[3],"7080");
            Environment.SetEnvironmentVariable(variables[4],null);
            await using (var app=CreateApp())
            {
                await app.StartAsync();using var client=Client(app);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.NoContent);
                await Status(client,"api/v1/launcher/files/"+new string('0',64),HttpStatusCode.NotFound);
                await app.StopAsync();
            }
            byte[] bytes=Encoding.UTF8.GetBytes("synthetic launcher 0.1.10 executable fixture");
            string hash=Convert.ToHexString(SHA256.HashData(bytes));
            string blob=Path.Combine(root,"files",hash),manifestPath=Path.Combine(root,"manifest.json");
            await File.WriteAllBytesAsync(blob,bytes);
            string manifest=JsonSerializer.Serialize(new{schema=1,profile="s9a1-100cn-v1",version="0.1.10",size=bytes.Length,sha256=hash,architecture="win-x64"});
            await File.WriteAllTextAsync(manifestPath,manifest);
            Environment.SetEnvironmentVariable(variables[0],root);
            await using (var app=CreateApp())
            {
                await app.StartAsync();using var client=Client(app);
                using (var response=await client.GetAsync("api/v1/launcher/manifest.json"))
                {
                    if(response.StatusCode!=HttpStatusCode.OK || response.Headers.CacheControl?.NoStore!=true)
                        throw new InvalidOperationException("Launcher metadata must be validated and no-store.");
                    using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
                    if(document.RootElement.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(
                        new[]{"schema","profile","version","size","sha256","architecture"}.Order())==false ||
                        document.RootElement.GetProperty("version").GetString()!="0.1.10")
                        throw new InvalidOperationException("Launcher manifest has unexpected fields or version.");
                }
                using (var response=await client.GetAsync("api/v1/launcher/files/"+hash.ToLowerInvariant()))
                {
                    if(response.StatusCode!=HttpStatusCode.OK || !(await response.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes) ||
                        response.Headers.CacheControl?.Extensions.Any(p=>p.Name=="immutable")!=true)
                        throw new InvalidOperationException("Launcher download bytes/cache policy differ.");
                }
                byte[] unlisted=Encoding.UTF8.GetBytes("unlisted executable");
                string unlistedHash=Convert.ToHexString(SHA256.HashData(unlisted));
                await File.WriteAllBytesAsync(Path.Combine(root,"files",unlistedHash),unlisted);
                await Status(client,"api/v1/launcher/files/"+unlistedHash,HttpStatusCode.NotFound);
                await Status(client,"api/v1/launcher/files/manifest.json",HttpStatusCode.NotFound);
                await Status(client,"api/v1/launcher/files/%2e%2e%2fmanifest.json",HttpStatusCode.NotFound);
                foreach(string invalid in new[]{"0.1","0.1.10.0","00.1.10","0.01.10","0.1.-1","0.1.10-beta","0.1.2147483648"})
                {
                    await File.WriteAllTextAsync(manifestPath,manifest.Replace("0.1.10",invalid));
                    await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                }
                await File.WriteAllTextAsync(manifestPath,manifest[..^1]+",\"downloadUrl\":\"https://unapproved.invalid/file.exe\"}");
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await File.WriteAllTextAsync(manifestPath,manifest[..^1]+",\"version\":\"0.1.11\"}");
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await File.WriteAllTextAsync(manifestPath,manifest.Replace("win-x64","win-arm64"));
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                foreach(long invalidSize in new[]{0L,256L*1024*1024+1})
                {
                    await File.WriteAllTextAsync(manifestPath,manifest.Replace($"\"size\":{bytes.Length}",$"\"size\":{invalidSize}"));
                    await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                }
                await File.WriteAllTextAsync(manifestPath,manifest.Replace("\"schema\":1","\"schema\":2"));
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await File.WriteAllTextAsync(manifestPath,manifest.Replace("s9a1-100cn-v1","other-profile"));
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await File.WriteAllTextAsync(manifestPath,manifest.Replace(hash,"../not-a-hash"));
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await File.WriteAllTextAsync(manifestPath,manifest);
                DateTime writeTime=File.GetLastWriteTimeUtc(blob);
                await File.WriteAllBytesAsync(blob,new byte[bytes.Length]);File.SetLastWriteTimeUtc(blob,writeTime);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await Status(client,"api/v1/launcher/files/"+hash,HttpStatusCode.ServiceUnavailable);
                await File.WriteAllBytesAsync(blob,bytes);
                await File.WriteAllTextAsync(manifestPath,new string(' ',16385));
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                string nextManifest=manifest.Replace(hash,unlistedHash).Replace("0.1.10","0.1.11")
                    .Replace($"\"size\":{bytes.Length}",$"\"size\":{unlisted.Length}");
                await File.WriteAllTextAsync(manifestPath,nextManifest);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.OK);
                await Status(client,"api/v1/launcher/files/"+hash,HttpStatusCode.NotFound);
                if(!(await client.GetByteArrayAsync("api/v1/launcher/files/"+unlistedHash)).SequenceEqual(unlisted))
                    throw new InvalidOperationException("The new current manifest must own the only downloadable launcher hash.");
                await app.StopAsync();
            }
            foreach(string invalidRoot in new[]{Path.Combine(root,"missing"),manifestPath,"relative-launcher-root"})
            {
                Environment.SetEnvironmentVariable(variables[0],invalidRoot);
                await using var app=CreateApp();await app.StartAsync();using var client=Client(app);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await app.StopAsync();
            }
            var context=new DefaultHttpContext();context.Request.Method="GET";context.Connection.LocalPort=7080;
            context.Request.Path="/api/v1/launcher/files/"+hash;
            if(ClientUpdateEndpoints.IsHttpBlobRequest(context,7080))throw new InvalidOperationException("Launcher download must not gain the HTTP resource-blob exception.");
            Environment.SetEnvironmentVariable(variables[0],root);
            Environment.SetEnvironmentVariable(variables[4],"true");
            string manifest110=manifest.Replace("s9a1-100cn-v1","s9a1-110cn-v1");
            await File.WriteAllTextAsync(manifestPath,manifest110);
            await using (var app=CreateApp())
            {
                await app.StartAsync();using var client=Client(app);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.OK);
                await File.WriteAllTextAsync(manifestPath,manifest);
                await Status(client,"api/v1/launcher/manifest.json",HttpStatusCode.ServiceUnavailable);
                await app.StopAsync();
            }
            Console.WriteLine("Launcher update endpoint self-test passed (no MySQL).");
        }
        finally
        {
            for(int i=0;i<variables.Length;i++)Environment.SetEnvironmentVariable(variables[i],previous[i]);
            Directory.Delete(root,recursive:true);
        }
    }

    private static WebApplication CreateApp()
    {
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options=>options.Listen(IPAddress.Loopback,0));
        var app=builder.Build();ClientUpdateEndpoints.Map(app);return app;
    }
    private static HttpClient Client(WebApplication app)=>new(){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single()),Timeout=TimeSpan.FromSeconds(15)};
    private static async Task Status(HttpClient client,string path,HttpStatusCode expected)
    {
        using var response=await client.GetAsync(path);
        if(response.StatusCode!=expected)throw new InvalidOperationException($"{path}: expected {(int)expected}, got {(int)response.StatusCode}.");
    }
}

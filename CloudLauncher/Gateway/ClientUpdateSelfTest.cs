using DNF100.Updates;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace HF100.CloudGateway;

internal static class ClientUpdateSelfTest
{
    internal static async Task RunAsync()
    {
        static void Reject(string path, string profile)
        {
            try { UpdateRules.ValidatePath(path, profile); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException($"Unexpected update path {path} for {profile}");
        }
        foreach (string path in new[] { "audio.xml", "SoundPacks/sounds_char_wizard.npk", "SoundPacks/sounds_char_wizard_effect.npk" })
        {
            UpdateRules.ValidatePath(path, UpdateRules.Profile110);
            Reject(path, UpdateRules.Profile);
        }
        foreach (string path in new[] { "other.xml", "SoundPacks/audio.xml", "SoundPacks/other.npk",
                     "SoundPacks/sounds_char_wizard.npk.bak", "SoundPacks/../audio.xml" })
            Reject(path, UpdateRules.Profile110);

        string root = Path.Combine(Path.GetTempPath(), "hf100-updates-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "files"));
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var app = builder.Build();
            ClientUpdateEndpoints.Map(app, root, configured: false, httpPort: 7080, baseUrl: "http://127.0.0.1:7080/");
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(15) };
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.NoContent);
            byte[] bytes = Encoding.UTF8.GetBytes("synthetic update fixture");
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            await File.WriteAllBytesAsync(Path.Combine(root, "files", hash), bytes);
            string manifest = $$"""{"schema":1,"profile":"s9a1-100cn-v1","version":"fixture-1","files":[{"path":"Script.pvf","size":{{bytes.Length}},"sha256":"{{hash}}"}]}""";
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), manifest);
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.OK);
            using (var advertised = JsonDocument.Parse(await client.GetStringAsync("api/v1/updates/manifest.json")))
                if (advertised.RootElement.GetProperty("downloadBaseUrl").GetString() != "http://127.0.0.1:7080/")
                    throw new InvalidOperationException("Manifest must advertise the configured HTTP download origin.");
            if (!(await client.GetByteArrayAsync("api/v1/updates/files/" + hash)).SequenceEqual(bytes))
                throw new InvalidOperationException("Update download bytes differ.");
            await ExpectStatus("api/v1/updates/files/" + new string('0', 64), HttpStatusCode.NotFound);
            await ExpectStatus("api/v1/updates/files/manifest.json", HttpStatusCode.NotFound);
            await ExpectStatus("api/v1/updates/files/%2e%2e%2fmanifest.json", HttpStatusCode.NotFound);
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), manifest.Replace("Script.pvf", "../Script.pvf"));
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.ServiceUnavailable);
            // Old blobs remain available while the publisher switches a manifest.
            await ExpectStatus("api/v1/updates/files/" + hash, HttpStatusCode.OK);
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), manifest);
            await File.WriteAllBytesAsync(Path.Combine(root, "files", hash), new byte[bytes.Length]);
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.ServiceUnavailable);
            await ExpectStatus("api/v1/updates/files/" + hash, HttpStatusCode.ServiceUnavailable);
            byte[] large = new byte[65536];
            string largeHash = Convert.ToHexString(SHA256.HashData(large));
            byte[] deltaBytes = new byte[128];
            string deltaHash = Convert.ToHexString(SHA256.HashData(deltaBytes));
            await File.WriteAllBytesAsync(Path.Combine(root, "files", largeHash), large);
            await File.WriteAllBytesAsync(Path.Combine(root, "files", deltaHash), deltaBytes);
            string deltaManifest = JsonSerializer.Serialize(new
            {
                schema = 1, profile = "s9a1-100cn-v1", version = "delta-fixture", files = new[] { new
                {
                    path = "Script.pvf", size = large.Length, sha256 = largeHash,
                    deltas = new[] { new { algorithm = "dnf-copy-v1", baseSize = 65536, baseSha256 = hash, size = deltaBytes.Length, sha256 = deltaHash } }
                } }
            });
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), deltaManifest);
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.OK);
            if (!(await client.GetByteArrayAsync("api/v1/updates/files/" + deltaHash)).SequenceEqual(deltaBytes))
                throw new InvalidOperationException("Delta blob download bytes differ.");
            await File.WriteAllBytesAsync(Path.Combine(root, "files", deltaHash), Enumerable.Repeat((byte)1, deltaBytes.Length).ToArray());
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.ServiceUnavailable);
            await File.WriteAllBytesAsync(Path.Combine(root, "files", deltaHash), deltaBytes);
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), deltaManifest.Replace("dnf-copy-v1", "unknown"));
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.ServiceUnavailable);
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), new string(' ', 1024 * 1024 + 1));
            await ExpectStatus("api/v1/updates/manifest.json", HttpStatusCode.ServiceUnavailable);
            await app.StopAsync();

            var configuredBuilder = WebApplication.CreateBuilder();
            configuredBuilder.Logging.ClearProviders();
            configuredBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var configuredApp = configuredBuilder.Build();
            ClientUpdateEndpoints.Map(configuredApp, Path.Combine(root, "absent"), configured: true);
            await configuredApp.StartAsync();
            using var configuredClient = new HttpClient { BaseAddress = new Uri(configuredApp.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(15) };
            using var missing = await configuredClient.GetAsync("api/v1/updates/manifest.json");
            if (missing.StatusCode != HttpStatusCode.ServiceUnavailable) throw new InvalidOperationException("Configured missing root must fail closed.");
            await configuredApp.StopAsync();

            await File.WriteAllBytesAsync(Path.Combine(root, "files", hash), bytes);
            var blobBuilder = WebApplication.CreateBuilder();
            blobBuilder.Logging.ClearProviders();
            blobBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var blobApp = blobBuilder.Build();
            int blobPort = 0;
            blobApp.Use(async (context, next) =>
            {
                if (!ClientUpdateEndpoints.IsHttpBlobRequest(context, blobPort))
                {
                    context.Response.StatusCode = 400;
                    return;
                }
                await next(context);
            });
            ClientUpdateEndpoints.Map(blobApp, root, configured: false);
            // Deliberately register an account-shaped route: the HTTP gate must block it before invocation.
            bool accountInvoked = false;
            blobApp.MapPost("/api/v1/login", () => { accountInvoked = true; return Results.Ok(); });
            await blobApp.StartAsync();
            Uri blobAddress = new(blobApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            blobPort = blobAddress.Port;
            using var blobClient = new HttpClient { BaseAddress = blobAddress, Timeout = TimeSpan.FromSeconds(15) };
            using (var login = await blobClient.PostAsync("api/v1/login", new StringContent("{}")))
                if (login.StatusCode != HttpStatusCode.BadRequest || accountInvoked) throw new InvalidOperationException("Account route exposed on HTTP blob port.");
            using (var blockedManifest = await blobClient.GetAsync("api/v1/updates/manifest.json"))
                if (blockedManifest.StatusCode != HttpStatusCode.BadRequest) throw new InvalidOperationException("Manifest exposed on HTTP blob port.");
            if (!(await blobClient.GetByteArrayAsync("api/v1/updates/files/" + hash)).SequenceEqual(bytes))
                throw new InvalidOperationException("HTTP-only blob download failed.");
            await blobApp.StopAsync();

            var profile110Builder = WebApplication.CreateBuilder();
            profile110Builder.Logging.ClearProviders();
            profile110Builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var profile110App = profile110Builder.Build();
            ClientUpdateEndpoints.Map(profile110App, root, configured: true, expectedProfile: DNF100.Updates.UpdateRules.Profile110);
            await profile110App.StartAsync();
            using var profile110Client = new HttpClient { BaseAddress = new Uri(profile110App.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(15) };
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), deltaManifest.Replace("s9a1-100cn-v1", "s9a1-110cn-v1"));
            using (var ok110 = await profile110Client.GetAsync("api/v1/updates/manifest.json"))
                if (ok110.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("110CN gateway must serve s9a1-110cn-v1 delta manifest.");
            await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), deltaManifest);
            using (var bad100 = await profile110Client.GetAsync("api/v1/updates/manifest.json"))
                if (bad100.StatusCode != HttpStatusCode.ServiceUnavailable) throw new InvalidOperationException("110CN gateway must reject s9a1-100cn-v1 manifest.");
            await profile110App.StopAsync();
            Console.WriteLine("Client update HTTP self-test passed (no MySQL).");

            async Task ExpectStatus(string path, HttpStatusCode expected)
            {
                using var response = await client.GetAsync(path);
                if (response.StatusCode != expected)
                    throw new InvalidOperationException($"{path}: expected {(int)expected}, got {(int)response.StatusCode}.");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

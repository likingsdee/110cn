using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Diagnostics;
using System.Security.Principal;
using DNF100.CloudLauncher;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class CloudRelayVerification
{
    internal static async Task RunAsync(Action<bool, string> check, bool verifyElevation = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Schannel server authentication needs a Windows-backed private key.
        // Reimporting the generated test key creates a temporary key container.
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null,
            X509KeyStorageFlags.DefaultKeySet);
        string pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
        int authenticated = 0;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        await using var app = builder.Build();
        app.UseWebSockets();
        app.Map("/api/v1/tunnel/{port:int}", async context =>
        {
            if (context.Request.Headers.Authorization != "Bearer relay-test-session"
                || !int.TryParse(context.Request.RouteValues["port"]?.ToString(), out int port)
                || !CloudRelay.Ports.Contains(port))
            {
                context.Response.StatusCode = 401;
                return;
            }
            Interlocked.Increment(ref authenticated);
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            byte[] buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var received = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
                        return;
                    }
                    await socket.SendAsync(buffer.AsMemory(0, received.Count), WebSocketMessageType.Binary,
                        received.EndOfMessage, context.RequestAborted);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException) { }
        });
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        var server = new Uri(addresses.Single());
        var bindings = CloudRelay.Ports.Select(port => (Local: 0, Remote: port)).ToArray();

        await using (var rejected = new CloudRelay(server, "relay-test-session", new string('0', 64), bindings))
        {
            bool blocked = false;
            try { await rejected.StartAsync(); }
            catch (WebSocketException) { blocked = true; }
            check(blocked && !rejected.Ready, "desktop relay rejects a wrong TLS certificate pin and releases listeners");
        }
        await using (var rejected = new CloudRelay(server, "wrong-session", pin, bindings))
        {
            bool blocked = false;
            try { await rejected.StartAsync(); }
            catch (WebSocketException) { blocked = true; }
            check(blocked && !rejected.Ready, "desktop relay rejects an unauthenticated channel tunnel");
        }

        await using var relay = new CloudRelay(server, "relay-test-session", pin, bindings);
        await relay.StartAsync();
        check(relay.Ready && authenticated == 1, "desktop relay becomes ready after authenticated remote channel probe");
        foreach (int remote in CloudRelay.Ports)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, relay.LocalPorts[remote]);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            byte[] payload = RandomNumberGenerator.GetBytes(96 * 1024 + remote % 997);
            await client.GetStream().WriteAsync(payload, deadline.Token);
            byte[] returned = new byte[payload.Length];
            await client.GetStream().ReadExactlyAsync(returned, deadline.Token);
            check(payload.AsSpan().SequenceEqual(returned), $"desktop relay preserves native byte stream on port {remote}");
        }
        check(authenticated == CloudRelay.Ports.Length+1, "all native connections and the readiness probe use authenticated WebSocket tunnels");

        await relay.DisposeAsync();
        check(!relay.Ready, "legacy relay disposal releases its listeners");
        await app.StopAsync();
    }

    internal static async Task VerifyElevatedClientAsync(CloudAttestation attestation, Action<bool, string> check)
    {
        using var identity = WindowsIdentity.GetCurrent();
        check(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
            "elevation regression starts with the normal desktop token");
        string result = Path.Combine(AppContext.BaseDirectory, "elevation-" + Guid.NewGuid().ToString("N") + ".txt");
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(CloudRelayVerification).Assembly.Location);
        foreach (string value in new[] { "--pipe-elevation-client", attestation.PipeName, attestation.Nonce, result })
            start.ArgumentList.Add(value);
        try
        {
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Elevation verification did not start.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await child.WaitForExitAsync(deadline.Token);
            string detail = File.Exists(result) ? await File.ReadAllTextAsync(result) : "No helper result";
            check(child.ExitCode == 0 && detail == "PASS", "same-user elevated native launcher accepts normal desktop pipe: " + detail);
        }
        finally { if (File.Exists(result)) File.Delete(result); }
    }
}

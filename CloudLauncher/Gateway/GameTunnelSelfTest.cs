using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Serve100.Host;

namespace HF100.CloudGateway;

internal static class GameTunnelSelfTest
{
    internal static async Task RunAsync(string directory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var database = await GatewayMySqlTestDatabase.CreateAsync(deadline.Token);
        await database.InitializeSharedAsync(deadline.Token);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using X509Certificate2 certificate = CreateCertificate(directory);
        await using var backend = new EchoBackend(key);
        var backendPorts = GameTunnel.Ports.ToDictionary(port => port, _ => backend.Port);
        await using WebApplication app = GatewayApplication.CreateSelfTest(database.ConnectionString,
            Convert.ToHexString(key), backendPorts, certificate);
        try
        {
            await app.StartAsync(deadline.Token);
            Uri address = new(app.Urls.Single());
            string certificateHash = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, received, _, _) =>
                    received != null && Convert.ToHexString(SHA256.HashData(received.RawData)) == certificateHash
            };
            using var client = new HttpClient(handler) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };

            GameTunnel tunnel = app.Services.GetRequiredService<GameTunnel>();
            bool[] probes = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => tunnel.IsReadyAsync(deadline.Token)));
            Check(probes.All(ready => ready) && backend.ProbeCount == 1, "concurrent readiness uses one cached backend admission");
            using (HttpResponseMessage response = await client.GetAsync("api/v1/info", deadline.Token))
            using (JsonDocument info = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token)))
                Check(response.IsSuccessStatusCode && info.RootElement.GetProperty("adapterReady").GetBoolean()
                    && info.RootElement.GetProperty("nativeTownProfile140").GetBoolean(), "backend native profile is advertised over HTTPS");

            LoginSession first = await RegisterAndLoginAsync(client, "tunnel_one", deadline.Token);
            LoginSession second = await RegisterAndLoginAsync(client, "tunnel_two", deadline.Token);
            Check(uint.TryParse(first.AccountMid,out uint firstId) && firstId>0
                &&uint.TryParse(second.AccountMid,out uint secondId) &&secondId>0 &&firstId!=secondId,
                "distinct gateway credentials retain distinct account identifiers");
            await VerifyLaunchAsync(client, first, deadline.Token);
            await VerifyLaunchAsync(client, second, deadline.Token);

            int admittedBefore = backend.AdmissionCount;
            using (var unauthorized = new HttpRequestMessage(HttpMethod.Get, "api/v1/tunnel/10019")
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            })
            {
                unauthorized.Headers.Connection.Add("Upgrade");
                unauthorized.Headers.Upgrade.Add(new("websocket"));
                unauthorized.Headers.Add("Sec-WebSocket-Version", "13");
                unauthorized.Headers.Add("Sec-WebSocket-Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));
                unauthorized.Headers.Authorization = new("Bearer", new string('0', 64));
                using HttpResponseMessage response = await client.SendAsync(unauthorized, deadline.Token);
                Check(response.StatusCode == HttpStatusCode.Unauthorized && backend.AdmissionCount == admittedBefore,
                    "invalid bearer cannot open a backend game connection");
            }

            using ClientWebSocket firstSocket = Socket(first.Token, certificateHash);
            using ClientWebSocket secondSocket = Socket(second.Token, certificateHash);
            Uri tunnelAddress = new UriBuilder(address) { Scheme = "wss", Path = "/api/v1/tunnel/10019" }.Uri;
            await Task.WhenAll(firstSocket.ConnectAsync(tunnelAddress, deadline.Token), secondSocket.ConnectAsync(tunnelAddress, deadline.Token));
            await Task.WhenAll(backend.WaitForAccountAsync("cloud:"+first.AccountMid, deadline.Token), backend.WaitForAccountAsync("cloud:"+second.AccountMid, deadline.Token));
            await Task.WhenAll(EchoAsync(firstSocket, 96 * 1024, deadline.Token), EchoAsync(secondSocket, 96 * 1024, deadline.Token));

            Task closed = WaitForCloseAsync(firstSocket, deadline.Token);
            using (var logout = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session"))
            {
                logout.Headers.Authorization = new("Bearer", first.Token);
                using HttpResponseMessage response = await client.SendAsync(logout, deadline.Token);
                Check(response.StatusCode == HttpStatusCode.NoContent, "logout revokes the authenticated session");
            }
            await closed;
            await backend.WaitForDisconnectAsync("cloud:"+first.AccountMid, deadline.Token);
            await EchoAsync(secondSocket, 4096, deadline.Token);
            using (HttpResponseMessage revoked = await client.PostAsJsonAsync("api/v1/launch", new { token = first.Token }, deadline.Token))
                Check(revoked.StatusCode == HttpStatusCode.Unauthorized, "revoked session cannot obtain another launch");
            Check(backend.Accounts.Contains("cloud:"+first.AccountMid) && backend.Accounts.Contains("cloud:"+second.AccountMid), "backend verifies both account-bound HMAC proofs");
            Console.WriteLine("PASS: MySQL credentials through real HTTPS login and launch, native profile negotiation, single-flight readiness, two-account WSS 96 KiB binary streams, invalid-token isolation and logout cancellation.");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static X509Certificate2 CreateCertificate(string directory)
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        string path = Path.Combine(directory, "tunnel-selftest.pfx");
        File.WriteAllBytes(path, generated.Export(X509ContentType.Pfx, password));
        return X509CertificateLoader.LoadPkcs12FromFile(path, password);
    }

    private static async Task<LoginSession> RegisterAndLoginAsync(HttpClient client, string account, CancellationToken token)
    {
        var credentials = new Credentials(account, "TransportSelfTest!6348");
        using HttpResponseMessage registration = await client.PostAsJsonAsync("api/v1/register", credentials, token);
        Check(registration.IsSuccessStatusCode, "transport account registration");
        using HttpResponseMessage login = await client.PostAsJsonAsync("api/v1/login", credentials, token);
        Check(login.IsSuccessStatusCode, "transport credential login");
        return await login.Content.ReadFromJsonAsync<LoginSession>(token) ?? throw new InvalidOperationException("Missing transport login session.");
    }

    private static async Task VerifyLaunchAsync(HttpClient client, LoginSession session, CancellationToken token)
    {
        using HttpResponseMessage launch = await client.PostAsJsonAsync("api/v1/launch", new { token = session.Token }, token);
        using JsonDocument result = JsonDocument.Parse(await launch.Content.ReadAsStringAsync(token));
        Check(launch.IsSuccessStatusCode && result.RootElement.GetProperty("accountMid").GetString() == session.AccountMid
            && result.RootElement.GetProperty("nativeTownProfile140").GetBoolean(), "authenticated launch preserves account and native field widths");
    }

    private static ClientWebSocket Socket(string token, string certificateHash)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate != null
            && Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())) == certificateHash;
        return socket;
    }

    private static async Task EchoAsync(ClientWebSocket socket, int bytes, CancellationToken token)
    {
        byte[] expected = RandomNumberGenerator.GetBytes(bytes);
        byte[] received = new byte[bytes];
        async Task ReadAsync()
        {
            int offset = 0;
            while (offset < received.Length)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(received.AsMemory(offset), token);
                Check(result.MessageType == WebSocketMessageType.Binary && result.Count > 0, "binary echo remains connected");
                offset += result.Count;
            }
        }
        await Task.WhenAll(socket.SendAsync(expected.AsMemory(), WebSocketMessageType.Binary, true, token).AsTask(), ReadAsync());
        Check(received.AsSpan().SequenceEqual(expected), "fragmented WebSocket and TCP data preserve every byte");
    }

    private static async Task WaitForCloseAsync(ClientWebSocket socket, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            ValueWebSocketReceiveResult result = await socket.ReceiveAsync(new byte[1].AsMemory(), timeout.Token);
            Check(result.MessageType == WebSocketMessageType.Close, "logout closes its WebSocket");
        }
        catch (WebSocketException) { }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
    }

    private sealed class EchoBackend : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly CloudTunnelAdmission admission;
        private readonly Task accepting;
        private readonly List<Task> connections = [];
        private readonly ConcurrentDictionary<string, TaskCompletionSource> opened = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, TaskCompletionSource> closed = new(StringComparer.Ordinal);
        private int probeCount;
        private int admissionCount;
        internal ConcurrentBag<string> Accounts { get; } = [];
        internal int Port { get; }
        internal int ProbeCount => Volatile.Read(ref probeCount);
        internal int AdmissionCount => Volatile.Read(ref admissionCount);

        internal EchoBackend(byte[] key)
        {
            admission = new CloudTunnelAdmission(key, nativeTownProfile140: true);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            accepting = AcceptAsync();
        }

        internal Task WaitForAccountAsync(string account, CancellationToken token) => Signal(opened, account).Task.WaitAsync(token);
        internal Task WaitForDisconnectAsync(string account, CancellationToken token) => Signal(closed, account).Task.WaitAsync(token);
        private static TaskCompletionSource Signal(ConcurrentDictionary<string, TaskCompletionSource> signals, string account) =>
            signals.GetOrAdd(account, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    Socket socket = await listener.AcceptSocketAsync(stop.Token);
                    connections.Add(EchoAsync(socket));
                }
            }
            catch (Exception error) when (stop.IsCancellationRequested && error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task EchoAsync(Socket socket)
        {
            string? account = null;
            using var stream = new NetworkStream(socket, ownsSocket: true);
            try
            {
                account = await admission.AuthenticateAsync(socket, stop.Token);
                Accounts.Add(account);
                Interlocked.Increment(ref admissionCount);
                if (account == "cloud:4294967295") Interlocked.Increment(ref probeCount);
                Signal(opened, account).TrySetResult();
                byte[] buffer = new byte[32768];
                while (true)
                {
                    int count = await stream.ReadAsync(buffer, stop.Token);
                    if (count == 0) return;
                    await stream.WriteAsync(buffer.AsMemory(0, count), stop.Token);
                }
            }
            catch (Exception error) when (error is IOException or SocketException || stop.IsCancellationRequested && error is OperationCanceledException or ObjectDisposedException) { }
            finally
            {
                if (account != null) Signal(closed, account).TrySetResult();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
            await accepting;
            await Task.WhenAll(connections).WaitAsync(TimeSpan.FromSeconds(5));
            stop.Dispose();
        }
    }
}

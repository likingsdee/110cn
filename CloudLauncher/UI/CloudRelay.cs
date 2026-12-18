using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;

namespace DNF100.CloudLauncher;

internal sealed class CloudRelay : IAsyncDisposable
{
    internal static readonly int[] Ports = [7001, 10019, 10501, 10252, 10063, 10023, 10032, 10045, 10050, 10054, 10066, 10067, 10069, 10071, 10072, 10073, 10074, 10075, 10076];
    private readonly Uri server;
    private readonly string token;
    private readonly string certificatePin;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<(TcpListener Listener, int RemotePort)> listeners = [];
    private readonly IReadOnlyList<(int Local, int Remote)> bindings;
    private readonly List<Task> acceptLoops = [];
    private readonly ConcurrentDictionary<long, Task> connections = new();
    private readonly SemaphoreSlim capacity = new(64);
    private long connectionId;

    internal CloudRelay(Uri server, string token, string certificatePin, IReadOnlyList<(int Local, int Remote)>? bindings = null)
    {
        this.server = server;
        this.token = token;
        this.certificatePin = certificatePin;
        this.bindings = bindings ?? Ports.Select(port => (port, port)).ToArray();
    }

    internal bool Ready => listeners.Count == Ports.Length && !stopping.IsCancellationRequested;
    internal IReadOnlyDictionary<int, int> LocalPorts => listeners.ToDictionary(
        item => item.RemotePort, item => ((IPEndPoint)item.Listener.LocalEndpoint).Port);

    internal async Task StartAsync()
    {
        try
        {
            foreach (var binding in bindings)
            {
                var listener = new TcpListener(IPAddress.Loopback, binding.Local);
                listener.ExclusiveAddressUse = true;
                listener.Start(32);
                listeners.Add((listener, binding.Remote));
            }
            // A real authenticated channel tunnel verifies the remote game host
            // before the native launcher may consume the local relay endpoints.
            using (var probe = CreateWebSocket())
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                await probe.ConnectAsync(TunnelUri(7001), timeout.Token);
                await probe.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ready", timeout.Token);
            }
            foreach (var item in listeners)
                acceptLoops.Add(AcceptAsync(item.Listener, item.RemotePort));
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            await DisposeAsync();
            throw new InvalidOperationException("本机游戏端口已被占用，请先关闭当前客户端或本机服务端。", error);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    private ClientWebSocket CreateWebSocket()
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate is null) return false;
            if (certificate is X509Certificate2 certificate2)
                return CloudBackend.IsCertificateTrusted(certificate2, errors, certificatePin);
            using var converted = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return CloudBackend.IsCertificateTrusted(converted, errors, certificatePin);
        };
        return socket;
    }

    private Uri TunnelUri(int port) => new UriBuilder(server)
    {
        Scheme = "wss",
        Path = $"/api/v1/tunnel/{port}",
        Query = ""
    }.Uri;

    private async Task AcceptAsync(TcpListener listener, int remotePort)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await capacity.WaitAsync(stopping.Token);
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stopping.Token); }
                catch { capacity.Release(); throw; }
                long id = Interlocked.Increment(ref connectionId);
                var connection = RelayAsync(client, remotePort);
                connections[id] = connection;
                _ = connection.ContinueWith(completed =>
                {
                    connections.TryRemove(id, out _);
                    capacity.Release();
                }, TaskScheduler.Default);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopping closes this relay's listeners and accepted sockets only.
        }
    }

    private async Task RelayAsync(TcpClient client, int port)
    {
        using (client)
        using (var socket = CreateWebSocket())
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
        {
            try
            {
                client.NoDelay = true;
                cancellation.CancelAfter(TimeSpan.FromSeconds(12));
                await socket.ConnectAsync(TunnelUri(port), cancellation.Token);
                cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
                using NetworkStream stream = client.GetStream();
                Task outgoing = SendAsync(stream, socket, cancellation.Token);
                Task incoming = ReceiveAsync(socket, stream, cancellation.Token);
                await Task.WhenAny(outgoing, incoming);
                await cancellation.CancelAsync();
                try { await Task.WhenAll(outgoing, incoming); }
                catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException) { }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or SocketException)
            {
                // A failed authenticated tunnel closes its native connection.
                // The native game's existing disconnect path reports the loss.
            }
        }
    }

    private static async Task SendAsync(NetworkStream source, ClientWebSocket destination, CancellationToken cancellation)
    {
        byte[] buffer = new byte[32 * 1024];
        while (true)
        {
            int count = await source.ReadAsync(buffer, cancellation);
            if (count == 0) return;
            await destination.SendAsync(buffer.AsMemory(0, count), WebSocketMessageType.Binary, true, cancellation);
        }
    }

    private static async Task ReceiveAsync(ClientWebSocket source, NetworkStream destination, CancellationToken cancellation)
    {
        byte[] buffer = new byte[32 * 1024];
        while (true)
        {
            var received = await source.ReceiveAsync(buffer.AsMemory(), cancellation);
            if (received.MessageType == WebSocketMessageType.Close) return;
            if (received.MessageType != WebSocketMessageType.Binary)
                throw new InvalidDataException("云服游戏隧道返回了不匹配的数据类型。");
            if (received.Count > 0)
                await destination.WriteAsync(buffer.AsMemory(0, received.Count), cancellation);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!stopping.IsCancellationRequested)
            await stopping.CancelAsync();
        foreach (var item in listeners) item.Listener.Stop();
        listeners.Clear();
        await Task.WhenAll(acceptLoops);
        await Task.WhenAll(connections.Values);
    }
}

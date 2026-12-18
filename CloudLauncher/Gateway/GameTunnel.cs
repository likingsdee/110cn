using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Diagnostics;
using Serve100.Host;
using DNF100.CloudLauncher;

namespace HF100.CloudGateway;

internal sealed class GameTunnel : IDisposable
{
    internal const string Profile = "s9a1-100cn-v1";
    // Released launchers validate the complete port set before starting the game.
    internal static int[] AdmissionPorts(bool sirocoGuideChannel, bool ozmaGuideChannel = false)
    {
        if (!sirocoGuideChannel) return CloudDirectPorts.Legacy.ToArray();
        return (ozmaGuideChannel ? CloudDirectPorts.Current : CloudDirectPorts.Siroco).ToArray();
    }
    internal static readonly int[] Ports = CloudDirectPorts.Current;
    private readonly byte[]? key;
    private readonly IReadOnlyDictionary<int,int>? testBackendPorts;
    private readonly ILogger<GameTunnel>? logger;
    private readonly SemaphoreSlim slots = new(512, 512);
    private int nativeTownProfile140;
    private readonly SemaphoreSlim readinessGate=new(1,1);
    private long lastProbeAt;
    private bool lastReady;
    internal bool NativeTownProfile140=>Volatile.Read(ref nativeTownProfile140)==1;

    internal GameTunnel(string? configuredKey,IReadOnlyDictionary<int,int>? testBackendPorts=null,ILogger<GameTunnel>? logger=null)
    {
        key = string.IsNullOrEmpty(configuredKey) ? null : CloudTunnelTicket.ReadKey(configuredKey);
        if(testBackendPorts is not null && (testBackendPorts.Count!=Ports.Length || Ports.Any(port=>
            !testBackendPorts.TryGetValue(port,out int mapped)||mapped is <1 or >65535)))
            throw new ArgumentException("Test backend mapping must contain every logical game port.",nameof(testBackendPorts));
        this.testBackendPorts=testBackendPorts?.ToDictionary(pair=>pair.Key,pair=>pair.Value);
        this.logger=logger;
    }

    internal async Task<bool> IsReadyAsync(CancellationToken token)
    {
        if (key is null) return false;
        await readinessGate.WaitAsync(token);
        try
        {
            long now=Environment.TickCount64;
            if(lastProbeAt!=0 && now-lastProbeAt<1000)return lastReady;
            try
            {
                // Channel admission has no game login or persistent account effects.
                using TcpClient client = await ConnectAsync(7001, "cloud:4294967295", token);
                lastReady=true;
            }
            catch (Exception error) when (error is SocketException or IOException or OperationCanceledException)
            {
                lastReady=false;
            }
            lastProbeAt=Environment.TickCount64;
            return lastReady;
        }
        finally
        {
            readinessGate.Release();
        }
    }

    private async Task<TcpClient> ConnectAsync(int port, string account, CancellationToken token,IPAddress? peer=null)
    {
        if (key is null) throw new IOException("Game admission key is not configured.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            int backendPort=testBackendPorts is null?port:testBackendPorts[port];
            await client.ConnectAsync(IPAddress.Loopback, backendPort, timeout.Token);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(CloudTunnelTicket.Create(key, account, DateTimeOffset.UtcNow,peer), timeout.Token);
            byte[] acknowledgement = new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
            await stream.ReadExactlyAsync(acknowledgement, timeout.Token);
            byte profile=acknowledgement[^2];
            acknowledgement[^2]=(byte)'0';
            if (Encoding.ASCII.GetString(acknowledgement) != CloudTunnelTicket.Accepted || profile is not ((byte)'0' or (byte)'1'))
                throw new IOException("Game admission profile mismatch.");
            Volatile.Write(ref nativeTownProfile140,profile==(byte)'1'?1:0);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal async Task HandleAsync(HttpContext context, int port, SessionStore sessions)
    {
        string? authorization = context.Request.Headers.Authorization.FirstOrDefault();
        string? token = authorization?.StartsWith("Bearer ", StringComparison.Ordinal) == true ? authorization[7..] : null;
        if (!sessions.TryGet(token, out SessionStore.Session session))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (!Ports.Contains(port) || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!slots.Wait(0))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        bool ownsAccountSlot = false;
        string tunnelId=Guid.NewGuid().ToString("N"),reason="NotOpened",errorType="None",socketError="None";
        long started=Stopwatch.GetTimestamp();var traffic=new Traffic();bool warning=false;
        bool? cancelledBeforeCleanup=null;
        try
        {
            ownsAccountSlot = session.TunnelSlots.Wait(0);
            if (!ownsAccountSlot)
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, session.Stop);
            using TcpClient client = await ConnectAsync(port, "cloud:" + session.Mid, stop.Token,context.Connection.RemoteIpAddress);
            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            reason="Opened";
            logger?.LogInformation("TunnelOpened TunnelId={TunnelId} Port={Port}",tunnelId,port);
            NetworkStream stream = client.GetStream();
            Task receive = FromDesktopAsync(socket, stream, traffic, stop.Token);
            Task send = ToDesktopAsync(stream, socket, traffic, stop.Token);
            try
            {
                Task completed=await Task.WhenAny(receive, send);
                await completed; // Observe the first pump failure before cancellation obscures its cause.
                reason=completed==receive?"ClientClose":"BackendEof";
            }
            catch
            {
                cancelledBeforeCleanup=context.RequestAborted.IsCancellationRequested||session.Stop.IsCancellationRequested;
                throw;
            }
            finally
            {
                await stop.CancelAsync();
                client.Dispose();
                socket.Abort();
                try { await Task.WhenAll(receive, send); }
                catch (Exception error) when (error is IOException or SocketException or WebSocketException or OperationCanceledException or ObjectDisposedException) { }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            errorType=error.GetType().Name;
            SocketException? network=error as SocketException??error.InnerException as SocketException;
            socketError=network?.SocketErrorCode.ToString()??"None";
            bool cancelled=cancelledBeforeCleanup??(context.RequestAborted.IsCancellationRequested||session.Stop.IsCancellationRequested);
            reason=cancelled?"SessionOrRequestCancelled":network is not null?"SocketError":error is OperationCanceledException?"BackendConnectTimeout":error is WebSocketException?"WebSocketError":"BackendIoError";
            warning=!cancelled;
            if (!context.Response.HasStarted) context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
        finally
        {
            if (ownsAccountSlot) session.TunnelSlots.Release();
            slots.Release();
            if(ownsAccountSlot)
                logger?.Log(warning?LogLevel.Warning:LogLevel.Information,
                    "TunnelClosed TunnelId={TunnelId} Port={Port} Reason={Reason} DurationMs={DurationMs} BytesFromDesktop={BytesFromDesktop} BytesToDesktop={BytesToDesktop} ErrorType={ErrorType} SocketError={SocketError}",
                    tunnelId,port,reason,Stopwatch.GetElapsedTime(started).TotalMilliseconds,traffic.FromDesktop,traffic.ToDesktop,errorType,socketError);
        }
    }

    private sealed class Traffic {internal long FromDesktop;internal long ToDesktop;}

    private static async Task FromDesktopAsync(WebSocket socket, NetworkStream stream, Traffic traffic, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        while (true)
        {
            ValueWebSocketReceiveResult result = await socket.ReceiveAsync(buffer.AsMemory(), token);
            if (result.MessageType == WebSocketMessageType.Close) return;
            if (result.MessageType != WebSocketMessageType.Binary) throw new IOException("Binary game stream required.");
            await stream.WriteAsync(buffer.AsMemory(0, result.Count), token);
            traffic.FromDesktop+=result.Count;
        }
    }

    private static async Task ToDesktopAsync(NetworkStream stream, WebSocket socket, Traffic traffic, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, token);
            if (count == 0) return;
            await socket.SendAsync(buffer.AsMemory(0, count), WebSocketMessageType.Binary, true, token);
            traffic.ToDesktop+=count;
        }
    }

    public void Dispose()
    {
        slots.Dispose();
        readinessGate.Dispose();
    }
}

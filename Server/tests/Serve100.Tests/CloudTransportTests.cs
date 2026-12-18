using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CloudTransportTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Cloud tickets bind canonical accounts and reject tampering and expiry", Tickets);
        yield return ("Cloud TCP admission precedes lifecycle and excludes proof bytes from diagnostics", Admission);
        yield return ("Cloud TCP rejects a reused proof before lifecycle admission", Replay);
    }

    private static Task Tickets()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] ticket = CloudTunnelTicket.Create(key, "cloud:42", now);
        Check.Equal("cloud:42", CloudTunnelTicket.Verify(key, ticket, now).Account);
        byte[] tampered = (byte[])ticket.Clone();
        tampered[CloudTunnelTicket.Prefix.Length + 6] = (byte)'9';
        ExpectRejected(() => CloudTunnelTicket.Verify(key, tampered, now));
        ExpectRejected(() => CloudTunnelTicket.Verify(key, ticket, now.AddSeconds(16)));
        ExpectRejected(() => CloudTunnelTicket.Verify(key, ticket, now.AddMinutes(-1)));
        ExpectRejected(() => CloudTunnelTicket.Verify(RandomNumberGenerator.GetBytes(32), ticket, now));
        Check.True(!CloudTunnelTicket.ValidAccount("cloud:01"));
        Check.True(!CloudTunnelTicket.ValidAccount("local"));
        return Task.CompletedTask;
    }

    private static void ExpectRejected(Action operation)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid cloud admission proof was accepted.");
    }

    private static async Task Admission()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var sink = new MemorySink();
        var lifecycle = new CaptureLifecycle();
        await using var server = Server(key, sink, lifecycle);
        await server.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.GamePort);
        byte[] ticket = CloudTunnelTicket.Create(key, "cloud:42", DateTimeOffset.UtcNow);
        NetworkStream stream = client.GetStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(ticket.AsMemory(0, 8), timeout.Token);
        Check.True(!lifecycle.Opened.Task.IsCompleted);
        await stream.WriteAsync(ticket.AsMemory(8), timeout.Token);
        byte[] accepted = new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
        await stream.ReadExactlyAsync(accepted, timeout.Token);
        Check.Equal(CloudTunnelTicket.Accepted, Encoding.ASCII.GetString(accepted));
        Check.Equal("cloud:42", await lifecycle.Opened.Task.WaitAsync(timeout.Token));
        client.Dispose();
        await server.StopAsync();
        Check.True(sink.Traces.All(trace => trace.Raw.Length == 0));
        Check.True(sink.Traces.All(trace => !(trace.Detail ?? "").Contains(Encoding.ASCII.GetString(ticket), StringComparison.Ordinal)));
    }

    private static async Task Replay()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var lifecycle = new CaptureLifecycle();
        await using var server = Server(key, new MemorySink(), lifecycle);
        await server.StartAsync();
        byte[] proof = CloudTunnelTicket.Create(key, "cloud:42", DateTimeOffset.UtcNow);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var first = new TcpClient();
        await first.ConnectAsync(IPAddress.Loopback, server.ChannelPort, timeout.Token);
        await first.GetStream().WriteAsync(proof, timeout.Token);
        byte[] acknowledgement = new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
        await first.GetStream().ReadExactlyAsync(acknowledgement, timeout.Token);
        await lifecycle.Opened.Task.WaitAsync(timeout.Token);
        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, server.ChannelPort, timeout.Token);
        await second.GetStream().WriteAsync(proof, timeout.Token);
        try
        {
            int count = await second.GetStream().ReadAsync(acknowledgement, timeout.Token);
            Check.Equal(0, count);
        }
        catch (IOException) { }
        Check.Equal(1, lifecycle.Count);
    }

    private static TcpServer Server(byte[] key, MemorySink sink, CaptureLifecycle lifecycle) => new(
        new ServerOptions { ChannelPort = 0, GamePort = 0 }, RouteRegistry.Foundation(), sink,
        NullLogger.Instance, lifecycle: lifecycle, cloudAdmission: new CloudTunnelAdmission(key));

    private sealed class CaptureLifecycle : IConnectionLifecycle
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public TaskCompletionSource<string> Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token)
        {
            Interlocked.Increment(ref count);
            Opened.TrySetResult(context.AuthenticatedAccount);
            return ValueTask.CompletedTask;
        }
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }
}

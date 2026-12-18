using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class LongTaskTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Long-lived real TCP disconnect cancels work and releases leased resources", Disconnect);
        yield return ("Long-lived TCP stop drains a backpressured receive batch and releases ports", BackpressuredStop);
        yield return ("Long-lived full session queue cancellation drains pending commands and resources", QueueCancel);
        yield return ("Noncooperative late TCP work releases resources without publishing into replacement session", LateReplacement);
        yield return ("Repeated session and server Dispose callers all join asynchronous resource cleanup", RepeatedDispose);
    }

    private static ServerOptions Options() => new()
    { ChannelPort = 0, GamePort = 0, ReceiveQueueCapacity = 1, SendQueueCapacity = 1, SessionQueueCapacity = 1 };

    private static TcpServer Server(MemorySink sink, Func<GameSession> factory) =>
        new(Options(), RouteRegistry.Foundation(), sink, NullLogger.Instance, factory);

    private static async Task<Socket> Client(int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await socket.ConnectAsync(IPAddress.Loopback, port);
        return socket;
    }

    private static Task Write(Socket client, byte[] raw) => CounterTests.Write(client, raw);
    private static byte[] Frame() => ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");
    private static Task Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10));

    private static async Task Disconnect()
    {
        var work = new ResourceExecutor("disconnect"); var sink = new MemorySink(); GameSession? session = null;
        await using var server = Server(sink, () => session = new GameSession(1, work));
        await server.StartAsync(); using var client = await Client(server.GamePort);
        await Write(client, Frame()); await Wait(work.Started.Task);
        Check.Equal(1, work.ActiveLeases); Check.Equal(1, work.ActiveRegistrations); Check.True(!session!.Completion.IsCompleted);
        client.Shutdown(SocketShutdown.Both); client.Dispose();
        await Wait(work.CancellationObserved.Task); await Wait(work.Cleaned.Task);
        await Check.Eventually(() => server.ActiveConnections == 0);
        Check.True(!session.Snapshot.Active); Check.Equal(0L, session.Snapshot.ProcessedCommands);
        Released(work); Check.Equal(1, work.Calls); Check.Equal(1, sink.Count("CanceledDuringDispatch"));
        Check.Equal(0, sink.Count("ConnectionFailure"));
    }

    private static async Task BackpressuredStop()
    {
        var work = new ResourceExecutor("server-stop"); var sink = new MemorySink(); GameSession? session = null;
        await using var server = Server(sink, () => session = new GameSession(1, work));
        await server.StartAsync(); using var client = await Client(server.GamePort);
        int channelPort = server.ChannelPort, gamePort = server.GamePort;
        await Write(client, Frame()); await Wait(work.Started.Task);
        await Write(client, Enumerable.Range(0, 4).SelectMany(_ => Frame()).ToArray());
        await Check.Eventually(() => sink.Count("Received") == 5);
        await Wait(server.StopAsync()); await Wait(work.CancellationObserved.Task);
        Check.Equal(0, server.ActiveConnections); Check.Equal(1L, server.ClosedConnections);
        Check.True(session!.Completion.IsCompletedSuccessfully); Check.Equal(0L, session.Snapshot.ProcessedCommands);
        Check.Equal(1, work.Calls); Released(work); Bind(channelPort); Bind(gamePort);
        Check.Equal(5, sink.Traces.Count(t => t.Outcome.StartsWith("Canceled", StringComparison.Ordinal)));
        Check.Equal(0, sink.Count("ConnectionFailure"));
    }

    private static async Task QueueCancel()
    {
        var work = new ResourceExecutor("session-full", holdCleanup: true);
        await using var session = new GameSession(1, work);
        Task<SessionResult> running = session.SubmitAsync(new ObserveFrameCommand("long-running"));
        await Wait(work.Started.Task);
        Task<SessionResult> queued = session.SubmitAsync(new ObserveFrameCommand("queued"));
        Task<SessionResult> backpressured = session.SubmitAsync(new ObserveFrameCommand("waiting-for-capacity"));
        try
        {
            await Check.Eventually(() => session.QueuedCommands == 1);
            Check.True(!backpressured.IsCompleted); session.Cancel(); await Wait(work.CleanupStarted.Task);
            foreach (Task<SessionResult> pending in new[] { running, queued, backpressured })
                await Check.ThrowsAsync<OperationCanceledException>(async () => await pending);
            Check.True(!session.Completion.IsCompleted, "Worker completion must include finally cleanup");
            Check.True(!session.Snapshot.Active); Check.Equal(0L, session.Snapshot.ProcessedCommands);
        }
        finally { work.AllowCleanup.TrySetResult(); }
        await Wait(session.Completion); Check.Equal(0, session.QueuedCommands); Check.Equal(1, work.Calls); Released(work);
        await Check.ThrowsAsync<OperationCanceledException>(async () => await session.SubmitAsync(new ObserveFrameCommand("after-close")));
    }

    private static async Task LateReplacement()
    {
        var work = new ResourceExecutor("late-replacement", ignoreCancellation: true);
        var sink = new MemorySink(); var sessions = new ConcurrentQueue<GameSession>(); int created = 0;
        await using var server = Server(sink, () =>
        {
            var session = new GameSession(1, Interlocked.Increment(ref created) == 1 ? work : new FoundationExecutor());
            sessions.Enqueue(session); return session;
        });
        await server.StartAsync(); using var old = await Client(server.GamePort);
        await Write(old, Frame()); await Wait(work.Started.Task); GameSession oldSession = sessions.Single();
        try
        {
            old.Shutdown(SocketShutdown.Both); old.Dispose();
            await Check.Eventually(() => !oldSession.Snapshot.Active);
            Check.True(!oldSession.Completion.IsCompleted, "Noncooperative executor must remain tracked until it actually exits");
            Check.Equal(1, work.ActiveLeases);
            using var replacement = await Client(server.GamePort); await Write(replacement, Frame());
            await Check.Eventually(() => sessions.Count == 2 && sessions.Last().Snapshot.ProcessedCommands == 1);
            GameSession newSession = sessions.Last(); SessionSnapshot before = newSession.Snapshot;
            work.ReleaseWork.TrySetResult(); await Wait(oldSession.Completion); await Wait(work.Cleaned.Task);
            Check.Equal(before, newSession.Snapshot); Check.True(newSession.Snapshot.Active);
            Check.Equal(0L, oldSession.Snapshot.ProcessedCommands); Check.Equal<string?>(null, oldSession.Snapshot.LastCommand);
            Check.True(oldSession.Id != newSession.Id); Released(work);
            await Check.Eventually(() => server.ClosedConnections == 1);
            Check.Equal(0, sink.Count("ConnectionFailure"));
        }
        finally { work.ReleaseWork.TrySetResult(); }
    }

    private static async Task RepeatedDispose()
    {
        var sessionWork = new ResourceExecutor("session-dispose", holdCleanup: true);
        var session = new GameSession(1, sessionWork);
        Task<SessionResult> pending = session.SubmitAsync(new ObserveFrameCommand("indefinite"));
        await Wait(sessionWork.Started.Task);
        Task first = session.DisposeAsync().AsTask(); Task? second = null;
        try
        {
            await Wait(sessionWork.CleanupStarted.Task); second = session.DisposeAsync().AsTask();
            Check.True(!first.IsCompleted, "First Dispose must wait for resource cleanup");
            Check.True(!second.IsCompleted, "Every Dispose caller must wait for the same resource cleanup");
            Check.Equal(1, sessionWork.ActiveLeases);
        }
        finally { sessionWork.AllowCleanup.TrySetResult(); await Wait(first); if (second != null) await Wait(second); }
        await Check.ThrowsAsync<OperationCanceledException>(async () => await pending);
        await session.DisposeAsync(); Check.True(session.Completion.IsCompletedSuccessfully); Released(sessionWork);

        var serverWork = new ResourceExecutor("server-dispose", holdCleanup: true); var sink = new MemorySink();
        var server = Server(sink, () => new GameSession(1, serverWork)); await server.StartAsync();
        int channelPort = server.ChannelPort, gamePort = server.GamePort;
        using var client = await Client(gamePort); await Write(client, Frame()); await Wait(serverWork.Started.Task);
        Task serverFirst = server.DisposeAsync().AsTask(); Task? serverSecond = null;
        try
        {
            await Wait(serverWork.CleanupStarted.Task); serverSecond = server.DisposeAsync().AsTask();
            Check.True(!serverFirst.IsCompleted, "Server Dispose must join the executor's asynchronous finally");
            Check.True(!serverSecond.IsCompleted, "Repeated server Dispose cannot return before connection resources are released");
            Check.Equal(1, serverWork.ActiveLeases);
        }
        finally { serverWork.AllowCleanup.TrySetResult(); await Wait(serverFirst); if (serverSecond != null) await Wait(serverSecond); }
        await server.DisposeAsync(); Check.Equal(0, server.ActiveConnections); Released(serverWork); Bind(channelPort); Bind(gamePort);
        Check.Equal(0, sink.Count("ConnectionFailure"));
    }

    private static void Bind(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, port)); Check.True(true);
    }

    private static void Released(ResourceExecutor work)
    {
        Check.True(work.Cleaned.Task.IsCompletedSuccessfully); Check.Equal(0, work.ActiveLeases);
        Check.Equal(0, work.ActiveRegistrations); Check.Equal(1, work.Rented); Check.Equal(1, work.Returned);
        Check.Equal(1, work.RegistrationsDisposed); Check.Equal(1, work.HandlesDisposed);
        // An exclusive handle proves the executor did not just report disposal while retaining the file.
        using (var reopened = new FileStream(work.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check.True(reopened.CanWrite);
        Check.True(File.Exists(work.Path));
    }

    private sealed class ResourceExecutor : ICommandExecutor
    {
        private readonly bool _holdCleanup, _ignoreCancellation;
        public string Path { get; }
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource CancellationObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource CleanupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource AllowCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseWork = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cleaned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls, ActiveLeases, ActiveRegistrations, Rented, Returned, RegistrationsDisposed, HandlesDisposed;

        public ResourceExecutor(string name, bool holdCleanup = false, bool ignoreCancellation = false)
        {
            _holdCleanup = holdCleanup; _ignoreCancellation = ignoreCancellation;
            Path = System.IO.Path.Combine(Program.Work, $"long-task-{name}-{Guid.NewGuid():N}.lease");
        }

        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var file = new FileStream(Path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            byte[] rented = ArrayPool<byte>.Shared.Rent(4096); Interlocked.Increment(ref Rented); Interlocked.Increment(ref ActiveLeases);
            // The registration is a real owned resource; it must be disposed even when work ignored cancellation.
            CancellationTokenRegistration registration = token.Register(() => CancellationObserved.TrySetResult());
            Interlocked.Increment(ref ActiveRegistrations);
            try
            {
                file.WriteByte(0x5A); Started.TrySetResult();
                // This promise has no timer or automatic completion. Cooperative work only exits on cancellation;
                // the late-work case deliberately waits until the test releases it after replacement succeeds.
                if (_ignoreCancellation) await ReleaseWork.Task;
                else await ReleaseWork.Task.WaitAsync(token);
                return new CommandEffect("ForbiddenLatePublish");
            }
            catch (OperationCanceledException) { CancellationObserved.TrySetResult(); throw; }
            finally
            {
                CleanupStarted.TrySetResult();
                if (_holdCleanup) await AllowCleanup.Task;
                registration.Dispose(); Interlocked.Decrement(ref ActiveRegistrations); Interlocked.Increment(ref RegistrationsDisposed);
                file.Dispose(); Interlocked.Increment(ref HandlesDisposed);
                ArrayPool<byte>.Shared.Return(rented); Interlocked.Increment(ref Returned); Interlocked.Decrement(ref ActiveLeases);
                Cleaned.TrySetResult();
            }
        }
    }
}

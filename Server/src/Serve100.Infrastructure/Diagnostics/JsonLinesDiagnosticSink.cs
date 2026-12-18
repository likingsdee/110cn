using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Serve100.Game;

namespace Serve100.Infrastructure.Diagnostics;

/// <summary>Complete frame capture with bounded record backpressure and one-second buffered flush windows.
/// RecordAsync acknowledges queue acceptance; Completion/DisposeAsync report writer failures.
/// Flush makes buffered capture visible, but does not guarantee persistence across power loss.</summary>
public sealed class JsonLinesDiagnosticSink : IDiagnosticSink, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions=new(){MaxDepth=1024};
    private readonly Channel<FrameTrace> _queue;
    private readonly Task _writer;
    public Task Completion => _writer;
    public JsonLinesDiagnosticSink(string path, int capacity = 64, string? ownedRoot = null)
        : this(null, OpenFile(path, ownedRoot), TimeProvider.System, TimeSpan.FromSeconds(1), capacity)
    {
    }
    internal JsonLinesDiagnosticSink(Func<Stream> openOutput, TimeProvider timeProvider, TimeSpan flushInterval, int capacity = 64)
        : this(openOutput, null, timeProvider, flushInterval, capacity) { }
    private JsonLinesDiagnosticSink(Func<Stream>? openOutput, Func<BoundedLogFile>? openBounded,
        TimeProvider timeProvider, TimeSpan flushInterval, int capacity)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (openOutput is null && openBounded is null) throw new ArgumentNullException(nameof(openOutput));
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (flushInterval <= TimeSpan.Zero || flushInterval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(flushInterval));
        _queue = Channel.CreateBounded<FrameTrace>(new BoundedChannelOptions(capacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        _writer = WriteAsync(openOutput, openBounded, timeProvider, flushInterval);
    }
    private static Func<BoundedLogFile> OpenFile(string path, string? ownedRoot)
    {
        string fullPath = Path.GetFullPath(path);
        return ownedRoot is null ? () => BoundedLogFile.OpenStandalone(fullPath)
            : () => new BoundedLogFile(Path.GetFullPath(ownedRoot), fullPath, "frames");
    }
    public async ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken)
    {
        if (_writer.IsCompleted) await _writer; // Propagate disk failure, never silently discard traces.
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = trace with
        {
            Raw = (byte[])trace.Raw.Clone(),
            Payload = trace.Payload is {} payload ? payload with
            {
                Body = payload.Body is {} body ? (byte[])body.Clone() : null,
                PlainBody = payload.PlainBody is {} plain ? (byte[])plain.Clone() : null
            } : null
        };
        try { await _queue.Writer.WriteAsync(snapshot, cancellationToken); }
        catch (ChannelClosedException)
        {
            // A write/flush/open failure may close the channel before its owner finishes cleanup.
            await _writer;
            throw;
        }
        if (_writer.IsCompleted) await _writer;
    }
    private async Task WriteAsync(Func<Stream>? openOutput, Func<BoundedLogFile>? openBounded,
        TimeProvider timeProvider, TimeSpan flushInterval)
    {
        Stream? stream = null;
        StreamWriter? output = null;
        BoundedLogFile? bounded = null;
        Task<bool>? ready = null;
        Task? flushDelay = null;
        CancellationTokenSource? flushCancellation = null;
        Exception? failure = null;
        try
        {
            if (openBounded is not null) bounded = openBounded();
            else
            {
                stream = openOutput!();
                output = new StreamWriter(stream, new UTF8Encoding(false, true), 8192, leaveOpen: true);
            }
            while (true)
            {
                // Check before taking another record so a continuously busy queue cannot starve flush.
                if (flushDelay?.IsCompleted == true)
                {
                    await flushDelay;
                    if (bounded is not null) bounded.Flush(); else await output!.FlushAsync();
                    flushCancellation!.Dispose();
                    flushCancellation = null;
                    flushDelay = null;
                }
                if (!_queue.Reader.TryRead(out var trace))
                {
                    // Reuse the readiness wait when the deadline wins; never leave another waiter behind.
                    ready ??= _queue.Reader.WaitToReadAsync().AsTask();
                    if (flushDelay is not null && !ready.IsCompleted)
                    {
                        await Task.WhenAny(ready, flushDelay);
                        continue;
                    }
                    if (!await ready) break;
                    ready = null;
                    continue;
                }
                // Only unflushed records own a timer. Small idle captures still become visible on time.
                if (flushDelay is null)
                {
                    flushCancellation = new CancellationTokenSource();
                    flushDelay = Task.Delay(flushInterval, timeProvider, flushCancellation.Token);
                }
                string line = JsonSerializer.Serialize(new
                {
                    trace.Time, trace.Connection, trace.Transport, trace.Direction, trace.Class, trace.Opcode,
                    RawHex = Convert.ToHexString(trace.Raw), Length = trace.Raw.Length, trace.Outcome, trace.Detail,
                    Sequence = trace.Payload?.Sequence, Compressed = trace.Payload?.Compressed,
                    BodyHex = trace.Payload?.Body is {} body ? Convert.ToHexString(body) : null,
                    BodyLength = trace.Payload?.Body?.Length,
                    PlainBodyHex = trace.Payload?.PlainBody is {} plain ? Convert.ToHexString(plain) : null,
                    PlainBodyLength = trace.Payload?.PlainBody?.Length,
                    PlainBodyEncoding = trace.Payload?.PlainBodyEncoding,
                    DecodeStatus = trace.Payload?.DecodeStatus ?? (trace.Raw.Length==0 ? "NotApplicable" : "NotDecoded"),
                    DecodeError = trace.Payload?.DecodeError, ParseError = trace.Payload?.ParseError,
                    trace.Context, trace.Exception
                },JsonOptions);
                if (bounded is not null) bounded.AppendRecord(Encoding.UTF8.GetBytes(line + Environment.NewLine));
                else await output!.WriteLineAsync(line);
            }
        }
        catch (Exception ex) { failure = ex; _queue.Writer.TryComplete(ex); }
        finally
        {
            if (flushCancellation is not null)
            {
                flushCancellation.Cancel();
                try { await flushDelay!; } catch (OperationCanceledException) { }
                flushCancellation.Dispose();
            }
            if (ready is not null)
            {
                try { await ready; } catch (Exception) when (failure is not null) { }
            }
            // Dispose flushes the drained tail. Preserve the first failure if cleanup also fails.
            if (output is not null)
            {
                try { await output.DisposeAsync(); }
                catch (Exception ex) { failure ??= ex; _queue.Writer.TryComplete(failure); }
            }
            if (stream is not null)
            {
                try { await stream.DisposeAsync(); }
                catch (Exception ex) { failure ??= ex; _queue.Writer.TryComplete(failure); }
            }
            if (bounded is not null)
            {
                try { bounded.Dispose(); }
                catch (Exception ex) { failure ??= ex; _queue.Writer.TryComplete(failure); }
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
    public async ValueTask DisposeAsync() { _queue.Writer.TryComplete(); await _writer; }
}

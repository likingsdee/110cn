using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;

namespace Serve100.Tests;

internal static class DiagnosticsTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Diagnostics default periodic flush exposes appended complete records before shutdown", PeriodicFile);
        yield return ("Diagnostics buffered deadline and idle timer ownership", BufferedDeadline);
        yield return ("Diagnostics shutdown drains complete snapshots and rejects unaccepted records", ShutdownDrain);
        yield return ("Diagnostics cancellation releases queue backpressure without canceling accepted records", CanceledBackpressure);
        yield return ("Diagnostics write failure releases queue backpressure and preserves first failure", WriteFailure);
        yield return ("Diagnostics periodic flush failure propagates and releases timer and stream", FlushFailure);
        yield return ("Diagnostics locked file and nonwritable stream failures remain mandatory", OpenFailure);
        yield return ("Diagnostics errors-only capture drops routine frames and keeps failures", FrameFiltering);
        yield return ("Diagnostics errors-only capture retains complete business refusals and decode failures", BusinessRefusalFiltering);
    }

    private static async Task FrameFiltering()
    {
        var sink = new CountingSink();
        var filtered = new FilteringDiagnosticSink(sink, errorsOnly: true);
        Check.True(!filtered.Accepts("Received"));
        Check.True(!filtered.Accepts("DispatchStarted"));
        Check.True(!filtered.Accepts("SendEnqueued"));
        Check.True(!filtered.Accepts("Sending"));
        Check.True(!filtered.Accepts("Sent"));
        Check.True(!filtered.Accepts("DispatchCompleted"));
        Check.True(!filtered.Accepts("LocalDungeonCombatAccepted"));
        Check.True(filtered.Accepts("DispatchFailed"));
        Check.True(filtered.Accepts("SendFailed"));
        Check.True(filtered.Accepts("LocalDungeonCombatRejected"));
        Check.True(filtered.Accepts("UnsupportedOpcode"));
        Check.True(filtered.Accepts("Received", new InvalidOperationException("synthetic")));
        await filtered.RecordAsync(Trace("routine") with { Outcome = "Received" }, default);
        await filtered.RecordAsync(Trace("failed") with { Outcome = "DispatchFailed" }, default);
        await filtered.RecordAsync(Trace("fault") with
        {
            Outcome = "Received",
            Exception = DiagnosticException.Capture(new InvalidOperationException("synthetic"))
        }, default);
        Check.Equal(2, sink.Traces.Count);
        Check.Equal("DispatchFailed", sink.Traces[0].Outcome);
        Check.Equal("Received", sink.Traces[1].Outcome);
        var full = new FilteringDiagnosticSink(sink, errorsOnly: false);
        Check.True(full.Accepts("Received"));
        Check.True(full.Accepts("Sent"));
        await full.RecordAsync(Trace("routine") with { Outcome = "Received" }, default);
        Check.Equal(3, sink.Traces.Count);
    }

    private static async Task BusinessRefusalFiltering()
    {
        string path=Path.Combine(Program.Work,"business-refusal-"+Guid.NewGuid().ToString("N")+".jsonl");
        string[] outcomes=["LocalDungeonCombatRejected","LocalEntryInvalid","LocalEntryInvalidPhase",
            "LocalClientReportUnavailable","UnsupportedOpcode","LocalAssetsPersistenceFailure","LocalAssetsLeaseLost"];
        byte[] raw=[0x27,0x00,0xFF,0x12],body=[0x92,0x01,0x03,0x00];
        await using(var writer=new JsonLinesDiagnosticSink(path))
        {
            var filtered=new FilteringDiagnosticSink(writer,true);
            var trace=Trace("business-refusal",raw,new("Decoded",17,Body:body,PlainBody:body)) with {Class=1,Opcode=39};
            foreach(string outcome in outcomes)await filtered.RecordAsync(trace with {Outcome=outcome,Detail="exact refusal evidence"},default);
            await filtered.RecordAsync(trace with {Outcome="Observed",Payload=trace.Payload! with {DecodeStatus="Invalid",DecodeError="invalid body"}},default);
            await filtered.RecordAsync(trace with {Outcome="Observed",Payload=trace.Payload! with {ParseError="malformed request"}},default);
            await filtered.RecordAsync(trace with {Outcome="Received",Payload=trace.Payload! with {DecodeStatus="Unavailable",DecodeError="encoding is not confirmed"}},default);
            foreach(string routine in new[]{"Received","DispatchStarted","DispatchCompleted","Sent","LocalDungeonCombatAccepted","LocalDungeonCombatReplay"})
                await filtered.RecordAsync(trace with {Outcome=routine},default);
        }
        string[] rows=File.ReadAllLines(path);Check.Equal(outcomes.Length+2,rows.Length);
        for(int index=0;index<outcomes.Length;index++)
        {
            using var document=JsonDocument.Parse(rows[index]);var row=document.RootElement;
            Check.Equal(outcomes[index],row.GetProperty("Outcome").GetString());
            Check.Equal("2700FF12",row.GetProperty("RawHex").GetString());
            Check.Equal("92010300",row.GetProperty("PlainBodyHex").GetString());
            Check.Equal("exact refusal evidence",row.GetProperty("Detail").GetString());
        }
        using var invalid=JsonDocument.Parse(rows[^2]);Check.Equal("invalid body",invalid.RootElement.GetProperty("DecodeError").GetString());
        using var malformed=JsonDocument.Parse(rows[^1]);Check.Equal("malformed request",malformed.RootElement.GetProperty("ParseError").GetString());
    }

    private sealed class CountingSink : IDiagnosticSink
    {
        public List<FrameTrace> Traces { get; } = [];
        public ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken)
        {
            Traces.Add(trace);
            return ValueTask.CompletedTask;
        }
    }

    private static FrameTrace Trace(string name, byte[]? raw = null, FramePayload? payload = null) =>
        new(new DateTimeOffset(2026, 10, 11, 0, 0, 0, TimeSpan.Zero), name, "Game", "ClientToServer", 1, 4,
            raw ?? [1, 2, 3], "Observed", "diagnostic fixture", payload);

    private static async Task PeriodicFile()
    {
        string path = Path.Combine(Program.Work, "periodic-diagnostic-" + Guid.NewGuid().ToString("N") + ".jsonl");
        await File.WriteAllTextAsync(path, "{\"previous\":true}" + Environment.NewLine);
        var sink = new JsonLinesDiagnosticSink(path);
        try
        {
            await sink.RecordAsync(Trace("periodic"), default);
            await Check.Eventually(() =>
            {
                string[] visible = ReadActiveRows(path);
                if (visible.Length != 2) return false;
                try { using var parsed = JsonDocument.Parse(visible[1]); return parsed.RootElement.GetProperty("Connection").GetString() == "periodic"; }
                catch (JsonException) { return false; }
            }, "Default periodic flush did not expose the appended complete record");
            Check.True(!sink.Completion.IsCompleted);
            string[] rows = ReadActiveRows(path);
            Check.Equal("{\"previous\":true}", rows[0]);
            using var row = JsonDocument.Parse(rows[1]);
            Check.Equal("periodic", row.RootElement.GetProperty("Connection").GetString());
            Check.Equal("010203", row.RootElement.GetProperty("RawHex").GetString());
        }
        finally { await sink.DisposeAsync().AsTask().WaitAsync(Deadline); }
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Check.True(sink.Completion.IsCompletedSuccessfully);
    }

    private static async Task BufferedDeadline()
    {
        var clock = new ManualClock();
        var stream = new ProbeStream();
        int opens = 0;
        var sink = new JsonLinesDiagnosticSink(() => { opens++; return stream; }, clock, TimeSpan.FromSeconds(1));
        try
        {
            await sink.RecordAsync(Trace("first"), default);
            await clock.FirstTimer.Task.WaitAsync(Deadline);
            clock.Advance(TimeSpan.FromMilliseconds(999));
            Check.Equal(0, stream.Flushes);
            Check.Equal(0, stream.Snapshot().Length);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await stream.FirstFlush.Task.WaitAsync(Deadline);
            Check.Equal(1, stream.Flushes);
            Check.Equal(0, clock.ActiveTimers);
            using var first = JsonDocument.Parse(Encoding.UTF8.GetString(stream.Snapshot()).Trim());
            Check.Equal("first", first.RootElement.GetProperty("Connection").GetString());
            clock.Advance(TimeSpan.FromHours(1));
            Check.Equal(1, stream.Flushes);
            await sink.RecordAsync(Trace("second"), default);
            await Check.Eventually(() => clock.ActiveTimers == 1);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Check.Eventually(() => stream.Flushes == 2);
            Check.Equal(0, clock.ActiveTimers);
        }
        finally { await sink.DisposeAsync().AsTask().WaitAsync(Deadline); }
        await sink.DisposeAsync().AsTask().WaitAsync(Deadline);
        Check.Equal(1, opens);
        Check.Equal(1, stream.Disposals);
        Check.Equal(0, clock.ActiveTimers);
        Check.Equal(2, Rows(stream).Length);
    }

    private static async Task ShutdownDrain()
    {
        var clock = new ManualClock();
        var stream = new ProbeStream(gateWrites: true);
        var sink = new JsonLinesDiagnosticSink(() => stream, clock, TimeSpan.FromSeconds(1), 1);
        byte[] raw = Enumerable.Range(0, 20_000).Select(i => (byte)i).ToArray();
        byte[] body = Enumerable.Range(0, 40_000).Select(i => (byte)(i + 1)).ToArray();
        byte[] plain = Enumerable.Range(0, 80_000).Select(i => (byte)(i + 2)).ToArray();
        string rawHex = Convert.ToHexString(raw), bodyHex = Convert.ToHexString(body), plainHex = Convert.ToHexString(plain);
        try
        {
            await sink.RecordAsync(Trace("complete", raw, new("Invalid", 17, true, body, plain, "wire", "decode error", "parse error")), default);
            await stream.WriteStarted.Task.WaitAsync(Deadline);
            Array.Fill(raw, (byte)255); Array.Fill(body, (byte)255); Array.Fill(plain, (byte)255);
            await sink.RecordAsync(Trace("queued"), default);
            Task rejected = sink.RecordAsync(Trace("not-accepted"), default).AsTask();
            Check.True(!rejected.IsCompleted, "Capacity one must apply backpressure behind the blocked writer");
            clock.Advance(TimeSpan.FromSeconds(1));
            Task close = sink.DisposeAsync().AsTask(), secondClose = sink.DisposeAsync().AsTask();
            Check.True(!close.IsCompleted, "Shutdown must wait for the accepted writer and queued tail");
            stream.Release.TrySetResult();
            await Check.ThrowsAsync<ChannelClosedException>(() => rejected.WaitAsync(Deadline));
            await Task.WhenAll(close, secondClose).WaitAsync(Deadline);
            string[] rows = Rows(stream);
            Check.Equal(2, rows.Length);
            Check.True(Encoding.UTF8.GetString(stream.FirstFlushBytes!).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
                "An expired deadline must flush before the queued tail is consumed");
            using var row = JsonDocument.Parse(rows[0]);
            var value = row.RootElement;
            Check.Equal("complete", value.GetProperty("Connection").GetString());
            Check.Equal(rawHex, value.GetProperty("RawHex").GetString()); Check.Equal(20_000, value.GetProperty("Length").GetInt32());
            Check.Equal(bodyHex, value.GetProperty("BodyHex").GetString()); Check.Equal(40_000, value.GetProperty("BodyLength").GetInt32());
            Check.Equal(plainHex, value.GetProperty("PlainBodyHex").GetString()); Check.Equal(80_000, value.GetProperty("PlainBodyLength").GetInt32());
            Check.Equal(17, value.GetProperty("Sequence").GetInt32()); Check.True(value.GetProperty("Compressed").GetBoolean());
            Check.Equal("Invalid", value.GetProperty("DecodeStatus").GetString()); Check.Equal("wire", value.GetProperty("PlainBodyEncoding").GetString());
            Check.Equal("decode error", value.GetProperty("DecodeError").GetString()); Check.Equal("parse error", value.GetProperty("ParseError").GetString());
            using var queued = JsonDocument.Parse(rows[1]);
            Check.Equal("queued", queued.RootElement.GetProperty("Connection").GetString());
            Check.True(sink.Completion.IsCompletedSuccessfully);
            await Check.ThrowsAsync<ChannelClosedException>(() => sink.RecordAsync(Trace("closed"), default).AsTask().WaitAsync(Deadline));
        }
        finally { stream.Release.TrySetResult(); await sink.DisposeAsync().AsTask().WaitAsync(Deadline); }
        Check.Equal(1, stream.Disposals); Check.Equal(0, clock.ActiveTimers);
    }

    private static async Task CanceledBackpressure()
    {
        var clock = new ManualClock();
        var stream = new ProbeStream(gateWrites: true);
        var sink = new JsonLinesDiagnosticSink(() => stream, clock, TimeSpan.FromSeconds(1), 1);
        using var cancel = new CancellationTokenSource(Deadline);
        try
        {
            await sink.RecordAsync(Trace("writing", new byte[20_000]), default);
            await stream.WriteStarted.Task.WaitAsync(Deadline);
            await sink.RecordAsync(Trace("accepted"), cancel.Token);
            Task waiting = sink.RecordAsync(Trace("canceled"), cancel.Token).AsTask();
            Check.True(!waiting.IsCompleted);
            cancel.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(() => waiting.WaitAsync(Deadline));
            await Check.ThrowsAsync<OperationCanceledException>(() => sink.RecordAsync(Trace("already-canceled"), cancel.Token).AsTask().WaitAsync(Deadline));
            Check.True(!sink.Completion.IsCompleted);
        }
        finally { stream.Release.TrySetResult(); await sink.DisposeAsync().AsTask().WaitAsync(Deadline); }
        Check.Equal(2, Rows(stream).Length);
        Check.Equal(1, stream.Disposals); Check.Equal(0, clock.ActiveTimers);
    }

    private static async Task WriteFailure()
    {
        var cause = new IOException("injected diagnostic write failure");
        var clock = new ManualClock();
        var stream = new ProbeStream(gateWrites: true, writeFailure: cause, flushFailure: new IOException("secondary cleanup failure"));
        var sink = new JsonLinesDiagnosticSink(() => stream, clock, TimeSpan.FromSeconds(1), 1);
        try
        {
            await sink.RecordAsync(Trace("writing", new byte[20_000]), default);
            await stream.WriteStarted.Task.WaitAsync(Deadline);
            await sink.RecordAsync(Trace("queued"), default);
            Task waiting = sink.RecordAsync(Trace("blocked"), default).AsTask();
            Check.True(!waiting.IsCompleted);
            Task closing = sink.DisposeAsync().AsTask();
            Check.True(!closing.IsCompleted);
            stream.Release.TrySetResult();
            await SameFailure(cause, waiting);
            await SameFailure(cause, closing);
            await SameFailure(cause, sink.Completion);
            await SameFailure(cause, sink.RecordAsync(Trace("after-failure"), default).AsTask());
            await SameFailure(cause, sink.DisposeAsync().AsTask());
            await SameFailure(cause, sink.DisposeAsync().AsTask());
        }
        finally
        {
            stream.Release.TrySetResult();
            try { await sink.DisposeAsync().AsTask().WaitAsync(Deadline); } catch (IOException error) when (ReferenceEquals(error, cause)) { }
        }
        Check.Equal(1, stream.Disposals); Check.Equal(0, clock.ActiveTimers);
        Check.True(stream.FlushAttempts > 0, "The original write failure must also survive a distinct cleanup flush failure");
    }

    private static async Task FlushFailure()
    {
        var cause = new IOException("injected diagnostic periodic flush failure");
        var clock = new ManualClock();
        var stream = new ProbeStream(flushFailure: cause);
        var sink = new JsonLinesDiagnosticSink(() => stream, clock, TimeSpan.FromSeconds(1));
        try
        {
            await sink.RecordAsync(Trace("periodic-failure"), default);
            await clock.FirstTimer.Task.WaitAsync(Deadline);
            clock.Advance(TimeSpan.FromSeconds(1));
            await SameFailure(cause, sink.Completion);
            await SameFailure(cause, sink.RecordAsync(Trace("after-failure"), default).AsTask());
            await SameFailure(cause, sink.DisposeAsync().AsTask());
        }
        finally { try { await sink.DisposeAsync().AsTask().WaitAsync(Deadline); } catch (IOException error) when (ReferenceEquals(error, cause)) { } }
        Check.Equal(1, stream.Disposals); Check.Equal(0, clock.ActiveTimers);
    }

    private static async Task OpenFailure()
    {
        string path = Path.Combine(Program.Work, "locked-diagnostic-" + Guid.NewGuid().ToString("N") + ".jsonl");
        using (var held = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var locked = new JsonLinesDiagnosticSink(path);
            try
            {
                await Check.ThrowsAsync<IOException>(() => locked.Completion.WaitAsync(Deadline));
                await Check.ThrowsAsync<IOException>(() => locked.RecordAsync(Trace("locked"), default).AsTask().WaitAsync(Deadline));
                await Check.ThrowsAsync<IOException>(() => locked.DisposeAsync().AsTask().WaitAsync(Deadline));
            }
            finally { try { await locked.DisposeAsync().AsTask().WaitAsync(Deadline); } catch (IOException) { } }
        }
        using var reopened = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        var clock = new ManualClock();
        var nonwritable = new ProbeStream(writable: false);
        var sink = new JsonLinesDiagnosticSink(() => nonwritable, clock, TimeSpan.FromSeconds(1));
        try
        {
            await Check.ThrowsAsync<ArgumentException>(() => sink.Completion.WaitAsync(Deadline));
            await Check.ThrowsAsync<ArgumentException>(() => sink.RecordAsync(Trace("nonwritable"), default).AsTask().WaitAsync(Deadline));
            await Check.ThrowsAsync<ArgumentException>(() => sink.DisposeAsync().AsTask().WaitAsync(Deadline));
        }
        finally { try { await sink.DisposeAsync().AsTask().WaitAsync(Deadline); } catch (ArgumentException) { } }
        Check.Equal(1, nonwritable.Disposals); Check.Equal(0, clock.ActiveTimers);
    }

    private static string[] Rows(ProbeStream stream) => Encoding.UTF8.GetString(stream.Snapshot())
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
    private static string[] ReadActiveRows(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(input);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
    }
    private static async Task SameFailure(Exception expected, Task task)
    {
        try { await task.WaitAsync(Deadline); }
        catch (Exception actual) { Check.True(ReferenceEquals(expected, actual), "The original sink failure must survive channel closure and cleanup"); return; }
        throw new InvalidOperationException("Expected mandatory diagnostic failure");
    }

    private sealed class ProbeStream(bool gateWrites = false, Exception? writeFailure = null, Exception? flushFailure = null, bool writable = true) : Stream
    {
        private readonly MemoryStream _bytes = new();
        private int _flushes, _flushAttempts, _disposals, _writeFailed;
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstFlush { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Flushes => Volatile.Read(ref _flushes);
        public int FlushAttempts => Volatile.Read(ref _flushAttempts);
        public int Disposals => Volatile.Read(ref _disposals);
        public byte[]? FirstFlushBytes { get; private set; }
        public byte[] Snapshot() { lock (_bytes) return _bytes.ToArray(); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => writable;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("The sink must use asynchronous flush");
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _flushAttempts);
            if (flushFailure is not null) return Task.FromException(flushFailure);
            if (Interlocked.Increment(ref _flushes) == 1) FirstFlushBytes = Snapshot();
            FirstFlush.TrySetResult(); return Task.CompletedTask;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteStarted.TrySetResult();
            if (gateWrites) await Release.Task.WaitAsync(Deadline, cancellationToken);
            if (writeFailure is not null && Interlocked.Exchange(ref _writeFailed, 1) == 0) throw writeFailure;
            lock (_bytes) _bytes.Write(buffer.Span);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("The sink must use asynchronous writes");
        public override ValueTask DisposeAsync() { Interlocked.Increment(ref _disposals); return ValueTask.CompletedTask; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    // A single-slot clock models only the one-shot deadline owned by this sink; no global scheduler or sleeps.
    private sealed class ManualClock : TimeProvider
    {
        private readonly object _gate = new();
        private long _ticks;
        private ClockTimer? _timer;
        public TaskCompletionSource FirstTimer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActiveTimers { get { lock (_gate) return _timer is null ? 0 : 1; } }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Check.Equal(Timeout.InfiniteTimeSpan, period);
            lock (_gate)
            {
                Check.True(_timer is null, "The sink must own at most one flush timer");
                _timer = new ClockTimer(this, callback, state, _ticks + dueTime.Ticks);
                FirstTimer.TrySetResult(); return _timer;
            }
        }
        public void Advance(TimeSpan elapsed)
        {
            ClockTimer? due = null;
            lock (_gate)
            {
                _ticks += elapsed.Ticks;
                if (_timer is { } timer && timer.Due <= _ticks) { due = timer; _timer = null; }
            }
            if (due is not null) due.Callback(due.State);
        }
        private sealed class ClockTimer(ManualClock owner, TimerCallback callback, object? state, long due) : ITimer
        {
            public TimerCallback Callback { get; } = callback;
            public object? State { get; } = state;
            public long Due { get; } = due;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { lock (owner._gate) if (ReferenceEquals(owner._timer, this)) owner._timer = null; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}

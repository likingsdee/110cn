using System.Diagnostics;
using System.Globalization;

namespace HF100.CloudGateway;

internal sealed class DownloadBandwidthLimiter
{
    internal const string GlobalLimitVariable = "HF100_UPDATE_MAX_BYTES_PER_SECOND";
    internal const string PerClientLimitVariable = "HF100_UPDATE_PER_CLIENT_MAX_BYTES_PER_SECOND";
    internal const long MinimumBytesPerSecond = 1024;
    internal const long MaximumBytesPerSecond = 1024L * 1024 * 1024;

    internal static DownloadBandwidthLimiter Unlimited { get; } = new(0, 0);

    private readonly TokenBucket? globalBucket;
    private readonly long perClientBytesPerSecond;

    internal long GlobalBytesPerSecond => globalBucket?.BytesPerSecond ?? 0;
    internal long PerClientBytesPerSecond => perClientBytesPerSecond;
    internal bool IsEnabled => globalBucket is not null || perClientBytesPerSecond > 0;

    internal DownloadBandwidthLimiter(long globalBytesPerSecond, long perClientBytesPerSecond = 0)
    {
        ValidateRate(globalBytesPerSecond, GlobalLimitVariable);
        ValidateRate(perClientBytesPerSecond, PerClientLimitVariable);
        this.globalBucket = globalBytesPerSecond > 0 ? new TokenBucket(globalBytesPerSecond) : null;
        this.perClientBytesPerSecond = perClientBytesPerSecond;
    }

    internal static DownloadBandwidthLimiter FromEnvironment()
    {
        long global = ReadRate(GlobalLimitVariable);
        long perClient = ReadRate(PerClientLimitVariable);
        return global == 0 && perClient == 0 ? Unlimited : new DownloadBandwidthLimiter(global, perClient);
    }

    internal Stream Wrap(Stream inner)
    {
        if (!IsEnabled) return inner;
        TokenBucket? perClientBucket = perClientBytesPerSecond > 0 ? new TokenBucket(perClientBytesPerSecond) : null;
        long effectiveRate = (globalBucket, perClientBucket) switch
        {
            ({ } g, { } p) => Math.Min(g.BytesPerSecond, p.BytesPerSecond),
            ({ } g, null) => g.BytesPerSecond,
            (null, { } p) => p.BytesPerSecond,
            _ => 0
        };
        int maxChunkBytes = (int)Math.Clamp(effectiveRate / 10, 4 * 1024, 32 * 1024);
        return new ThrottledReadStream(inner, globalBucket, perClientBucket, maxChunkBytes);
    }

    private static long ReadRate(string variable)
    {
        string? raw = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (!long.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            throw new InvalidOperationException($"{variable} must be 0 or an integer between {MinimumBytesPerSecond} and {MaximumBytesPerSecond} bytes/sec.");
        ValidateRate(value, variable);
        return value;
    }

    private static void ValidateRate(long bytesPerSecond, string name)
    {
        if (bytesPerSecond != 0 && (bytesPerSecond < MinimumBytesPerSecond || bytesPerSecond > MaximumBytesPerSecond))
            throw new InvalidOperationException($"{name} must be 0 or between {MinimumBytesPerSecond} and {MaximumBytesPerSecond} bytes/sec.");
    }

    private sealed class TokenBucket
    {
        private static readonly double TicksPerSecond = Stopwatch.Frequency;
        private readonly object gate = new();
        private readonly long maxBurstTicks;
        private long nextAvailableTicks;

        internal long BytesPerSecond { get; }

        internal TokenBucket(long bytesPerSecond)
        {
            BytesPerSecond = bytesPerSecond;
            long burstBytes = Math.Clamp(bytesPerSecond / 4, 4 * 1024, 64 * 1024);
            maxBurstTicks = Math.Max(1L, (long)Math.Round(burstBytes * TicksPerSecond / bytesPerSecond));
            nextAvailableTicks = Stopwatch.GetTimestamp() - maxBurstTicks;
        }

        internal TimeSpan Reserve(int bytes)
        {
            if (bytes <= 0) return TimeSpan.Zero;
            long costTicks = Math.Max(1L, (long)Math.Ceiling(bytes * TicksPerSecond / BytesPerSecond));
            long waitTicks;
            lock (gate)
            {
                long now = Stopwatch.GetTimestamp();
                long earliest = now - maxBurstTicks;
                if (nextAvailableTicks < earliest) nextAvailableTicks = earliest;
                long target = nextAvailableTicks + costTicks;
                nextAvailableTicks = target;
                waitTicks = target - now;
            }
            return waitTicks <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(waitTicks / TicksPerSecond);
        }

        internal async ValueTask WaitAsync(int bytes, CancellationToken cancellationToken)
        {
            TimeSpan delay = Reserve(bytes);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ThrottledReadStream(
        Stream inner,
        TokenBucket? globalBucket,
        TokenBucket? perClientBucket,
        int maxChunkBytes) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty) return 0;
            int toRead = Math.Min(buffer.Length, maxChunkBytes);
            int read = await inner.ReadAsync(buffer[..toRead], cancellationToken).ConfigureAwait(false);
            if (read <= 0) return read;
            if (globalBucket is not null)
                await globalBucket.WaitAsync(read, cancellationToken).ConfigureAwait(false);
            if (perClientBucket is not null)
                await perClientBucket.WaitAsync(read, cancellationToken).ConfigureAwait(false);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int toRead = Math.Min(count, maxChunkBytes);
            int read = inner.Read(buffer, offset, toRead);
            if (read <= 0) return read;
            TimeSpan globalDelay = globalBucket?.Reserve(read) ?? TimeSpan.Zero;
            if (globalDelay > TimeSpan.Zero) Thread.Sleep(globalDelay);
            TimeSpan clientDelay = perClientBucket?.Reserve(read) ?? TimeSpan.Zero;
            if (clientDelay > TimeSpan.Zero) Thread.Sleep(clientDelay);
            return read;
        }

        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }
}

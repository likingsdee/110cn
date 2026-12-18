using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalPartyIdentifyEndpoint(string Address, ushort PrimaryPort, ushort SecondaryPort);

public enum LocalPartyIdentifyVerdict : byte
{
    Unknown = 0,
    SamePort = 1,
    SplitPort = 2
}

// Native endpoint discovery & passive NAT symmetry/keepalive observer.
// Never joins a party, accepts a peer identity or relays game traffic.
public sealed class LocalPartyUdpIdentifyServer : IAsyncDisposable
{
    private const int DefaultAnswersPerWindow = 120;
    private const long RateWindowMs = 10_000;
    private const int MaxRateTrackedIps = 4096;

    private const long ObservationTtlMs = 300_000;
    private const long SweepIntervalMs = 10_000;
    private const long IdentifyMatchWindowMs = 3_000;
    private const int MaxEntriesPerIp = 8;
    private const int MaxObservedIps = 4096;
    private const int MaxPinnedSessions = 8192;
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private readonly ServerOptions _options;
    private readonly int _answersPerWindow;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Socket> _sockets = [];
    private readonly List<Task> _workers = [];

    private readonly object _rateGate = new();
    private readonly Dictionary<uint, RateBucket> _rateByIp = [];
    private long _rateLimited;

    private readonly object _observeGate = new();
    private readonly Dictionary<uint, List<IdentifyRecord>> _identifies = [];
    private readonly Dictionary<uint, Dictionary<ushort, long>> _unpinnedKeepalives = [];
    private readonly Dictionary<Guid, PinnedEndpoint> _pinnedBySession = [];
    private readonly Dictionary<(uint Ip, ushort Port), HashSet<Guid>> _pinnedIndex = [];
    private long _lastSweepMs = Environment.TickCount64;

    private bool _started;
    private Task? _dispose;

    public LocalPartyIdentifyEndpoint? Endpoint { get; private set; }
    public long RateLimitedCount => Interlocked.Read(ref _rateLimited);

    private struct RateBucket
    {
        public long WindowStartMs;
        public int Count;
    }

    private struct IdentifyRecord
    {
        public byte PortIndex;
        public ushort SourcePort;
        public long FirstMs;
        public long LastMs;
    }

    private sealed class PinnedEndpoint(uint ip, ushort port, long lastKeepaliveMs)
    {
        public uint Ip { get; } = ip;
        public ushort Port { get; } = port;
        public long LastKeepaliveMs = lastKeepaliveMs;
    }

    public LocalPartyUdpIdentifyServer(ServerOptions options, int answersPerWindow = DefaultAnswersPerWindow)
    {
        options.Validate();
        _options = options;
        _answersPerWindow = Math.Max(1, answersPerWindow);
    }

    public void Start()
    {
        if (_started) throw new InvalidOperationException("Native UDP identify already started");
        _started = true;
        try
        {
            foreach (int port in new[] { _options.NativeP2pPrimaryPort, _options.NativeP2pSecondaryPort })
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
                {
                    ExclusiveAddressUse = true
                };
                DisableWindowsConnectionReset(socket);
                _sockets.Add(socket);
                socket.Bind(new IPEndPoint(IPAddress.Parse(_options.NativeP2pAddress), port));
            }
            Endpoint = new(
                _options.NativeP2pAdvertisedAddress,
                checked((ushort)((IPEndPoint)_sockets[0].LocalEndPoint!).Port),
                checked((ushort)((IPEndPoint)_sockets[1].LocalEndPoint!).Port));
            for (int i = 0; i < _sockets.Count; i++)
                _workers.Add(ReceiveAsync(_sockets[i], (byte)i));
        }
        catch
        {
            foreach (var socket in _sockets) socket.Dispose();
            throw;
        }
    }

    public LocalPartyIdentifyVerdict GetIdentifyVerdict(IPAddress address, ushort reportedPort)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || reportedPort == 0)
            return LocalPartyIdentifyVerdict.Unknown;
        uint ip = ToKey(address);
        long now = Environment.TickCount64;
        lock (_observeGate)
        {
            MaybeSweepLocked(now);
            if (!_identifies.TryGetValue(ip, out var list) || list.Count == 0)
                return LocalPartyIdentifyVerdict.Unknown;

            IdentifyRecord? p1 = null;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (now - rec.LastMs > ObservationTtlMs) continue;
                if (rec.PortIndex == 0 && rec.SourcePort == reportedPort)
                {
                    if (p1 is null || rec.LastMs > p1.Value.LastMs) p1 = rec;
                }
            }
            if (p1 is null) return LocalPartyIdentifyVerdict.Unknown;

            var primary = p1.Value;
            // Shared exit / concurrent flood on port 1 -> conservative Unknown.
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (now - rec.LastMs > ObservationTtlMs) continue;
                if (rec.PortIndex == 0 && rec.SourcePort != reportedPort
                    && rec.FirstMs <= primary.LastMs + IdentifyMatchWindowMs
                    && rec.LastMs >= primary.FirstMs - IdentifyMatchWindowMs)
                {
                    return LocalPartyIdentifyVerdict.Unknown;
                }
            }

            // Require an unambiguous single port-2 observation inside [p1.FirstMs, p1.LastMs + 3s].
            int matched = 0;
            ushort matchedPort2 = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (now - rec.LastMs > ObservationTtlMs) continue;
                if (rec.PortIndex == 1
                    && rec.LastMs >= primary.FirstMs
                    && rec.FirstMs <= primary.LastMs + IdentifyMatchWindowMs)
                {
                    matched++;
                    matchedPort2 = rec.SourcePort;
                    if (matched > 1) return LocalPartyIdentifyVerdict.Unknown;
                }
            }

            if (matched != 1) return LocalPartyIdentifyVerdict.Unknown;
            return matchedPort2 == reportedPort
                ? LocalPartyIdentifyVerdict.SamePort
                : LocalPartyIdentifyVerdict.SplitPort;
        }
    }

    public void PinSessionEndpoint(Guid sessionId, IPAddress address, ushort port)
    {
        if (sessionId == Guid.Empty || address.AddressFamily != AddressFamily.InterNetwork || port == 0)
            return;
        uint ip = ToKey(address);
        long now = Environment.TickCount64;
        lock (_observeGate)
        {
            MaybeSweepLocked(now);
            UnpinLocked(sessionId, now);
            if (_pinnedBySession.Count >= MaxPinnedSessions) return;
            long lastKeepalive = 0;
            if (_unpinnedKeepalives.TryGetValue(ip, out var ports) && ports.TryGetValue(port, out long seen)
                && now - seen <= ObservationTtlMs)
            {
                lastKeepalive = seen;
            }
            var entry = new PinnedEndpoint(ip, port, lastKeepalive);
            _pinnedBySession[sessionId] = entry;
            var key = (ip, port);
            if (!_pinnedIndex.TryGetValue(key, out var set))
                _pinnedIndex[key] = set = [];
            set.Add(sessionId);
        }
    }

    public void UnpinSession(Guid sessionId)
    {
        if (sessionId == Guid.Empty) return;
        long now = Environment.TickCount64;
        lock (_observeGate)
            UnpinLocked(sessionId, now);
    }

    private void UnpinLocked(Guid sessionId, long now)
    {
        if (!_pinnedBySession.Remove(sessionId, out var removed)) return;
        var key = (removed.Ip, removed.Port);
        if (_pinnedIndex.TryGetValue(key, out var set))
        {
            set.Remove(sessionId);
            if (set.Count == 0) _pinnedIndex.Remove(key);
        }
        if (removed.LastKeepaliveMs != 0 && now - removed.LastKeepaliveMs <= ObservationTtlMs)
            RecordUnpinnedKeepaliveLocked(removed.Ip, removed.Port, removed.LastKeepaliveMs);
    }

    internal bool PermitForAddress(IPAddress address) => Permit(ToKey(address), Environment.TickCount64);

    private bool Permit(uint ip, long now)
    {
        lock (_rateGate)
        {
            if (_rateByIp.TryGetValue(ip, out var bucket))
            {
                if (now - bucket.WindowStartMs >= RateWindowMs)
                {
                    bucket.WindowStartMs = now;
                    bucket.Count = 1;
                    _rateByIp[ip] = bucket;
                    return true;
                }
                if (bucket.Count >= _answersPerWindow)
                {
                    Interlocked.Increment(ref _rateLimited);
                    return false;
                }
                bucket.Count++;
                _rateByIp[ip] = bucket;
                return true;
            }

            if (_rateByIp.Count >= MaxRateTrackedIps)
            {
                List<uint>? expired = null;
                foreach (var kvp in _rateByIp)
                {
                    if (now - kvp.Value.WindowStartMs >= RateWindowMs)
                        (expired ??= []).Add(kvp.Key);
                }
                if (expired is not null)
                {
                    foreach (uint dead in expired) _rateByIp.Remove(dead);
                }
                if (_rateByIp.Count >= MaxRateTrackedIps)
                {
                    Interlocked.Increment(ref _rateLimited);
                    return false;
                }
            }

            _rateByIp[ip] = new RateBucket { WindowStartMs = now, Count = 1 };
            return true;
        }
    }

    private void ObserveIdentify(byte portIndex, uint ip, ushort sourcePort, long now)
    {
        lock (_observeGate)
        {
            MaybeSweepLocked(now);
            if (!_identifies.TryGetValue(ip, out var list))
            {
                if (_identifies.Count >= MaxObservedIps) return;
                _identifies[ip] = list = new List<IdentifyRecord>(4);
            }
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (rec.PortIndex == portIndex && rec.SourcePort == sourcePort)
                {
                    if (now - rec.LastMs > IdentifyMatchWindowMs)
                        rec.FirstMs = now;
                    rec.LastMs = now;
                    list[i] = rec;
                    return;
                }
            }
            if (list.Count >= MaxEntriesPerIp)
            {
                int oldest = 0;
                for (int i = 1; i < list.Count; i++)
                {
                    if (list[i].LastMs < list[oldest].LastMs) oldest = i;
                }
                list[oldest] = new IdentifyRecord
                {
                    PortIndex = portIndex,
                    SourcePort = sourcePort,
                    FirstMs = now,
                    LastMs = now
                };
                return;
            }
            list.Add(new IdentifyRecord
            {
                PortIndex = portIndex,
                SourcePort = sourcePort,
                FirstMs = now,
                LastMs = now
            });
        }
    }

    private void ObserveKeepalive(uint ip, ushort sourcePort, long now)
    {
        lock (_observeGate)
        {
            MaybeSweepLocked(now);
            if (_pinnedIndex.TryGetValue((ip, sourcePort), out var sessions))
            {
                foreach (var sid in sessions)
                {
                    if (_pinnedBySession.TryGetValue(sid, out var pinned))
                        pinned.LastKeepaliveMs = now;
                }
                return;
            }
            RecordUnpinnedKeepaliveLocked(ip, sourcePort, now);
        }
    }

    private void RecordUnpinnedKeepaliveLocked(uint ip, ushort port, long now)
    {
        if (!_unpinnedKeepalives.TryGetValue(ip, out var ports))
        {
            if (_unpinnedKeepalives.Count >= MaxObservedIps) return;
            _unpinnedKeepalives[ip] = ports = [];
        }
        if (!ports.ContainsKey(port) && ports.Count >= MaxEntriesPerIp)
        {
            ushort oldestPort = 0;
            long oldestMs = long.MaxValue;
            foreach (var kvp in ports)
            {
                if (kvp.Value < oldestMs)
                {
                    oldestMs = kvp.Value;
                    oldestPort = kvp.Key;
                }
            }
            if (oldestPort != 0) ports.Remove(oldestPort);
        }
        ports[port] = now;
    }

    private void MaybeSweepLocked(long now)
    {
        if (now - _lastSweepMs < SweepIntervalMs) return;
        _lastSweepMs = now;

        List<uint>? deadIdent = null;
        foreach (var kvp in _identifies)
        {
            var list = kvp.Value;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (now - list[i].LastMs > ObservationTtlMs)
                    list.RemoveAt(i);
            }
            if (list.Count == 0) (deadIdent ??= []).Add(kvp.Key);
        }
        if (deadIdent is not null)
            foreach (uint k in deadIdent) _identifies.Remove(k);

        List<uint>? deadKeep = null;
        foreach (var kvp in _unpinnedKeepalives)
        {
            List<ushort>? deadPorts = null;
            foreach (var p in kvp.Value)
            {
                if (now - p.Value > ObservationTtlMs)
                    (deadPorts ??= []).Add(p.Key);
            }
            if (deadPorts is not null)
                foreach (ushort p in deadPorts) kvp.Value.Remove(p);
            if (kvp.Value.Count == 0) (deadKeep ??= []).Add(kvp.Key);
        }
        if (deadKeep is not null)
            foreach (uint k in deadKeep) _unpinnedKeepalives.Remove(k);
    }

    private async Task ReceiveAsync(Socket socket, byte portIndex)
    {
        byte[] buffer = new byte[2048];
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token);
                int len = received.ReceivedBytes;
                if (len != 1) continue;
                var source = (IPEndPoint)received.RemoteEndPoint;
                if (source.Port is < 1 or > 65535) continue;
                byte tag = buffer[0];
                uint ipKey = ToKey(source.Address);
                ushort srcPort = (ushort)source.Port;
                long now = Environment.TickCount64;

                if (tag == 0)
                {
                    // Silent 10s NAT keepalive observation (never replies).
                    ObserveKeepalive(ipKey, srcPort, now);
                    continue;
                }
                if (!LocalPartyP2pPackets.IsIdentifyRequest(buffer.AsSpan(0, len)) || !Permit(ipKey, now))
                    continue;

                uint address = BinaryPrimitives.ReadUInt32LittleEndian(source.Address.GetAddressBytes());
                byte[] reply = LocalPartyP2pPackets.IdentifyReply(address, srcPort);
                await socket.SendToAsync(reply, SocketFlags.None, source, _stop.Token);
                ObserveIdentify(portIndex, ipKey, srcPort, now);
            }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset or SocketError.ConnectionRefused) { }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { break; }
            catch (SocketException) when (_stop.IsCancellationRequested) { break; }
        }
    }

    private static uint ToKey(IPAddress address)
        => BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes());

    private static void DisableWindowsConnectionReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { socket.IOControl(SioUdpConnReset, new byte[4], null); }
        catch (SocketException) { }
        catch (PlatformNotSupportedException) { }
    }

    public ValueTask DisposeAsync()
    {
        lock (_rateGate) return new(_dispose ??= StopAsync());
    }

    private async Task StopAsync()
    {
        _stop.Cancel();
        foreach (var socket in _sockets) socket.Dispose();
        try { await Task.WhenAll(_workers); }
        finally { _stop.Dispose(); }
    }
}

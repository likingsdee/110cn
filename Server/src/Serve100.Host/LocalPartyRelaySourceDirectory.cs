using System.Net;
using System.Net.Sockets;

namespace Serve100.Host;

// All authenticated game sockets of this server contribute, including players outside
// the current party. Entries live only as long as their authenticated connection.
public sealed class LocalPartyRelaySourceDirectory
{
    private sealed class AddressGroup
    {
        public int Members;
        public readonly Dictionary<ushort, int> PortCounts = [];
    }

    private sealed class Entry(IPAddress address, AddressGroup group)
    {
        public IPAddress Address { get; } = address;
        public AddressGroup Group { get; } = group;
        public ushort Port;
        public IPAddress? SecondaryAddress;
    }

    // Shares the relay's control-plane gate for topology allocation and explicit strict validation.
    internal object Gate { get; } = new();
    private readonly Dictionary<Guid, Entry> _sessions = [];
    private readonly Dictionary<IPAddress, AddressGroup> _addresses = [];

    public static bool IsPublicUnicast(IPAddress? address)
    {
        if (address is null || address.AddressFamily != AddressFamily.InterNetwork) return false;
        Span<byte> b = stackalloc byte[4];
        if (!address.TryWriteBytes(b, out int written) || written != 4) return false;
        byte b0 = b[0], b1 = b[1];
        if (b0 is 0 or 10 or 127 or >= 224) return false; // 0/8, 10/8, 127/8, multicast/reserved
        if (b0 == 172 && b1 is >= 16 and <= 31) return false; // 172.16/12
        if (b0 == 192 && b1 == 168) return false; // 192.168/16
        if (b0 == 100 && b1 is >= 64 and <= 127) return false; // 100.64/10 CGNAT
        if (b0 == 169 && b1 == 254) return false; // 169.254/16 link-local
        return true;
    }

    public void Add(Guid sessionId, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (sessionId == Guid.Empty || address.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("A game session and authenticated IPv4 address are required");
        lock (Gate)
        {
            if (_sessions.TryGetValue(sessionId, out var old))
            {
                if (old.Address.Equals(address)) return;
                Remove(sessionId);
            }
            if (!_addresses.TryGetValue(address, out var group))
                _addresses.Add(address, group = new());
            group.Members++;
            _sessions.Add(sessionId, new(address, group));
        }
    }

    // Zero withdraws the usable reported port. A late C2 cannot recreate a retired session.
    public void Register(Guid sessionId, ushort port)
    {
        lock (Gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry) || entry.Port == port) return;
            var counts = entry.Group.PortCounts;
            if (entry.Port != 0)
            {
                if (counts[entry.Port] == 1) counts.Remove(entry.Port);
                else counts[entry.Port]--;
            }
            entry.Port = port;
            if (port != 0) counts[port] = counts.GetValueOrDefault(port) + 1;
        }
    }

    // Records a STUN-observed public IPv4 as a secondary allowed source (e.g. dual-WAN / game accelerator
    // where UDP/TCP-relay egress differs from the main game TCP IP). Never accepts private/CGNAT addresses.
    public void RegisterSecondaryAddress(Guid sessionId, IPAddress? secondaryAddress)
    {
        lock (Gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry)) return;
            if (secondaryAddress is null || secondaryAddress.Equals(entry.Address) || !IsPublicUnicast(secondaryAddress))
            {
                entry.SecondaryAddress = null;
                return;
            }
            entry.SecondaryAddress = secondaryAddress;
        }
    }

    public IPAddress? GetSecondaryAddress(Guid sessionId)
    {
        lock (Gate)
            return _sessions.TryGetValue(sessionId, out var entry) ? entry.SecondaryAddress : null;
    }

    public void Remove(Guid sessionId)
    {
        lock (Gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry)) return;
            Register(sessionId, 0);
            entry.SecondaryAddress = null;
            _sessions.Remove(sessionId);
            if (--entry.Group.Members == 0) _addresses.Remove(entry.Address);
        }
    }

    // Per-ordered-pair UDP relay legs bind a dedicated server port per (owner, peer) pair and only
    // publish that port to the authenticated owner over encrypted TCP. Do not reject symmetric-NAT
    // mapped ports just because another player happens to share the same CGNAT/campus public IP.
    // Exact STUN port matching is enforced only when RequireSourcePort is explicitly requested.
    public bool Validate(LocalPartyRelayMember member, int actualPort)
    {
        lock (Gate)
        {
            if (actualPort is < 1 or > 65535 || !_sessions.TryGetValue(member.SessionId, out var entry) ||
                !entry.Address.Equals(member.Address)) return false;
            if (!member.RequireSourcePort) return true;
            return entry.Group.Members == 1 ||
                (actualPort == entry.Port && entry.Group.PortCounts[entry.Port] == 1);
        }
    }

    internal bool CanAllocate(LocalPartyRelayMember member)
    {
        lock (Gate)
        {
            if (!_sessions.TryGetValue(member.SessionId, out var entry) || !entry.Address.Equals(member.Address))
                return false;
            if (!member.RequireSourcePort) return true;
            return entry.Group.Members == 1 || (entry.Port != 0 && entry.Group.PortCounts[entry.Port] == 1);
        }
    }
}

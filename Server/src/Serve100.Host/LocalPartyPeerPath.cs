using System.Buffers.Binary;
using System.Net;
using Serve100.Game;

namespace Serve100.Host;

internal enum LocalPartyPeerPath { Direct, Lan, Relay }

internal static class LocalPartyPeerPaths
{
    // Adapted from S4A21: when combined server-relay TCP RTT is already low (<30ms),
    // prefer deterministic UDP relay instead of gambling on public NAT hole-punching.
    internal const int DirectMinRelayMs = 30;

    internal static LocalPartyPeerPath Choose(IPAddress a, LocalPartyPeerEndpoint x, IPAddress b, LocalPartyPeerEndpoint y,
        bool directEnabled, bool fallbackReady)
        => Choose(a, x, b, y, directEnabled, fallbackReady, LocalPartyDirectPolicy.SameOperator);

    internal static LocalPartyPeerPath Choose(IPAddress a, LocalPartyPeerEndpoint x, IPAddress b, LocalPartyPeerEndpoint y,
        bool directEnabled, bool fallbackReady, LocalPartyDirectPolicy policy,
        bool allowPublicNat4 = false,
        bool splitPortDetected = false,
        int? relayEstimateMs = null,
        bool directBlockedByMemory = false)
    {
        if (!directEnabled || policy == LocalPartyDirectPolicy.RelayOnly) return LocalPartyPeerPath.Relay;
        if (a.Equals(b))
        {
            if (IPAddress.IsLoopback(a) && x.Port != 0 && y.Port != 0 && x.NatType != 5 && y.NatType != 5
                && Loopback(x.OuterAddress) && Loopback(y.OuterAddress))
                return LocalPartyPeerPath.Direct;
            // Same public IPv4 LAN direct requires RFC1918 private /24 match (exclude RFC6598 100.64/10 CGNAT
            // where different households can share both a public exit IP and 100.64.x.* subnet).
            return Private(x.InnerAddress) && Private(y.InnerAddress) && (x.InnerAddress & 0xffffff) == (y.InnerAddress & 0xffffff)
                ? LocalPartyPeerPath.Lan : LocalPartyPeerPath.Relay;
        }
        // Virtual LAN / VPN / campus intranet peers (RFC1918 or RFC6598 100.64.0.0/10, e.g. ZeroTier/Tailscale/Radmin).
        if (PrivateMapping(a, x) && PrivateMapping(b, y)) return LocalPartyPeerPath.Direct;
        if (!fallbackReady || splitPortDetected || directBlockedByMemory) return LocalPartyPeerPath.Relay;
        if (relayEstimateMs is >= 0 and < DirectMinRelayMs) return LocalPartyPeerPath.Relay;
        if (!PublicMapping(a, x, allowPublicNat4) || !PublicMapping(b, y, allowPublicNat4)) return LocalPartyPeerPath.Relay;
        return policy == LocalPartyDirectPolicy.AnyPublic || LocalPartyNetworkOperator.Same(a, b)
            ? LocalPartyPeerPath.Direct : LocalPartyPeerPath.Relay;
    }

    // Symmetric NAT (NatType 3) and blocked NAT (NatType 5) never attempt public direct hole-punching:
    // route them straight through low-latency per-pair UDP relay (110CN clients then converge via C2115
    // AllDirectFastPath in milliseconds without waiting 1.5s..6s for TCP fallback).
    // NatType 0 (no NAT / direct public IP) is explicitly included so direct public hosts aren't misrouted.
    private static bool PublicMapping(IPAddress address, LocalPartyPeerEndpoint endpoint, bool allowPublicNat4)
        => (allowPublicNat4 ? endpoint.NatType is 0 or 1 or 2 or 4 : endpoint.NatType is 0 or 1 or 2)
        && endpoint.Port != 0 && !PrivateOrShared(endpoint.OuterAddress) && !Loopback(endpoint.OuterAddress)
        && BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes()) == endpoint.OuterAddress;

    private static bool PrivateMapping(IPAddress address, LocalPartyPeerEndpoint endpoint)
    {
        uint wire = BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes());
        return endpoint.NatType is 0 or 1 or 2 or 4 && endpoint.Port != 0
            && PrivateOrShared(wire) && endpoint.OuterAddress == wire;
    }

    private static bool Loopback(uint wire) => (byte)wire == 127;
    private static bool Private(uint wire) => (byte)wire == 10 || (wire & 0xffff) == 0xa8c0
        || (byte)wire == 172 && (byte)(wire >> 8) is >= 16 and <= 31;
    // RFC1918 private ranges + RFC6598 CGNAT/Tailscale/VPN shared address space (100.64.0.0/10).
    private static bool PrivateOrShared(uint wire) => Private(wire) || (byte)wire == 100 && (byte)(wire >> 8) is >= 64 and <= 127;
}

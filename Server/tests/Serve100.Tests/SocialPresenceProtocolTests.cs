using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SocialPresenceProtocolTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Matched100 NOTI6 removal contains one little endian character identity", Removal);
    }
    private static Task Removal()
    {
        Check.Bytes([0x34, 0x12], LocalSocialPresencePackets.Remove(0x1234));
        Check.Bytes([0, 0], LocalSocialPresencePackets.Remove(0));
        Check.Bytes([0xff, 0xff], LocalSocialPresencePackets.Remove(ushort.MaxValue));
        return Task.CompletedTask;
    }
}

namespace DNF100.CloudLauncher;

internal static class CloudDirectPorts
{
    internal static readonly int[] Current = [7001, 10019, 10501, 10252, 10063, 10023, 10032, 10045, 10050, 10054, 10066, 10067, 10068, 10069, 10071, 10072, 10073, 10074, 10075, 10076, 10078];
    internal static readonly int[] Siroco = Current.Where(port => port != 10078).ToArray();
    internal static readonly int[] Legacy = Siroco.Where(port => port != 10068).ToArray();

    // A rolling update can return an earlier complete profile. Never add ports to a grant.
    internal static bool IsKnownProfile(int[]? ports)
    {
        if (ports is null) return false;
        int[] expected = ports.Length switch
        {
            var n when n == Current.Length => Current,
            var n when n == Siroco.Length => Siroco,
            _ => Legacy
        };
        return ports.Order().SequenceEqual(expected.Order());
    }
}

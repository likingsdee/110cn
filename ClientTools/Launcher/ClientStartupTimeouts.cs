internal static class ClientStartupTimeouts
{
    internal const int NativeInstallationMs = 120_000;
    internal const int DiscoveryMs = 60_000;
    private const int HandoffAndWindowMs = 15_000;
    // The process wrappers also cover helper startup, file verification and exit.
    internal const int ResourceProcessWaitMs = DiscoveryMs + NativeInstallationMs + HandoffAndWindowMs + 15_000;

    internal static long ResourceDeadline(long? firstClientSeenMs) => firstClientSeenMs is long seen
        ? seen + NativeInstallationMs + HandoffAndWindowMs
        : DiscoveryMs;
}

namespace DNF100.CloudLauncher;

// Credentials live only in the authenticated response and the current-user pipe.
internal sealed record CloudDirectLaunch(string AccountMid, DateTimeOffset ExpiresUtc,
    bool NativeTownProfile140, string GameAddress, string DirectTicket, string CertificateSha256, int[] GrantedPorts)
{
    internal const string Transport = "tls-direct-v1";
    public override string ToString() => "CloudDirectLaunch (credentials redacted)";
}

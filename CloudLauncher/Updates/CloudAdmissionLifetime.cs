namespace DNF100.CloudLauncher;

// Client-side plausibility bound, not a change to the server-signed expiry.
// Keep the native DT_CONFIG bound in sync; the server still enforces its ticket.
internal static class CloudAdmissionLifetime
{
    internal const int SessionSeconds = 12 * 60 * 60;
    internal const int ClockSkewSeconds = 5 * 60;
    internal static void Validate(DateTimeOffset expiresUtc, DateTimeOffset now)
    {
        if (expiresUtc <= now)
            throw new System.IO.InvalidDataException("云服登录授权已过期，请重新登录。（AUTH_EXPIRED）");
        if (expiresUtc > now.AddSeconds(SessionSeconds + ClockSkewSeconds))
            throw new System.IO.InvalidDataException("云服授权有效期超出允许范围，请核对电脑时间或联系管理员。（AUTH_EXPIRY_RANGE）");
    }
}

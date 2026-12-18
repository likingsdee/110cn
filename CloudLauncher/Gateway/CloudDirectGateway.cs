using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Serve100.Host;

namespace HF100.CloudGateway;

internal sealed class CloudDirectGateway : IDisposable
{
    private readonly byte[] key;
    private readonly string certificateSha256;
    private readonly string gameAddress;
    private readonly int probePort;
    private readonly SemaphoreSlim gate = new(1, 1);
    private long lastProbe;
    private bool lastReady;
    private bool nativeTownProfile140;
    internal bool NativeTownProfile140 => Volatile.Read(ref nativeTownProfile140);

    internal CloudDirectGateway(byte[] key, string certificateSha256, string gameAddress, int probePort = 7001)
    {
        if (key.Length != 32 || certificateSha256.Length != 64 || !certificateSha256.All(Uri.IsHexDigit)
            || !IPAddress.TryParse(gameAddress, out var address) || address.AddressFamily != AddressFamily.InterNetwork
            || address.ToString() != gameAddress || address.Equals(IPAddress.Any) || address.Equals(IPAddress.Broadcast)
            || IPAddress.IsLoopback(address) || address.GetAddressBytes()[0] is 0 or >= 224 || probePort is < 1 or > 65535)
            throw new ArgumentException("Invalid direct cloud endpoint or certificate identity.");
        this.key = (byte[])key.Clone();
        this.certificateSha256 = certificateSha256.ToUpperInvariant();
        this.gameAddress = gameAddress;
        this.probePort = probePort;
    }

    internal async Task<bool> IsReadyAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            long now = Environment.TickCount64;
            if (lastProbe != 0 && now - lastProbe < 1000) return lastReady;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                await client.ConnectAsync(IPAddress.Loopback, probePort, deadline.Token);
                using var tls = new SslStream(client.GetStream(), false, (_, certificate, _, _) =>
                    certificate is not null && CryptographicOperations.FixedTimeEquals(
                        certificate.GetCertHash(HashAlgorithmName.SHA256), Convert.FromHexString(certificateSha256)));
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = gameAddress, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, deadline.Token);
                var issued = DateTimeOffset.UtcNow;
                await tls.WriteAsync(CloudDirectTicket.Create(key, "cloud:4294967295", issued, issued.AddSeconds(30)), deadline.Token);
                byte[] reply = new byte[Encoding.ASCII.GetByteCount(CloudDirectTicket.Accepted)];
                await tls.ReadExactlyAsync(reply, deadline.Token);
                byte profile = reply[^2];
                reply[^2] = (byte)'0';
                lastReady = profile is (byte)'0' or (byte)'1'
                    && Encoding.ASCII.GetString(reply) == CloudDirectTicket.Accepted;
                if (lastReady) Volatile.Write(ref nativeTownProfile140, profile == (byte)'1');
            }
            catch (Exception error) when (error is IOException or SocketException or AuthenticationException
                || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                lastReady = false;
            }
            lastProbe = now;
            return lastReady;
        }
        finally { gate.Release(); }
    }

    internal DirectLaunchAdmission Issue(SessionStore.Session session, bool sirocoGuideChannel = false, bool ozmaGuideChannel = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (session.ExpiresUtc <= now || session.Stop.IsCancellationRequested)
            throw new InvalidOperationException("Direct launch session expired.");
        DateTimeOffset expires = session.ExpiresUtc < now.AddHours(12) ? session.ExpiresUtc : now.AddHours(12);
        return new(GameTunnel.Profile, session.Mid, GameTunnel.AdmissionPorts(sirocoGuideChannel, ozmaGuideChannel), expires, true, NativeTownProfile140,
            "tls-direct-v1", gameAddress, 7001,
            Convert.ToBase64String(CloudDirectTicket.Create(key, "cloud:" + session.Mid, now, expires)), certificateSha256);
    }

    public void Dispose() { CryptographicOperations.ZeroMemory(key); gate.Dispose(); }
}

internal sealed record DirectLaunchAdmission(string Profile, string AccountMid, int[] Ports, DateTimeOffset ExpiresUtc,
    bool NativePartyNotices, bool NativeTownProfile140, string Transport, string GameAddress, int ChannelPort,
    string DirectTicket, string CertificateSha256);

using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace DNF100.CloudLauncher;

internal sealed class CloudAttestation : IAsyncDisposable
{
    internal CloudDirectLaunch DirectLaunch { get; }
    private readonly CancellationTokenSource stopping = new();
    private readonly Task serving;
    internal string PipeName { get; } = "DNF100.Cloud." + Guid.NewGuid().ToString("N");
    internal string Nonce { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    internal CloudAttestation(CloudDirectLaunch launch)
    {
        DirectLaunch = launch;
        serving = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var pipe = CreateCurrentUserPipe();
                await pipe.WaitForConnectionAsync(stopping.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                byte[] challenge = new byte[Nonce.Length];
                await pipe.ReadExactlyAsync(challenge, timeout.Token);
                if (!CryptographicOperations.FixedTimeEquals(challenge, Encoding.ASCII.GetBytes(Nonce)))
                    continue;
                var proof = new
                {
                    Schema = 2,
                    Profile = "s9a1-100cn-v1",
                    Ready = DirectLaunch.ExpiresUtc > DateTimeOffset.UtcNow,
                    AccountMid = DirectLaunch.AccountMid,
                    ExpiresUtc = DirectLaunch.ExpiresUtc,
                    NativePartyNotices = true,
                    NativeTownProfile140 = DirectLaunch.NativeTownProfile140,
                    ChannelPort = 7001,
                    GamePort = 10019,
                    Transport = CloudDirectLaunch.Transport,
                    DirectLaunch.GameAddress,
                    DirectLaunch.DirectTicket,
                    DirectLaunch.CertificateSha256,
                    Ports = DirectLaunch.GrantedPorts
                };
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(proof);
                await pipe.WriteAsync(BitConverter.GetBytes(body.Length), timeout.Token);
                await pipe.WriteAsync(body, timeout.Token);
                await pipe.FlushAsync(timeout.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException)
            {
                if (stopping.IsCancellationRequested) return;
            }
        }
    }

    private NamedPipeServerStream CreateCurrentUserPipe()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("无法确认登录器的 Windows 用户身份。");
        // CurrentUserOnly uses TokenOwner, which becomes Administrators under
        // UAC elevation. Keep both the owner and DACL bound to the actual user.
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        await serving;
    }
}

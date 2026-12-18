using System.IO.Pipes;
using DNF100.CloudLauncher;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

// The desktop only hands off authenticated TLS launch parameters. The game
// process owns its remote sockets for the remainder of the session.
internal static class CloudStartupVerification
{
    internal static DirectCloudConfiguration Verify(string pipeName, string nonce, bool nativePartyNotices, bool nativeTownProfile140)
    {
        if (!pipeName.StartsWith("DNF100.Cloud.", StringComparison.Ordinal) || pipeName.Length > 80
            || nonce.Length != 64 || !nonce.All(Uri.IsHexDigit))
            throw new InvalidDataException("云服登录器就绪交接参数不合法。");
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
        // The desktop is normally unelevated while this launcher needs UAC.
        // Compare the stable user SID, not TokenOwner (Administrators when elevated).
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is null || pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) != identity.User)
            throw new UnauthorizedAccessException("云服登录器通信管道不属于当前 Windows 用户。");
        pipe.WriteAsync(Encoding.ASCII.GetBytes(nonce), timeout.Token).AsTask().GetAwaiter().GetResult();
        pipe.FlushAsync(timeout.Token).GetAwaiter().GetResult();
        byte[] header = new byte[4];
        pipe.ReadExactlyAsync(header, timeout.Token).AsTask().GetAwaiter().GetResult();
        int length = BitConverter.ToInt32(header);
        if (length is < 2 or > 8192) throw new InvalidDataException("云服登录器就绪信息长度异常。");
        byte[] body = new byte[length];
        pipe.ReadExactlyAsync(body, timeout.Token).AsTask().GetAwaiter().GetResult();
        using var document = JsonDocument.Parse(body);
        return Validate(document.RootElement, nativePartyNotices, nativeTownProfile140);
    }

    internal static DirectCloudConfiguration Validate(JsonElement proof, bool nativePartyNotices, bool nativeTownProfile140, DateTimeOffset? utcNow = null)
    {
        CloudAdmissionLifetime.Validate(proof.GetProperty("ExpiresUtc").GetDateTimeOffset(), utcNow ?? DateTimeOffset.UtcNow);
        if (proof.GetProperty("Schema").GetInt32() != 2
            || proof.GetProperty("Profile").GetString() != "s9a1-100cn-v1"
            || !proof.GetProperty("Ready").GetBoolean()
            || !nativePartyNotices || !proof.GetProperty("NativePartyNotices").GetBoolean()
            || proof.GetProperty("NativeTownProfile140").GetBoolean() != nativeTownProfile140
            || proof.GetProperty("ChannelPort").GetInt32() != 7001
            || proof.GetProperty("GamePort").GetInt32() != 10019
            || !uint.TryParse(proof.GetProperty("AccountMid").GetString(), out uint mid) || mid == 0
            || proof.GetProperty("Transport").GetString() != "tls-direct-v1")
            throw new InvalidDataException("云服连接尚未就绪，或服务端与客户端协议配置不匹配。");
        string address = proof.GetProperty("GameAddress").GetString() ?? "";
        string pin = proof.GetProperty("CertificateSha256").GetString() ?? "";
        string encoded = proof.GetProperty("DirectTicket").GetString() ?? "";
        byte[] ticket;
        try { ticket = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw new InvalidDataException("云服直连票据格式无效。"); }
        int[] ports = proof.GetProperty("Ports").EnumerateArray().Select(p => p.GetInt32()).ToArray();
        if (!DirectCloudConfiguration.ValidAddress(address) || pin.Length != 64 || !pin.All(Uri.IsHexDigit)
            || ticket.Length is < 33 or > 256 || ticket.Any(b => b > 127 || b == 0)
            || Convert.ToBase64String(ticket) != encoded || !CloudDirectPorts.IsKnownProfile(ports))
            throw new InvalidDataException("云服直连地址、证书或票据与当前版本不匹配。");
        return new(address, pin, ticket, proof.GetProperty("ExpiresUtc").GetDateTimeOffset(), nativeTownProfile140);
    }

    internal static int SelfTest()
    {
        var proof = new
        {
            Schema = 2, Profile = "s9a1-100cn-v1", Ready = true, NativePartyNotices = true,
            NativeTownProfile140 = false, ChannelPort = 7001, GamePort = 10019,
            AccountMid = "1", ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(1), Transport = "tls-direct-v1",
            GameAddress = "203.0.113.7", CertificateSha256 = new string('A', 64),
            DirectTicket = Convert.ToBase64String(Encoding.ASCII.GetBytes(new string('T', 96))),
            Ports = CloudDirectPorts.Current
        };
        using var valid = JsonDocument.Parse(JsonSerializer.Serialize(proof));
        var configuration = Validate(valid.RootElement, true, false);
        byte[] native = configuration.NativeBytes();
        if (native.Length != 328 || BitConverter.ToUInt32(native, 0) != 328 || BitConverter.ToUInt32(native, 4) != 1
            || Encoding.ASCII.GetString(native, 8, 11) != "203.0.113.7" || BitConverter.ToUInt32(native, 64) != 96)
            throw new InvalidDataException("Direct native handoff layout mismatch.");
        foreach (var invalid in new[]
        {
            proof with { Ready = false }, proof with { Profile = "hf100-legacy" },
            proof with { NativePartyNotices = false }, proof with { NativeTownProfile140 = true },
            proof with { ChannelPort = 7002 }, proof with { GamePort = 10020 },
            proof with { AccountMid = "0" }, proof with { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1) },
            proof with { Schema = 1 }, proof with { Transport = "wss-relay-v1" },
            proof with { GameAddress = "127.0.0.1" }, proof with { GameAddress = "0.0.0.0" },
            proof with { CertificateSha256 = "bad" }, proof with { DirectTicket = "bad" },
            proof with { Ports = [7001] }, proof with { ExpiresUtc = DateTimeOffset.UtcNow.AddHours(13) }
        })
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(invalid));
            bool rejected = false;
            try { Validate(document.RootElement, true, false); }
            catch (InvalidDataException) { rejected = true; }
            if (!rejected) throw new Exception("Invalid cloud startup attestation accepted.");
        }
        Console.WriteLine("PASS cloud startup profile, readiness, account, expiry and native field-width checks; no game process started.");
        return 0;
    }
}

internal sealed record DirectCloudConfiguration(string Address, string CertificateSha256, byte[] Ticket,
    DateTimeOffset ExpiresUtc, bool NativeTownProfile140)
{
    internal static bool ValidAddress(string value) => IPAddress.TryParse(value, out var ip)
        && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == value && !IPAddress.IsLoopback(ip)
        && ip.GetAddressBytes()[0] is > 0 and < 224 && !ip.Equals(IPAddress.Broadcast);
    internal byte[] NativeBytes()
    {
        var bytes = new byte[328];
        BitConverter.GetBytes(328u).CopyTo(bytes, 0); BitConverter.GetBytes(1u).CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes(Address).CopyTo(bytes, 8);
        Convert.FromHexString(CertificateSha256).CopyTo(bytes, 24);
        BitConverter.GetBytes(ExpiresUtc.ToUnixTimeSeconds()).CopyTo(bytes, 56);
        BitConverter.GetBytes((uint)Ticket.Length).CopyTo(bytes, 64); Ticket.CopyTo(bytes, 68);
        BitConverter.GetBytes(NativeTownProfile140 ? 1u : 0u).CopyTo(bytes, 324);
        return bytes;
    }
    public override string ToString() => "DirectCloudConfiguration (credentials redacted)";
}

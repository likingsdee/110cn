using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DNF100.CloudLauncher;

internal static class CloudDirectLaunchVerification
{
    internal static async Task RunAsync(Action<bool, string> check, bool verifyElevation = false)
    {
        await CloudDirectToolsVerification.RunAsync(check);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string ticket = Convert.ToBase64String(Encoding.ASCII.GetBytes(new string('t', 96)));
        string certificate = new('A', 64);
        var valid = new CloudBackend.LaunchAdmission("s9a1-100cn-v1", "42", CloudDirectPorts.Current,
            now.AddHours(12), true, false, "tls-direct-v1", "103.236.92.250", 7001, ticket, certificate);
        var direct = CloudBackend.ValidateLaunchAdmission(valid, "42", false, certificate, now);
        check(direct.GameAddress == valid.GameAddress && direct.DirectTicket == ticket,
            "authenticated direct admission preserves address and in-memory signed ticket");
        check(direct.GrantedPorts.Contains(10067) && direct.GrantedPorts.Contains(10068),
            "Siroco raid and guide channels are both authorized");
        int[] guidePorts = [10050, 10054, 10063, 10068, 10072, 10073, 10076, 10078];
        check(guidePorts.All(direct.GrantedPorts.Contains), "all supported guide channels are available in the current grant");
        var siroco = CloudBackend.ValidateLaunchAdmission(valid with { Ports = CloudDirectPorts.Siroco },
            "42", false, certificate, now);
        await using (var sirocoPipe = new CloudAttestation(siroco))
        {
            var verified = await Task.Run(() => CloudStartupVerification.Verify(sirocoPipe.PipeName, sirocoPipe.Nonce, true, false));
            check(siroco.GrantedPorts.Contains(10068) && !siroco.GrantedPorts.Contains(10078) && verified.Address == direct.GameAddress,
                "0.2.6 gateway grant survives handoff with only its original channels");
        }
        var legacy = CloudBackend.ValidateLaunchAdmission(valid with { Ports = CloudDirectPorts.Legacy },
            "42", false, certificate, now);
        await using (var legacyPipe = new CloudAttestation(legacy))
        {
            var verified = await Task.Run(() => CloudStartupVerification.Verify(legacyPipe.PipeName, legacyPipe.Nonce, true, false));
            check(!legacy.GrantedPorts.Contains(10068) && verified.Address == direct.GameAddress,
                "previous gateway profile survives the native handoff without adding guide access");
        }
        foreach(double seconds in new[]{43210.0021944,43500d})
        {
            var skewed = valid with { ExpiresUtc = now.AddSeconds(seconds) };
            var accepted = CloudBackend.ValidateLaunchAdmission(skewed,"42",false,certificate,now);
            check(accepted.ExpiresUtc == skewed.ExpiresUtc,"small clock skew accepted without changing signed expiration: "+seconds);
            using var handoff = JsonDocument.Parse(JsonSerializer.Serialize(new {
                Schema=2, Profile=skewed.Profile, Ready=true, NativePartyNotices=true,
                NativeTownProfile140=false, ChannelPort=7001, GamePort=10019, AccountMid="42",
                ExpiresUtc=skewed.ExpiresUtc, Transport=skewed.Transport, GameAddress=skewed.GameAddress,
                CertificateSha256=certificate, DirectTicket=ticket, Ports=CloudDirectPorts.Current
            }));
            var native = CloudStartupVerification.Validate(handoff.RootElement,true,false,now);
            check(native.ExpiresUtc == skewed.ExpiresUtc && BitConverter.ToInt64(native.NativeBytes(),56)==skewed.ExpiresUtc.ToUnixTimeSeconds(),
                "same skewed ticket survives UI-to-native handoff unchanged: "+seconds);
            foreach (var rejectedNow in new[]{skewed.ExpiresUtc,skewed.ExpiresUtc.AddSeconds(-43500).AddTicks(-1)})
            {
                bool refused=false;
                try{CloudStartupVerification.Validate(handoff.RootElement,true,false,rejectedNow);}catch(InvalidDataException){refused=true;}
                check(refused,"handoff rejects expired or beyond upper skew boundary");
            }
        }
        foreach (var (invalid, name) in new[]
        {
            (valid with {Profile = "other"}, "profile"), (valid with {AccountMid = "43"}, "account"),
            (valid with {NativePartyNotices = false}, "native party notices"),
            (valid with {NativeTownProfile140 = true}, "town field width"),
            (valid with {ExpiresUtc = now}, "expired admission"),
            (valid with {ExpiresUtc = now.AddHours(12).AddMinutes(5).AddTicks(1)}, "admission beyond bounded clock-skew allowance"),
            (valid with {Ports = [7001, 10019]}, "incomplete port set"),
            (valid with {Ports = CloudDirectPorts.Current.Where(port => port != 10067).ToArray()}, "missing raid channel"),
            (valid with {Ports = [..CloudDirectPorts.Siroco, 10077]}, "unlisted replacement for the Ozma guide port"),
            (valid with {Ports = [..CloudDirectPorts.Legacy, 10070]}, "unlisted replacement for the guide port"),
            (valid with {Ports = [..CloudDirectPorts.Current, 7001]}, "duplicate port"),
            (valid with {Transport = "websocket"}, "legacy transport"),
            (valid with {GameAddress = "example.com"}, "hostname"),
            (valid with {GameAddress = "127.1"}, "abbreviated IPv4"),
            (valid with {GameAddress = "::1"}, "IPv6"),
            (valid with {GameAddress = "127.0.0.1"}, "loopback address"),
            (valid with {GameAddress = "224.0.0.1"}, "multicast address"),
            (valid with {GameAddress = "0.0.0.0"}, "unspecified address"),
            (valid with {ChannelPort = 7002}, "channel port"),
            (valid with {DirectTicket = "not-base64"}, "malformed ticket"),
            (valid with {DirectTicket = Convert.ToBase64String(new byte[32])}, "short ticket"),
            (valid with {DirectTicket = ticket + "\n"}, "noncanonical ticket"),
            (valid with {DirectTicket = new string('A', 4100)}, "oversized ticket"),
            (valid with {DirectTicket = Convert.ToBase64String(Enumerable.Repeat((byte)'T', 257).ToArray())}, "oversized decoded ticket"),
            (valid with {DirectTicket = Convert.ToBase64String(new byte[96])}, "NUL-containing ticket"),
            (valid with {DirectTicket = Convert.ToBase64String(Enumerable.Repeat((byte)128, 96).ToArray())}, "non-ASCII ticket"),
            (valid with {CertificateSha256 = new string('0', 64)}, "different gateway certificate"),
            (valid with {CertificateSha256 = "bad"}, "malformed certificate")
        })
        {
            bool rejected = false;
            try { CloudBackend.ValidateLaunchAdmission(invalid, "42", false, certificate, now); }
            catch (InvalidDataException error)
            {
                rejected = true;
                if(name=="expired admission") check(error.Message.Contains("AUTH_EXPIRED"),"expired authorization has a specific diagnostic");
                if(name=="admission beyond bounded clock-skew allowance") check(error.Message.Contains("AUTH_EXPIRY_RANGE"),"excess future lifetime has a specific diagnostic");
            }
            check(rejected, "direct admission rejects " + name);
        }
        check(!direct.ToString().Contains(ticket) && !valid.ToString().Contains(ticket),
            "credential objects redact their diagnostic text");
        foreach (string mid in new[] { "0", " 42 ", "+42", "042", "4294967296" })
        {
            bool rejected = false;
            try { CloudBackend.ValidateLaunchAdmission(valid with {AccountMid = mid}, mid, false, certificate, now); }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, "direct admission rejects noncanonical account " + mid);
        }
        string configuration = NativeCloudLaunch.CreateConfiguration("synthetic-client", direct, false);
        using (var publicConfiguration = JsonDocument.Parse(configuration))
        {
            var server = publicConfiguration.RootElement.GetProperty("server");
            check(server.GetProperty("channelListen").GetString() == "103.236.92.250:7001"
                && server.GetProperty("advertiseIp").GetString() == "103.236.92.250"
                && publicConfiguration.RootElement.GetProperty("client").GetProperty("cloudDirect").GetBoolean(),
                "native configuration uses the public direct address and direct mode");
            check(!configuration.Contains(ticket) && !configuration.Contains(certificate)
                && !configuration.Contains("directTicket", StringComparison.OrdinalIgnoreCase),
                "native configuration omits direct credentials and preserves memory-only handoff");
            check(publicConfiguration.RootElement.GetProperty("protocol").GetProperty("gameOuterToken").GetString()
                == "de509f65e9ccaae621cb7278fc2b8e6c", "legacy native outer token remains independent of direct admission");
        }
        await using var attestation = new CloudAttestation(direct);
        using var pipe = new NamedPipeClientStream(".", attestation.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await pipe.ConnectAsync(timeout.Token);
        await pipe.WriteAsync(Encoding.ASCII.GetBytes(attestation.Nonce), timeout.Token);
        await pipe.FlushAsync(timeout.Token);
        byte[] header = new byte[4];
        await pipe.ReadExactlyAsync(header, timeout.Token);
        byte[] body = new byte[BitConverter.ToInt32(header)];
        await pipe.ReadExactlyAsync(body, timeout.Token);
        using var proof = JsonDocument.Parse(body);
        check(proof.RootElement.GetProperty("Schema").GetInt32() == 2,
            "direct launch hands off schema2 without a desktop relay");
        var root = proof.RootElement;
        check(root.GetProperty("Ready").GetBoolean() && root.GetProperty("Transport").GetString() == "tls-direct-v1"
            && root.GetProperty("DirectTicket").GetString() == ticket
            && root.GetProperty("CertificateSha256").GetString() == certificate
            && root.GetProperty("GameAddress").GetString() == direct.GameAddress
            && root.GetProperty("ChannelPort").GetInt32() == 7001
            && root.GetProperty("Ports").EnumerateArray().Select(x => x.GetInt32()).SequenceEqual(CloudDirectPorts.Current),
            "current-user pipe carries the complete authenticated direct transport contract");
        pipe.Dispose();
        CloudStartupVerification.Verify(attestation.PipeName, attestation.Nonce, true, false);
        check(true, "native verifier accepts the direct desktop handoff");
        bool wrongNonce = false;
        try { CloudStartupVerification.Verify(attestation.PipeName, new string('0', 64), true, false); }
        catch (EndOfStreamException) { wrongNonce = true; }
        check(wrongNonce, "direct handoff rejects an unmatched nonce");
        if (verifyElevation) await CloudRelayVerification.VerifyElevatedClientAsync(attestation, check);
        await attestation.DisposeAsync();
        await CloudProcessVerification.VerifyAsync(check, verifyElevation);
    }
}

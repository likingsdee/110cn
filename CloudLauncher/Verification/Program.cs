using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DNF100.CloudLauncher;

if (args is ["--player-update-log"])
{
    PlayerUpdateLogVerification.Run((ok, name) =>
    {
        if (!ok) throw new InvalidOperationException("FAILED " + name);
        Console.WriteLine("PASS " + name);
    });
    return;
}

if (args is ["--credentials-only"])
{
    int count = 0;
    RememberedCredentialVerification.Run((ok, name) =>
    {
        if (!ok) throw new InvalidOperationException("FAILED " + name);
        Console.WriteLine("PASS " + name); count++;
    });
    Console.WriteLine($"Remembered credential verification passed ({count} checks).");
    return;
}

if (args is ["--direct-only"])
{
    int count = 0;
    await CloudDirectLaunchVerification.RunAsync((ok, name) =>
    {
        if (!ok) throw new InvalidOperationException("FAILED " + name);
        Console.WriteLine("PASS " + name); count++;
    });
    Console.WriteLine($"Direct launch verification passed ({count} checks).");
    return;
}

if (args is ["--direct-process-only"])
{
    int count = 0;
    await CloudProcessVerification.VerifyAsync((ok, name) =>
    {
        if (!ok) throw new InvalidOperationException("FAILED " + name);
        Console.WriteLine("PASS " + name); count++;
    });
    Console.WriteLine($"Direct process verification passed ({count} checks).");
    return;
}

if (args is ["--launcher-download-tests"])
{
    int count = 0;
    await LauncherSelfUpdateVerification.RunAsync((ok, name) =>
    {
        if (!ok) throw new InvalidOperationException("FAILED " + name);
        Console.WriteLine("PASS " + name); count++;
    });
    Console.WriteLine($"Launcher download verification passed ({count} checks).");
    return;
}

if (args is ["--updates-only"])
{
    int updateChecks = 0;
    try
    {
        await DeltaUpdateVerification.RunAsync((condition, name) =>
        {
            if (!condition) throw new InvalidOperationException("FAILED " + name);
            updateChecks++;
            Console.WriteLine("PASS " + name);
        });
        await ClientUpdateVerification.RunAsync((condition, name) =>
        {
            if (!condition) throw new InvalidOperationException("FAILED " + name);
            updateChecks++;
            Console.WriteLine("PASS " + name);
        });
        Console.WriteLine($"Update verification passed ({updateChecks} checks).");
    }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}

if (args.Length == 2 && args[0] == "--inherited-elevation-client")
{
    using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
    bool administrator = new System.Security.Principal.WindowsPrincipal(identity)
        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    File.WriteAllText(args[1], administrator ? "PASS" : "NOT_ELEVATED");
    Environment.ExitCode = administrator ? 0 : 1;
    return;
}

if (args.Length == 3 && args[0] == "--elevated-process-fixture")
{
    File.WriteAllText(args[1], Environment.ProcessId.ToString());
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!File.Exists(args[2])) await Task.Delay(50, deadline.Token);
    return;
}

if (args.Length == 4 && args[0] == "--pipe-elevation-client")
{
    try
    {
        await CloudPipeVerification.VerifyElevatedAsync(args[1], args[2]);
        File.WriteAllText(args[3], "PASS");
        return;
    }
    catch (Exception error)
    {
        File.WriteAllText(args[3], error.ToString());
        Environment.ExitCode = 1;
        return;
    }
}

try
{
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAILED " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}
bool Rejected(Action operation)
{
    try { operation(); return false; }
    catch (ArgumentException) { return true; }
}

using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
{
    if (!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
    {
        bool refused = false;
        try { NativeCloudLaunch.CreateResourceStartInfo("unused.exe", AppContext.BaseDirectory, []); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "non-elevated start rejects without requesting per-game UAC");
    }
}

using var key = RSA.Create(2048);
var request = new CertificateRequest("CN=launcher-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
string pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
Check(CloudBackend.IsCertificateTrusted(certificate, SslPolicyErrors.None, ""), "system-trusted certificate");
Check(!CloudBackend.IsCertificateTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, ""), "untrusted certificate blocked");
Check(CloudBackend.IsCertificateTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, pin), "explicit matching certificate pin");
Check(!CloudBackend.IsCertificateTrusted(certificate, SslPolicyErrors.None, new string('0', 64)), "wrong pin blocked even when trusted");
using var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
string expiredPin = Convert.ToHexString(SHA256.HashData(expired.RawData));
Check(!CloudBackend.IsCertificateTrusted(expired, SslPolicyErrors.None, expiredPin), "expired pinned certificate blocked");

var defaults = new LauncherSettings("https://103.236.92.250:7443", "", "", true);
CloudBackend.ValidateSettings(defaults);
Check(Rejected(() => CloudBackend.ValidateSettings(defaults with { ServerUrl = "http://103.236.92.250:7443" })), "plain HTTP blocked");
Check(Rejected(() => CloudBackend.ValidateSettings(defaults with { ServerUrl = "https://name:password@example.com" })), "URL credentials blocked");
Check(Rejected(() => CloudBackend.ValidateSettings(defaults with { CertificateSha256 = "bad-pin" })), "invalid fingerprint blocked");

string directory = Path.Combine(AppContext.BaseDirectory, "isolated-settings");
Directory.CreateDirectory(directory);
string file = Path.Combine(directory, "settings-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    var backend = new CloudBackend(file);
    backend.SaveSettings(defaults with { Account = "RememberMe", CertificateSha256 = pin });
    Check(new CloudBackend(file).Settings.Account == "RememberMe", "remembered account survives restart");
    backend.SaveSettings(defaults with { Account = "ForgetMe", RememberAccount = false });
    string json = File.ReadAllText(file);
    Check(!json.Contains("ForgetMe") && !json.Contains("password", StringComparison.OrdinalIgnoreCase), "settings omit forgotten account and passwords");
}
finally
{
    if (File.Exists(file)) File.Delete(file);
}
await CloudRelayVerification.RunAsync(Check, args.Contains("--verify-elevation"));
await CloudDirectLaunchVerification.RunAsync(Check, args.Contains("--verify-elevation"));
RememberedCredentialVerification.Run(Check);
PlayerUpdateLogVerification.Run(Check);
Console.WriteLine($"Launcher verification passed ({checks} checks).");
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
}

using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace DNF100.CloudLauncher;

public static class BackendFactory
{
    public static ILauncherBackend Create() => new CloudBackend();
}

internal sealed class CloudBackend : ILauncherBackend
{
    private const string DefaultServer = "https://103.236.92.250:7443";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string settingsPath;
    private int activeGame;

    public LauncherSettings Settings { get; private set; }
    public bool HasActiveGame => Volatile.Read(ref activeGame) == 2;

    internal CloudBackend(string? customSettingsPath = null)
    {
        string settingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HF100CloudLauncher");
        settingsPath = customSettingsPath ?? Path.Combine(settingsDirectory, "settings.json");
        Settings = new LauncherSettings(DefaultServer, FindClientDirectory(), "", true, "");
        if (File.Exists(settingsPath))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(settingsPath), Json);
                if (saved is not null)
                {
                    ValidateSettings(saved);
                    Settings = saved;
                }
            }
            catch (Exception error) when (error is IOException or JsonException or ArgumentException)
            {
                // Keep the unreadable file for recovery and show usable defaults.
            }
        }
    }

    public void SaveSettings(LauncherSettings settings)
    {
        ValidateSettings(settings);
        settings = settings with
        {
            ServerUrl = settings.ServerUrl.Trim().TrimEnd('/'),
            Account = settings.RememberAccount ? settings.Account.Trim() : "",
            CertificateSha256 = NormalizeFingerprint(settings.CertificateSha256)
        };
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        string temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json));
            File.Move(temporary, settingsPath, true);
            Settings = settings;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public async Task<string> CheckServerAsync()
    {
        using var http = CreateClient();
        var info = await ReadInfoAsync(http);
        return info.AdapterReady ? "账号网关在线，游戏入场接口已就绪。" :
            "账号网关在线。" + info.Notice;
    }

    public async Task<string> RegisterAsync(string account, string password)
    {
        using var http = CreateClient();
        await ReadInfoAsync(http);
        using var response = await http.PostAsJsonAsync("api/v1/register", new { account, password });
        var result = await ReadResponseAsync<Registration>(response);
        return $"账号 {result.Account} 注册成功，账号编号 {result.AccountMid}。";
    }

    public async Task<string> UpdateAsync(IProgress<UpdateProgress> progress, CancellationToken cancellation)
    {
        if (Interlocked.CompareExchange(ref activeGame, 1, 0) != 0)
            throw new InvalidOperationException("游戏或启动操作正在运行，退出后才能更新。");
        try
        {
            LauncherSettings snapshot = Settings;
            using var http = CreateClient(snapshot);
            http.Timeout = Timeout.InfiniteTimeSpan;
            await CheckLauncherUpdateAsync(http, snapshot.ClientDirectory, progress, cancellation);
            if (string.IsNullOrWhiteSpace(snapshot.ClientDirectory))
                return "登录器版本检查完成，请选择完整客户端目录。";
            var updater = CreateUpdater(http, snapshot);
            return await Task.Run(async () =>
            {
                using var lease = updater.Acquire();
                return await updater.UpdateAsync(progress, cancellation);
            }, cancellation);
        }
        finally { Volatile.Write(ref activeGame, 0); }
    }

    private static ClientUpdater CreateUpdater(HttpClient http, LauncherSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ClientDirectory) || !File.Exists(Path.Combine(settings.ClientDirectory, "DNF.exe")))
            throw new InvalidOperationException("请先选择包含 DNF.exe 的完整客户端目录。");
        return new ClientUpdater(http, settings.ClientDirectory, () => NativeCloudLaunch.EnsureClientIdle(settings.ClientDirectory));
    }

    private static async Task CheckLauncherUpdateAsync(HttpClient http, string clientDirectory, IProgress<UpdateProgress>? progress, CancellationToken cancellation)
    {
        if (!string.IsNullOrWhiteSpace(clientDirectory)) NativeCloudLaunch.EnsureClientIdle(clientDirectory);
        string executable = Environment.ProcessPath ?? throw new IOException("无法确认登录器路径。");
        Version version = typeof(CloudBackend).Assembly.GetName().Version!;
        var updater = new LauncherSelfUpdater(http, executable, version);
        var candidate = await updater.PrepareAsync(progress, cancellation);
        if (candidate is null) return;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(clientDirectory)) NativeCloudLaunch.EnsureClientIdle(clientDirectory);
        }
        catch
        {
            LauncherSelfUpdater.Discard(candidate);
            throw;
        }
        progress?.Report(new($"登录器 {candidate.Version} 已校验，准备自动重启…", 100, false));
        try { await LauncherUpdateHandoff.BeginAsync(candidate.Path, candidate.Sha256, cancellation); }
        catch
        {
            // A helper already running may own/lock the candidate; preserve its
            // terminal receipt and the original error rather than forcing it out.
            try { LauncherSelfUpdater.Discard(candidate); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
        throw new LauncherRestartRequiredException();
    }

    public async Task<string> StartAsync(string account, string password, IProgress<string> progress,
        IProgress<UpdateProgress>? updateProgress = null, CancellationToken cancellation = default, Action? authenticated = null)
    {
        if (Interlocked.CompareExchange(ref activeGame, 1, 0) != 0)
            throw new InvalidOperationException("当前客户端仍在运行，请退出游戏后再登录。");
        CloudAttestation? attestation = null;
        LoginSession? session = null;
        LauncherSettings launchSettings = Settings;
        bool handedOff = false;
        IDisposable? updateLease = null;
        try
        {
            using var updates = CreateClient(launchSettings);
            updates.Timeout = Timeout.InfiniteTimeSpan;
            await CheckLauncherUpdateAsync(updates, launchSettings.ClientDirectory, updateProgress, cancellation);
            var updater = CreateUpdater(updates, launchSettings);
            string updateResult = await Task.Run(async () =>
            {
                updateLease = updater.Acquire();
                return await updater.UpdateAsync(updateProgress, cancellation);
            }, cancellation);
            progress.Report(updateResult);
            cancellation.ThrowIfCancellationRequested();
            progress.Report("正在连接账号网关…");
            string gatewayCertificate = "";
            using var http = CreateClient(launchSettings, fingerprint => gatewayCertificate = fingerprint);
            var info = await ReadInfoAsync(http);
            progress.Report("正在验证账号…");
            using var response = await http.PostAsJsonAsync("api/v1/login", new { account, password });
            session = await ReadResponseAsync<LoginSession>(response);
            ValidateLoginSession(session, DateTimeOffset.UtcNow, authenticated);
            if (!info.AdapterReady)
                throw new InvalidOperationException("账号验证通过。" + info.Notice);

            progress.Report("正在核对云服游戏入口…");
            using var launchResponse = await http.PostAsJsonAsync("api/v1/launch", new { token = session.Token, sirocoGuideChannel = true, ozmaGuideChannel = true });
            var launch = await ReadResponseAsync<LaunchAdmission>(launchResponse);
            var direct = ValidateLaunchAdmission(launch, session.AccountMid, info.NativeTownProfile140,
                gatewayCertificate, DateTimeOffset.UtcNow);
            progress.Report("正在准备游戏直连授权…");
            attestation = new CloudAttestation(direct);
            Process game = await NativeCloudLaunch.StartAsync(launchSettings.ClientDirectory, attestation,
                launch.NativeTownProfile140, progress);
            await attestation.DisposeAsync();
            attestation = null;
            Volatile.Write(ref activeGame, 2);
            _ = ObserveGameAsync(game, progress);
            handedOff = true;
            return "客户端已启动并直接连接云服，现在可以关闭登录器。";
        }
        finally
        {
            updateLease?.Dispose();
            if (!handedOff)
            {
                if (attestation is not null) await attestation.DisposeAsync();
                Volatile.Write(ref activeGame, 0);
            }
        }
    }

    internal static void ValidateLoginSession(LoginSession session, DateTimeOffset now, Action? authenticated)
    {
        if (string.IsNullOrEmpty(session.Token) || !uint.TryParse(session.AccountMid, out uint mid) || mid == 0
            || session.ExpiresUtc <= now)
            throw new InvalidOperationException("账号网关未返回有效登录会话。");
        authenticated?.Invoke();
    }

    private async Task ObserveGameAsync(Process game, IProgress<string> progress)
    {
        try
        {
            await NativeCloudLaunch.WaitForGameExitAsync(game);
            progress.Report("游戏已退出，可以重新登录或更新。");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // This optional observer owns only a process handle, never game transport.
            progress.Report("无法继续观察游戏状态；更新前仍会重新核对客户端进程。");
        }
        finally
        {
            game.Dispose();
            Volatile.Write(ref activeGame, 0);
        }
    }

    internal static CloudDirectLaunch ValidateLaunchAdmission(LaunchAdmission launch, string accountMid,
        bool nativeTownProfile140, string gatewayCertificate, DateTimeOffset now)
    {
        CloudAdmissionLifetime.Validate(launch.ExpiresUtc, now);
        bool ticketValid = false;
        try
        {
            if (launch.DirectTicket is {Length: > 0 and <= 344} ticket)
            {
                byte[] decoded = Convert.FromBase64String(ticket);
                ticketValid = decoded.Length is >= 33 and <= 256 && decoded.All(b => b is > 0 and < 128)
                    && Convert.ToBase64String(decoded) == ticket;
                CryptographicOperations.ZeroMemory(decoded);
            }
        }
        catch (FormatException) { }
        bool addressValid = IPAddress.TryParse(launch.GameAddress, out var address)
            && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && address.ToString() == launch.GameAddress && !IPAddress.IsLoopback(address)
            && address.GetAddressBytes()[0] is > 0 and < 224;
        if (launch.Profile != "s9a1-100cn-v1" || launch.AccountMid != accountMid
            || !uint.TryParse(accountMid, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out uint mid) || mid == 0
            || mid.ToString(System.Globalization.CultureInfo.InvariantCulture) != accountMid
            || !launch.NativePartyNotices || launch.NativeTownProfile140 != nativeTownProfile140
            || !CloudDirectPorts.IsKnownProfile(launch.Ports)
            || launch.Transport != CloudDirectLaunch.Transport || launch.ChannelPort != 7001 || !addressValid || !ticketValid
            || launch.CertificateSha256 is not {Length:64} || !launch.CertificateSha256.All(Uri.IsHexDigit)
            || gatewayCertificate.Length != 64 || !gatewayCertificate.All(Uri.IsHexDigit)
            || !string.Equals(launch.CertificateSha256, gatewayCertificate, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("云服游戏入口与当前 100CN 客户端配置不匹配。");
        return new(accountMid, launch.ExpiresUtc, nativeTownProfile140, launch.GameAddress,
            launch.DirectTicket, launch.CertificateSha256.ToUpperInvariant(), launch.Ports!.ToArray());
    }

    private HttpClient CreateClient(LauncherSettings? settings = null, Action<string>? observeCertificate = null)
    {
        settings ??= Settings;
        ValidateSettings(settings);
        string pin = NormalizeFingerprint(settings.CertificateSha256);
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
        {
            if (!IsCertificateTrusted(certificate, errors, pin)) return false;
            observeCertificate?.Invoke(Convert.ToHexString(SHA256.HashData(certificate!.RawData)));
            return true;
        };
        return new HttpClient(handler)
        {
            BaseAddress = new Uri(settings.ServerUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 64 * 1024
        };
    }

    internal static bool IsCertificateTrusted(X509Certificate2? certificate, SslPolicyErrors errors, string pin)
    {
        if (certificate is null) return false;
        if (pin.Length == 0) return errors == SslPolicyErrors.None;
        DateTime now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime()) return false;
        byte[] expected = Convert.FromHexString(pin);
        byte[] actual = SHA256.HashData(certificate.RawData);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static async Task<ServerInfo> ReadInfoAsync(HttpClient http)
    {
        try
        {
            using var response = await http.GetAsync("api/v1/info");
            var info = await ReadResponseAsync<ServerInfo>(response);
            if (info.Service != "s9a1-cloud-v1" || info.Profile != "s9a1-100cn-v1" || !info.NativePartyNotices)
                throw new InvalidOperationException("目标地址未提供匹配的 S9A1 100CN 账号网关，请检查服务器设置。");
            return info;
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("无法连接 HF100 账号网关。请检查服务器部署、7443 端口和 TLS 证书设置。");
        }
        catch (TaskCanceledException)
        {
            throw new InvalidOperationException("连接账号网关超时，请检查服务器地址和网络。");
        }
    }

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            ApiError? error = null;
            try { error = await response.Content.ReadFromJsonAsync<ApiError>(Json); }
            catch (JsonException) { }
            string message = error?.Message ?? $"服务器请求失败（{(int)response.StatusCode}）。";
            throw new InvalidOperationException(message);
        }
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json)
                ?? throw new InvalidOperationException("账号网关返回了空响应。");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("账号网关返回的数据格式不匹配。");
        }
    }

    internal static void ValidateSettings(LauncherSettings settings)
    {
        if (!Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("服务器地址须为 HTTPS 网关地址，例如 https://103.236.92.250:7443。");
        string pin = NormalizeFingerprint(settings.CertificateSha256);
        if (pin.Length != 0 && (pin.Length != 64 || !pin.All(Uri.IsHexDigit)))
            throw new ArgumentException("证书 SHA-256 指纹须为 64 位十六进制字符。");
    }

    private static string NormalizeFingerprint(string value) =>
        value.Replace(":", "").Replace(" ", "").Trim().ToUpperInvariant();

    private static string FindClientDirectory()
    {
        string? directory = AppContext.BaseDirectory;
        for (int depth = 0; depth < 5 && directory is not null; depth++)
        {
            if (NativeCloudLaunch.IsMatchingClientDirectory(directory)) return directory;
            directory = Directory.GetParent(directory)?.FullName;
        }
        return "";
    }

    private sealed record ServerInfo(string Service, string Version, bool AdapterReady, string Notice,
        string Profile, bool NativePartyNotices, bool NativeTownProfile140);
    internal sealed record LaunchAdmission(string Profile, string AccountMid, int[] Ports, DateTimeOffset ExpiresUtc,
        bool NativePartyNotices, bool NativeTownProfile140, string Transport, string GameAddress, int ChannelPort,
        string DirectTicket, string CertificateSha256)
    {
        public override string ToString() => "LaunchAdmission (credentials redacted)";
    }
    private sealed record Registration(string Account, string AccountMid);
    internal sealed record LoginSession(string Token, string AccountMid, DateTimeOffset ExpiresUtc);
    private sealed record ApiError(string Code, string Message);
}

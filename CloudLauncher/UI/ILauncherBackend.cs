namespace DNF100.CloudLauncher;

internal sealed class LauncherRestartRequiredException : Exception
{
    internal LauncherRestartRequiredException() : base("登录器更新已准备好，正在自动重启…") { }
}

public sealed record LauncherSettings(
    string ServerUrl,
    string ClientDirectory,
    string Account,
    bool RememberAccount,
    string CertificateSha256 = "");

public interface ILauncherBackend
{
    LauncherSettings Settings { get; }
    bool HasActiveGame => false;
    Task<string> CheckServerAsync();
    Task<string> RegisterAsync(string account, string password);
    Task<string> StartAsync(string account, string password, IProgress<string> progress,
        IProgress<UpdateProgress>? updateProgress = null, CancellationToken cancellation = default, Action? authenticated = null);
    Task<string> UpdateAsync(IProgress<UpdateProgress> progress, CancellationToken cancellation);
    void SaveSettings(LauncherSettings settings);
}

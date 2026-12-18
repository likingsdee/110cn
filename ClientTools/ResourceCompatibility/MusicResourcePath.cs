using System.Diagnostics;

// FMOD opens Music relative to the current working directory. Both working
// directories used by this client must resolve to the same resource tree.
internal sealed record MusicResourcePath(string Source, string Alias, string Mode)
{
    internal static MusicResourcePath Prepare(string client, Action<string> log)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(client));
        string source = Path.Combine(root, "Music");
        string directory = root;
        string alias = Path.Combine(root, "AntiCheatExpert", "InGame", "x64", "Music");
        string stage = "validate-source";
        try
        {
            OrdinaryDirectory(root);
            OrdinaryDirectory(source);
            stage = "validate-working-directory";
            foreach (string segment in new[] { "AntiCheatExpert", "InGame", "x64" })
            {
                directory = Path.Combine(directory, segment);
                try { OrdinaryDirectory(directory); }
                catch (DirectoryNotFoundException) { return Ready("client-root"); }
                catch (FileNotFoundException) { return Ready("client-root"); }
            }
            stage = "inspect-alias";
            var entry = new DirectoryInfo(alias);
            if (entry.LinkTarget is not null || Directory.Exists(alias) || File.Exists(alias))
            {
                VerifyAlias();
                return Ready("existing-link");
            }
            stage = "create-junction";
            // New-Item supports directory junctions without symbolic-link
            // privileges. Paths are data, never interpolated into shell code.
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            start.Environment["DNF_MUSIC_ALIAS"] = alias;
            start.Environment["DNF_MUSIC_SOURCE"] = source;
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; New-Item -ItemType Junction -Path $env:DNF_MUSIC_ALIAS -Target $env:DNF_MUSIC_SOURCE | Out-Null" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("无法启动目录联接创建工具。");
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                process.Kill(true);
                throw new TimeoutException("创建音乐目录联接超过 15 秒。");
            }
            string stderr = errors.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                // Another launcher may have created the correct link concurrently.
                log($"MUSIC_PATH_CREATE_RESULT exit={process.ExitCode} detail={stderr}");
            }
            stage = "verify-junction";
            VerifyAlias();
            return Ready("verified-link");
        }
        catch (Exception error)
        {
            log($"MUSIC_PATH_ERROR stage={stage} client={root} source={source} alias={alias} hresult=0x{error.HResult:X8} detail={error.Message}");
            throw;
        }

        void VerifyAlias()
        {
            var entry = new DirectoryInfo(alias);
            if (entry.LinkTarget is null || !entry.Exists ||
                !Program.SamePath(entry.ResolveLinkTarget(true)?.FullName ?? alias, source))
                throw new IOException("音乐目录已存在或联接无效，无法确认其指向客户端 Music：" + alias);
        }
        MusicResourcePath Ready(string mode)
        {
            log($"MUSIC_PATH_VERIFIED mode={mode} source={source} alias={alias} workingDirectory={directory}");
            return new(source, alias, mode);
        }
    }

    static void OrdinaryDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("需要普通目录：" + path);
    }

    internal void ReportReady(OwnedProcess target)
    {
        if (target.MusicPatched) return;
        Program.Log($"MUSIC_ABSOLUTE_PATH_READY pid={target.Identity.Pid} mode={Mode} source={Source} alias={Alias}");
        target.MusicPatched = true;
    }
}

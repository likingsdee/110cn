using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace S9A1.LauncherUI;

internal static class LauncherDiagnostics
{
    internal static string DirectoryFor(string root) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "S9A1", "LauncherUI", "logs",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToLowerInvariant())))[..24]);

    internal static string CreateLog(string root, string operation)
    {
        var directory = DirectoryFor(root); Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, $"{operation}\n项目：{root}\n服务端日志目录：{Path.Combine(LauncherClientContext.ServerRoot(root), "runtime")}\n", new UTF8Encoding(true));
        return path;
    }

    internal static void Append(string path, string detail) => File.AppendAllText(path, detail + Environment.NewLine, Encoding.UTF8);

    // Use inherited FILE handles, never a pipeline: a long-lived exit watcher or
    // game can inherit stdout and keep a pipeline reader waiting after the script exits.
    internal static ProcessStartInfo Capture(ProcessStartInfo original, string logPath)
    {
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        int fileIndex = original.ArgumentList.IndexOf("-File");
        if (fileIndex < 0 || fileIndex + 1 >= original.ArgumentList.Count) throw new ArgumentException("Missing PowerShell script");
        var parameters = new List<string>();
        for (int index = fileIndex + 2; index < original.ArgumentList.Count; index++)
        {
            string argument = original.ArgumentList[index];
            if (!argument.StartsWith('-') || argument.Length < 2 || !argument[1..].All(char.IsLetterOrDigit))
                throw new ArgumentException("Expected a named PowerShell parameter");
            parameters.Add(argument);
            if (index + 1 < original.ArgumentList.Count && !original.ArgumentList[index + 1].StartsWith('-'))
                parameters.Add(Literal(original.ArgumentList[++index]));
        }
        string arguments = string.Join(" ", parameters);
        string child = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $global:LASTEXITCODE=0; try { & "
            + Literal(original.ArgumentList[fileIndex + 1]) + " " + arguments + "; exit $LASTEXITCODE } catch { [Console]::Error.WriteLine(($_ | Out-String)); exit 1 }";
        string childArguments = "-NoProfile -STA -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(child));
        Append(logPath, "标准输出：" + logPath + ".stdout.log\n错误输出：" + logPath + ".stderr.log");
        string command = "$ErrorActionPreference='Stop'; try { $p=Start-Process -FilePath " + Literal(original.FileName)
            + " -ArgumentList " + Literal(childArguments) + " -WorkingDirectory " + Literal(original.WorkingDirectory)
            + " -WindowStyle Hidden -PassThru -RedirectStandardOutput " + Literal(logPath + ".stdout.log")
            + " -RedirectStandardError " + Literal(logPath + ".stderr.log")
            + "; $null=$p.Handle; $p.WaitForExit(); $result=$p.ExitCode; $p.Dispose(); Add-Content -LiteralPath " + Literal(logPath)
            + " -Encoding UTF8 -Value ('启动脚本退出码：'+$result); exit $result } catch { ($_ | Out-String) | Add-Content -LiteralPath "
            + Literal(logPath) + " -Encoding UTF8; exit 1 }";
        var start = new ProcessStartInfo(original.FileName) { WorkingDirectory = original.WorkingDirectory,
            UseShellExecute = original.UseShellExecute, Verb = original.Verb, WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true };
        foreach (string argument in new[] {"-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command))}) start.ArgumentList.Add(argument);
        return start;
    }
}

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DNF100.CloudLauncher;

internal sealed record LauncherUpdateReady(string Transaction, int HelperProcessId, string ReceiptPath);

internal static class LauncherUpdateHandoff
{
    private const string Owner = "DNF100.LauncherUpdate";
    private const string StagingName = ".dnf100-launcher-updates";
    private sealed record Marker(int Schema, string Owner, string Transaction);
    private sealed record Request(int Schema, string Owner, string Transaction, string Nonce,
        string TargetName, int ParentId, long ParentStartTicks, string OldSha256, string NewSha256, int ExitTimeoutMs);
    private sealed record Receipt(int Schema, string Owner, string Transaction, string TargetName,
        string NewSha256, string Status, string Message, int HelperProcessId);
    private sealed record Layout(string Root, string Stage, string Transaction, string Candidate)
    {
        internal string Part(string name) => Path.Combine(Stage, name);
        internal string Target(string name) => Path.Combine(Root, name);
    }

    internal static string CreateStagingDirectory()
    {
        string target = CurrentExecutable();
        string root = Path.GetDirectoryName(target)!;
        string stage = Path.Combine(root, StagingName, Guid.NewGuid().ToString("N"));
        RejectLinks(stage);
        Directory.CreateDirectory(stage);
        var layout = CandidateLayout(Path.Combine(stage, "candidate.exe"));
        Own(layout);
        return stage;
    }

    // The caller may create the same fixed staging layout itself. The target
    // always comes from the real current executable, never from the caller.
    internal static async Task<LauncherUpdateReady> BeginAsync(string candidatePath, string expectedSha256,
        CancellationToken cancellation = default, TimeSpan? parentExitTimeout = null)
    {
        string target = CurrentExecutable();
        var layout = CandidateLayout(candidatePath);
        Require(Same(layout.Root, Path.GetDirectoryName(target)!), "更新候选不属于当前登录器目录。");
        Require(ValidHash(expectedSha256), "登录器更新 SHA256 无效。");
        int exitMs = checked((int)(parentExitTimeout ?? TimeSpan.FromSeconds(120)).TotalMilliseconds);
        Require(exitMs is >= 1000 and <= 120000, "更新退出等待时间无效。");
        Own(layout);
        try
        {
            Require(!File.Exists(layout.Part("handoff.json")) && !File.Exists(layout.Part("receipt.json"))
                && !File.Exists(layout.Part("rollback.exe")), "此更新目录已经交接，请重新下载。");
            Require(Hash(layout.Candidate).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase), "登录器候选完整 SHA256 不符。");
            using var current = Process.GetCurrentProcess();
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var request = new Request(1, Owner, layout.Transaction, nonce, Path.GetFileName(target),
                current.Id, current.StartTime.ToUniversalTime().Ticks, Hash(target), expectedSha256.ToUpperInvariant(), exitMs);
            WriteJson(layout.Part("handoff.json"), request);
            using var pipe = new NamedPipeServerStream(PipeName(layout.Transaction, nonce), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var start = new ProcessStartInfo(layout.Candidate)
            { UseShellExecute = false, WorkingDirectory = layout.Root, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string arg in new[] { "--apply-launcher-update", layout.Transaction, nonce }) start.ArgumentList.Add(arg);
            using var helper = Process.Start(start) ?? throw new IOException("更新助手未能启动。");
            _ = helper.SafeHandle;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(deadline.Token);
            Require(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) && pid == helper.Id,
                "更新握手进程身份不符。");
            using var reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 1024, true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
            Require(await reader.ReadLineAsync(deadline.Token) == "READY:" + nonce, "更新助手未通过核验。");
            await writer.WriteLineAsync(("ACK:" + nonce).AsMemory(), deadline.Token);
            Require(await reader.ReadLineAsync(deadline.Token) == "ARMED:" + nonce, "更新交接未就绪。");
            return new(layout.Transaction, helper.Id, layout.Part("receipt.json"));
        }
        catch { CancelStagedCandidate(candidatePath); throw; }
    }

    // Call at the very beginning of App startup, before constructing any UI.
    // true means this process was a helper and must exit with Environment.ExitCode.
    internal static async Task<bool> TryRunHelperAsync(string[] args)
    {
        if (args.Length == 0 || args[0] != "--apply-launcher-update") return false;
        Layout? layout = null;
        Request? request = null;
        bool replaced = false;
        string? temporary = null;
        try
        {
            Require(args.Length == 3 && ValidId(args[1]) && ValidHash(args[2]), "更新助手参数无效。");
            layout = CandidateLayout(CurrentExecutable());
            Require(layout.Transaction == args[1], "更新助手目录身份不符。");
            ValidateOwner(layout);
            request = ReadJson<Request>(layout.Part("handoff.json"));
            Require(request.Schema == 1 && request.Owner == Owner && request.Transaction == layout.Transaction
                && request.Nonce == args[2] && ValidHash(request.OldSha256) && ValidHash(request.NewSha256)
                && request.ExitTimeoutMs is >= 1000 and <= 120000 && ValidTargetName(request.TargetName), "更新交接记录无效。");
            string target = layout.Target(request.TargetName);
            RejectLinks(target);
            using var parent = Process.GetProcessById(request.ParentId);
            // Open and retain the OS handle before trusting PID/start time/path.
            // A recycled PID can never satisfy the retained process identity.
            _ = parent.SafeHandle;
            Require(!parent.HasExited && parent.StartTime.ToUniversalTime().Ticks == request.ParentStartTicks
                && Same(parent.MainModule?.FileName ?? "", target), "原登录器 PID、启动时间或路径不符。");
            using var candidate = new FileStream(layout.Candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var original = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Require(Hash(candidate) == request.NewSha256.ToUpperInvariant() && Hash(original) == request.OldSha256.ToUpperInvariant(),
                "更新前完整 SHA256 核验失败。");
            Require(!File.Exists(layout.Part("rollback.exe")), "更新回滚文件已经存在。");
            using (var pipe = new NamedPipeClientStream(".", PipeName(layout.Transaction, request.Nonce), PipeDirection.InOut,
                       PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await pipe.ConnectAsync(deadline.Token);
                Require(GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) && server == request.ParentId,
                    "更新握手来源不是原登录器。");
                using var reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 1024, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                await writer.WriteLineAsync(("READY:" + request.Nonce).AsMemory(), deadline.Token);
                Require(await reader.ReadLineAsync(deadline.Token) == "ACK:" + request.Nonce && !parent.HasExited,
                    "原登录器未确认更新交接。");
                await writer.WriteLineAsync(("ARMED:" + request.Nonce).AsMemory(), deadline.Token);
            }
            try { await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(request.ExitTimeoutMs)); }
            catch (TimeoutException)
            {
                SaveReceipt(layout, request, "TimedOut", "原登录器尚未退出，更新已放弃，原文件保持不变。");
                Environment.ExitCode = 2;
                return true;
            }
            RejectLinks(target);
            RejectLinks(layout.Candidate);
            Require(Hash(candidate) == request.NewSha256.ToUpperInvariant() && Hash(original) == request.OldSha256.ToUpperInvariant()
                && Hash(target) == request.OldSha256.ToUpperInvariant(), "退出后文件发生变化，更新已取消。");
            temporary = layout.Target("." + request.TargetName + "." + layout.Transaction + ".update");
            RejectLinks(temporary);
            using (var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       128 * 1024, FileOptions.WriteThrough))
            {
                candidate.Position = 0;
                await candidate.CopyToAsync(copy);
                copy.Flush(true);
            }
            Require(Hash(temporary) == request.NewSha256.ToUpperInvariant(), "安装临时文件完整校验失败。");
            SaveReceipt(layout, request, "Installing", "原登录器已退出，正在替换本次核验的文件。");
            RejectLinks(layout.Part("rollback.exe"));
            File.Replace(temporary, target, layout.Part("rollback.exe"));
            replaced = true;
            SaveReceipt(layout, request, "Installed", "登录器已更新，保留本次回滚文件。");
            var restart = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = layout.Root };
            restart.ArgumentList.Add("--launcher-update-complete");
            restart.ArgumentList.Add(layout.Transaction);
            using var child = Process.Start(restart) ?? throw new IOException("新版登录器未能启动。");
            Environment.ExitCode = 0;
        }
        catch (Exception error)
        {
            string message = "登录器更新失败：" + error.Message;
            if (replaced && layout is not null && request is not null)
            {
                try
                {
                    string target = layout.Target(request.TargetName);
                    RejectLinks(target); RejectLinks(layout.Part("rollback.exe"));
                    Require(Hash(target) == request.NewSha256.ToUpperInvariant()
                        && Hash(layout.Part("rollback.exe")) == request.OldSha256.ToUpperInvariant(), "回滚来源发生变化。");
                    File.Replace(layout.Part("rollback.exe"), target, layout.Part("failed.exe"));
                    message += " 已还原原登录器，可重新打开。";
                }
                catch (Exception rollback) { message += " 请保留本次回滚文件并手动恢复：" + rollback.Message; }
            }
            if (layout is not null && request is not null)
                try { SaveReceipt(layout, request, "Failed", message); }
                catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { }
            Environment.ExitCode = 2;
        }
        finally
        {
            if (temporary is not null)
                try { RejectLinks(temporary); if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { }
        }
        return true;
    }

    internal static bool TryReadCompletion(string[] args, out string message)
    {
        message = "";
        if (args.Length == 0 || args[0] != "--launcher-update-complete") return false;
        Require(args.Length == 2 && ValidId(args[1]), "登录器更新完成参数无效。");
        string target = CurrentExecutable();
        var layout = CandidateLayout(Path.Combine(Path.GetDirectoryName(target)!, StagingName, args[1], "candidate.exe"));
        ValidateOwner(layout);
        var receipt = ReadJson<Receipt>(layout.Part("receipt.json"));
        Require(receipt.Schema == 1 && receipt.Owner == Owner && receipt.Transaction == args[1]
            && receipt.TargetName == Path.GetFileName(target) && receipt.Status == "Installed"
            && ValidHash(receipt.NewSha256) && Hash(target) == receipt.NewSha256.ToUpperInvariant(), "登录器更新结果与当前文件不符。");
        message = receipt.Message;
        return true;
    }

    internal static bool CancelStagedCandidate(string candidatePath)
    {
        try
        {
            var layout = CandidateLayout(candidatePath);
            Require(Same(layout.Root, Path.GetDirectoryName(CurrentExecutable())!), "候选目录不属于当前登录器。");
            ValidateOwner(layout);
            string[] allowed = ["candidate.exe", "owner.json", "handoff.json"];
            var entries = Directory.GetFileSystemEntries(layout.Stage);
            Require(entries.All(p => allowed.Contains(Path.GetFileName(p), StringComparer.Ordinal)), "保留已交接或含未知文件的更新目录。");
            foreach (string path in entries) RejectLinks(path);
            // Delete the candidate first. A running helper's image is locked;
            // if so, preserve its request/marker for its own terminal receipt.
            if (File.Exists(layout.Candidate)) File.Delete(layout.Candidate);
            foreach (string name in new[] { "handoff.json", "owner.json" })
                if (File.Exists(layout.Part(name))) File.Delete(layout.Part(name));
            Directory.Delete(layout.Stage);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
        catch (JsonException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    private static string CurrentExecutable()
    {
        Require(OperatingSystem.IsWindows(), "登录器自身更新仅支持 Windows。");
        string path = Path.GetFullPath(Environment.ProcessPath ?? throw new IOException("无法识别当前登录器。"));
        Require(!Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase), "需要独立登录器 EXE 才能更新。");
        RejectLinks(path);
        return path;
    }
    private static Layout CandidateLayout(string candidate)
    {
        string full = Path.GetFullPath(candidate);
        string stage = Path.GetDirectoryName(full) ?? "";
        string staging = Path.GetDirectoryName(stage) ?? "";
        string root = Path.GetDirectoryName(staging) ?? "";
        Require(Path.GetFileName(full) == "candidate.exe" && Path.GetFileName(staging) == StagingName
            && ValidId(Path.GetFileName(stage)) && root.Length > 0, "登录器更新路径结构无效。");
        RejectLinks(full);
        return new(root, stage, Path.GetFileName(stage), full);
    }
    private static void Own(Layout layout)
    {
        Require(Directory.Exists(layout.Stage), "更新目录不存在。");
        if (!File.Exists(layout.Part("owner.json"))) WriteJson(layout.Part("owner.json"), new Marker(1, Owner, layout.Transaction));
        ValidateOwner(layout);
    }
    private static void ValidateOwner(Layout layout)
    {
        var marker = ReadJson<Marker>(layout.Part("owner.json"));
        Require(marker.Schema == 1 && marker.Owner == Owner && marker.Transaction == layout.Transaction, "更新目录归属无效。");
    }
    private static bool ValidId(string value) => Guid.TryParseExact(value, "N", out var id) && id.ToString("N") == value;
    private static bool ValidHash(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool ValidTargetName(string value) => !string.IsNullOrWhiteSpace(value) && value.Length < 240
        && Path.GetFileName(value) == value && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    private static string PipeName(string id, string nonce) => "DNF100.LauncherUpdate." + id + "." + nonce;
    private static string Hash(string path) { RejectLinks(path); using var stream = File.OpenRead(path); return Hash(stream); }
    private static string Hash(Stream stream) { stream.Position = 0; return Convert.ToHexString(SHA256.HashData(stream)); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    private static void RejectLinks(string path)
    {
        string full = Path.GetFullPath(path);
        Require(!full.StartsWith(@"\\", StringComparison.Ordinal) && Path.IsPathFullyQualified(full), "更新路径必须是本地绝对路径。");
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part))
        {
            try
            {
                Require((File.GetAttributes(part) & FileAttributes.ReparsePoint) == 0, "更新路径不能包含链接或重解析点。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    private static T ReadJson<T>(string path)
    {
        RejectLinks(path);
        using var stream = File.OpenRead(path);
        Require(stream.Length <= 8192, "更新记录过大。");
        return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("更新记录为空。");
    }
    private static void WriteJson<T>(string path, T value)
    {
        RejectLinks(path); RejectLinks(path + ".new");
        using (var stream = new FileStream(path + ".new", FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(stream, value); stream.Flush(true); }
        File.Move(path + ".new", path, true);
    }
    private static void SaveReceipt(Layout layout, Request request, string status, string message) =>
        WriteJson(layout.Part("receipt.json"), new Receipt(1, Owner, layout.Transaction, request.TargetName,
            request.NewSha256, status, message.Length <= 1500 ? message : message[..1500], Environment.ProcessId));

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}

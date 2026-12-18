using System.Security.Cryptography;

internal static class SourcePairSelfTests
{
    internal static void Run(Action<bool, string> check, Action<Action, string> refuses)
    {
        string injected = LauncherBuildPin.SHA256;
        check(injected.Length == 64 && injected.All(Uri.IsHexDigit), "源码配对编译属性必须是完整 SHA256");
        check(Program.LauncherHash == injected.ToUpperInvariant(), "运行时严格使用本次编译注入的代理 SHA256");
        refuses(() => Program.Absolute("launcher.exe"), "源码配对检查拒绝相对代理路径");

        string file = Path.Combine(Path.GetTempPath(), "DNF100ResourceLauncher-PinSelfTest-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            byte[] bytes = [0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04];
            File.WriteAllBytes(file, bytes);
            string actual = Convert.ToHexString(SHA256.HashData(bytes));
            bool rejected = false;
            try { using var pin = Program.OpenPinnedLauncher(file); }
            catch (InvalidDataException error)
            {
                rejected = error.Message.Contains("期望=" + Program.LauncherHash, StringComparison.Ordinal) &&
                    error.Message.Contains("实际=" + actual, StringComparison.Ordinal);
            }
            check(rejected, "真实伪代理文件按编译注入 SHA 拒绝且错误包含实际文件摘要");
            // A rejected pin must release its handle, allowing replacement.
            bytes[^1] ^= 0x01;
            File.WriteAllBytes(file, bytes);
            refuses(() => { using var pin = Program.OpenPinnedLauncher(file); }, "代理字节替换后仍不能绕过固定编译配对");
            using var exclusive = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            check(exclusive.Length == bytes.Length, "源码配对失败路径释放只读持有句柄");
        }
        finally { File.Delete(file); }
    }
}

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
    private sealed class PinnedDll : IDisposable
    {
        public string Path { get; }
        public FileStream File { get; }

        public PinnedDll(string path)
        {
            if (!System.IO.Path.IsPathFullyQualified(path)) throw new LoaderException(2, "Pinned DLL requires an absolute path.");
            Path = System.IO.Path.GetFullPath(path);
            // Keep this handle from before PE parsing until loading (and optional log following) finishes.
            // Denying write/delete sharing prevents replacement while Windows loads the same absolute path.
            File = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try { VerifyPath(); }
            catch { File.Dispose(); throw; }
        }

        public void Verify(string expectedHash)
        {
            VerifyPath();
            File.Position = 0;
            string pinnedHash = Convert.ToHexString(SHA256.HashData(File));
            if (pinnedHash != expectedHash || Hash(Path) != expectedHash)
                throw new LoaderException(22, "原位 DLL 的固定文件句柄或绝对路径 hash 与已验证文件不一致。");
            VerifyPath();
        }

        private void VerifyPath()
        {
            var buffer = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandleW(File.SafeFileHandle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) Native.Fail("GetFinalPathNameByHandleW (pinned DLL)");
            string actual = buffer.ToString();
            if (actual.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) actual = @"\\" + actual[8..];
            else if (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) actual = actual[4..];
            if (!SamePath(actual, Path))
                throw new LoaderException(22, $"原位 DLL 文件句柄的实际路径不匹配：{actual}；预期：{Path}");
        }

        public void Dispose() => File.Dispose();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
    }
}

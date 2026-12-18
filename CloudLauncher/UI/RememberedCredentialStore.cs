using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DNF100.CloudLauncher;

internal sealed class RememberedCredentialStore
{
    private const int MaximumBytes = 65536;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DNF100.CloudLauncher.RememberPassword.v1");
    private readonly string file;

    internal RememberedCredentialStore(string? path = null) => file = Path.GetFullPath(path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HF100CloudLauncher", "remembered-credential.bin"));

    internal string? TryRead(string serverUrl, string account)
    {
        if (string.IsNullOrWhiteSpace(account) || account.Trim().Length > 64) return null;
        byte[]? plain = null;
        try
        {
            string origin = Origin(serverUrl);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is <= 0 or > MaximumBytes) return null;
            byte[] encrypted = new byte[(int)input.Length];
            input.ReadExactly(encrypted);
            if (input.ReadByte() != -1) return null;
            plain = Protect(encrypted, decrypt: true);
            var value = JsonSerializer.Deserialize<Credential>(plain);
            return value is {Schema: 1} && value.Origin == origin && value.Account == account.Trim()
                && value.Password is {Length: > 0 and <= 256} ? value.Password : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or CryptographicException or JsonException) { return null; }
        finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
    }

    // Call only after the gateway has authenticated this exact login attempt.
    internal void SaveAuthenticated(string serverUrl, string account, string password)
    {
        string origin = Origin(serverUrl);
        account = account.Trim();
        if (account.Length is < 1 or > 64 || password.Length is < 1 or > 256)
            throw new ArgumentException("保存密码需要有效账号和密码。");
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new Credential(1, origin, account, password));
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] encrypted = Protect(plain, decrypt: false);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(encrypted); output.Flush(flushToDisk: true); }
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal void Clear()
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { /* No store exists yet. */ }
    }

    private static string Origin(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("记住密码需要有效的 HTTPS 网关地址。");
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    private sealed record Credential(int Schema, string Origin, string Account, string Password)
    { public override string ToString() => "RememberedCredential (redacted)"; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public nint Data; }

    private static byte[] Protect(byte[] input, bool decrypt)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Remembered passwords require Windows DPAPI.");
        Blob source = Allocate(input), entropy = Allocate(Entropy), output = default;
        try
        {
            // CRYPTPROTECT_UI_FORBIDDEN only. LOCAL_MACHINE is never requested:
            // DPAPI binds the encrypted value to the current Windows user.
            bool success = decrypt
                ? CryptUnprotectData(ref source, 0, ref entropy, 0, 0, 1, out output)
                : CryptProtectData(ref source, "DNF100 remembered credential", ref entropy, 0, 0, 1, out output);
            if (!success || output.Size is <= 0 or > MaximumBytes)
                throw new CryptographicException("Windows 无法处理本机保存的密码。");
            byte[] result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            ClearNative(source, local: false); ClearNative(entropy, local: false); ClearNative(output, local: true);
        }
    }

    private static Blob Allocate(byte[] bytes)
    {
        var result = new Blob {Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length)};
        Marshal.Copy(bytes, 0, result.Data, bytes.Length);
        return result;
    }

    private static void ClearNative(Blob blob, bool local)
    {
        if (blob.Data == 0) return;
        if (blob.Size > 0) Marshal.Copy(new byte[blob.Size], 0, blob.Data, blob.Size);
        if (local) _ = LocalFree(blob.Data); else Marshal.FreeHGlobal(blob.Data);
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string description, ref Blob entropy,
        nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy,
        nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}

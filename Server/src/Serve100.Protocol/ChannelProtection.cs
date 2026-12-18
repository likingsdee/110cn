using System.Security.Cryptography;
using System.Text;

namespace Serve100.Protocol;

public static class ChannelProtection
{
    private static byte[] Key(string key)
    {
        if (key.Length > 16 || key.Any(c => c > 127 || c == '\0')) throw new ProtocolException("Invalid channel ASCII key");
        var bytes = new byte[16]; Encoding.ASCII.GetBytes(key).CopyTo(bytes,0); return bytes;
    }
    public static byte[] Unprotect(ReadOnlySpan<byte> body, string key)
    {
        byte[] encrypted = Compression.Expand(body);
        if (encrypted.Length == 0 || encrypted.Length % 16 != 0) throw new ProtocolException("Invalid AES block boundary");
        using var aes = Aes.Create(); aes.Key = Key(key);
        return aes.DecryptEcb(encrypted, PaddingMode.None); // Padding remains until the caller's confirmed format consumes it.
    }
    public static byte[] Protect(ReadOnlySpan<byte> body, string key)
    {
        if (body.Length > WireRules.MaximumFrameBytes - 16) throw new ProtocolException("Channel plaintext too large");
        byte[] padded = new byte[(body.Length + 15) / 16 * 16]; body.CopyTo(padded);
        using var aes = Aes.Create(); aes.Key = Key(key);
        return Compression.Compress(aes.EncryptEcb(padded, PaddingMode.None));
    }
}

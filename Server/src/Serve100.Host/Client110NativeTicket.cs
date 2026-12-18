using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Host;

/// <summary>
/// 110CN 原生直连 16 字节自包含票据编解码与 HMAC-SHA256 验签器（v2）。
/// 布局（16 字节，适配 TCLS_SHAREDMEMEMORY slot 4*4 与 Game C1 dnfchina:&lt;32HEX&gt;:0:，不依赖 C1[0..3]）：
///   [0..3]  uint32 小端序真实账号 UIN
///   [4..7]  uint32 小端序过期时间（Unix 秒）
///   [8..15] HMAC-SHA256(key, "110cn-native-c1-v2|{uin}|{expiresUnix}") 前 8 字节（64 bit）
/// </summary>
public static class Client110NativeTicket
{
    public const int TokenLength = 16;
    private const int UinOffset = 0;
    private const int ExpiresOffset = 4;
    private const int TagOffset = 8;
    private const int TagLength = 8;
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
    private const string Prefix = "dnfchina:";
    private const string Suffix = ":0:";

    public static byte[] Create(byte[] key, uint uin, DateTimeOffset now, DateTimeOffset expires)
    {
        if (key is null || key.Length != 32)
            throw new ArgumentException("110CN native ticket requires a 32-byte key.", nameof(key));
        if (uin == 0)
            throw new ArgumentOutOfRangeException(nameof(uin), "Account UIN must be non-zero.");
        if (expires <= now || expires - now > MaximumLifetime)
            throw new ArgumentOutOfRangeException(nameof(expires), "Ticket expiry must be within (now, now + 12h].");

        long unix = expires.ToUnixTimeSeconds();
        if (unix is <= 0 or > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(expires), "Ticket expiry exceeds uint32 Unix timestamp range.");

        uint expiresUnix = (uint)unix;
        byte[] token = new byte[TokenLength];
        BinaryPrimitives.WriteUInt32LittleEndian(token.AsSpan(UinOffset, 4), uin);
        BinaryPrimitives.WriteUInt32LittleEndian(token.AsSpan(ExpiresOffset, 4), expiresUnix);
        ComputeTag(key, uin, expiresUnix).CopyTo(token.AsSpan(TagOffset, TagLength));
        return token;
    }

    public static string Verify(byte[] key, uint c1HeaderUin, ReadOnlySpan<byte> token, DateTimeOffset now)
    {
        if (key is null || key.Length != 32)
            throw new InvalidOperationException("110CN native ticket key is invalid.");
        if (token.Length != TokenLength)
            throw new InvalidDataException("110CN native login token length mismatch.");

        uint tokenUin = BinaryPrimitives.ReadUInt32LittleEndian(token.Slice(UinOffset, 4));
        if (tokenUin == 0)
            throw new InvalidDataException($"110CN native login token UIN is zero (c1HeaderUin={c1HeaderUin}).");

        uint expiresUnix = BinaryPrimitives.ReadUInt32LittleEndian(token.Slice(ExpiresOffset, 4));
        DateTimeOffset expires = DateTimeOffset.FromUnixTimeSeconds(expiresUnix);
        if (expires <= now)
            throw new InvalidDataException($"110CN native login ticket has expired (c1HeaderUin={c1HeaderUin}, tokenUin={tokenUin}, expires={expiresUnix}).");
        if (expires - now > MaximumLifetime + ClockSkew)
            throw new InvalidDataException($"110CN native login ticket expiry exceeds allowed lifetime (c1HeaderUin={c1HeaderUin}, tokenUin={tokenUin}, expires={expiresUnix}).");

        byte[] expectedTag = ComputeTag(key, tokenUin, expiresUnix);
        if (!CryptographicOperations.FixedTimeEquals(expectedTag, token.Slice(TagOffset, TagLength)))
            throw new InvalidDataException($"110CN native login ticket signature is invalid (c1HeaderUin={c1HeaderUin}, tokenUin={tokenUin}, expires={expiresUnix}).");

        string account = "cloud:" + tokenUin.ToString(CultureInfo.InvariantCulture);
        if (!CloudTunnelTicket.ValidAccount(account))
            throw new InvalidDataException("110CN native login account identity is invalid.");
        return account;
    }

    /// <summary>
    /// 从 110CN Game C1 明文体中提取 UIN 与 16 字节原生票据。
    /// C1 明文头部实证布局：
    ///   [0..3]   uint32 uin
    ///   [4..5]   uint16 client marker (e.g. 0xFF31)
    ///   [6..9]   uint32 asciiLength (44 for 16B token)
    ///   [10..]   ASCII "dnfchina:&lt;32HEX&gt;:0:"
    /// </summary>
    public static (uint Uin, byte[] Token) ParseC1Credentials(ReadOnlySpan<byte> c1PlainBody)
    {
        if (c1PlainBody.Length < 10)
            throw new InvalidDataException($"110CN C1 body is too short (len={c1PlainBody.Length}).");

        uint uin = BinaryPrimitives.ReadUInt32LittleEndian(c1PlainBody.Slice(0, 4));
        int strLen = BinaryPrimitives.ReadInt32LittleEndian(c1PlainBody.Slice(6, 4));
        string raw;
        if (strLen is >= 12 and <= 256 && 10 + strLen <= c1PlainBody.Length)
        {
            raw = Encoding.ASCII.GetString(c1PlainBody.Slice(10, strLen)).TrimEnd('\0');
        }
        else if (TryExtractFallbackEnvelope(c1PlainBody, out string fallbackRaw))
        {
            raw = fallbackRaw;
        }
        else
        {
            string headHex = Convert.ToHexString(c1PlainBody[..Math.Min(16, c1PlainBody.Length)]);
            throw new InvalidDataException(
                $"110CN C1 credential string length is out of bounds (len={c1PlainBody.Length}, uin={uin}, strLen={strLen}, head={headHex}).");
        }

        if (!raw.StartsWith(Prefix, StringComparison.Ordinal) || !raw.EndsWith(Suffix, StringComparison.Ordinal))
            throw new InvalidDataException("110CN C1 credential envelope does not match dnfchina:<HEX>:0:.");

        string hex = raw.Substring(Prefix.Length, raw.Length - Prefix.Length - Suffix.Length);
        if (hex.Length != TokenLength * 2)
            throw new InvalidDataException("110CN C1 token hex length must be 32 characters.");

        byte[] token;
        try
        {
            token = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            throw new InvalidDataException("110CN C1 token is not valid hexadecimal.");
        }

        return (uin, token);
    }

    private static bool TryExtractFallbackEnvelope(ReadOnlySpan<byte> body, out string envelope)
    {
        ReadOnlySpan<byte> prefixBytes = "dnfchina:"u8;
        ReadOnlySpan<byte> suffixBytes = ":0:"u8;
        int expectedLength = prefixBytes.Length + TokenLength * 2 + suffixBytes.Length;
        int idx = body.IndexOf(prefixBytes);
        if (idx >= 0 && idx + expectedLength <= body.Length)
        {
            var candidate = body.Slice(idx, expectedLength);
            if (candidate.EndsWith(suffixBytes))
            {
                envelope = Encoding.ASCII.GetString(candidate);
                return true;
            }
        }

        envelope = string.Empty;
        return false;
    }

    private static byte[] ComputeTag(byte[] key, uint uin, uint expiresUnix)
    {
        byte[] payload = Encoding.ASCII.GetBytes($"110cn-native-c1-v2|{uin}|{expiresUnix}");
        byte[] mac = HMACSHA256.HashData(key, payload);
        return mac.AsSpan(0, TagLength).ToArray();
    }
}

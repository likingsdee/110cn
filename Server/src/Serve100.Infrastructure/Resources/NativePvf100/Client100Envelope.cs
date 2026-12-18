#nullable disable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources.NativePvf100.NativePvf100;

// The 97,925,648-byte x64 client decrypts the first 10 KiB of each 10 MiB region.
// Its companion sk.dat contains RSA-wrapped AES keys. The keys and format belong
// to the local client resource pack; no client process or patch is required.
internal sealed class Client100Envelope
{
    internal const int RegionSize = 0xA00000;
    internal const int PrefixSize = 0x2800;
    internal byte[] Sidecar { get; }
    private readonly byte[] _keys;

    internal Client100Envelope(byte[] sidecar, string profilePath)
    {
        Sidecar = (byte[])sidecar.Clone();
        if (string.IsNullOrWhiteSpace(profilePath))
            throw new InvalidDataException("封装PVF需要显式外部 Resources:ClientProfile；仓库不提供真实资源解码配置。");
        using var resource = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (resource.Length is <= 0 or > 65536) throw new InvalidDataException("外部资源解码配置长度无效。");
        using var profile = JsonDocument.Parse(resource);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(profile.RootElement.GetProperty("rsaPem").GetString());
        int block = rsa.KeySize / 8;
        if (sidecar.Length == 0 || sidecar.Length % block != 0)
            throw new InvalidDataException("sk.dat 的长度无效，请使用这个 PVF 配套的文件。");
        using var plain = new MemoryStream();
        for (int i = 0; i < sidecar.Length; i += block)
            plain.Write(rsa.Decrypt(sidecar.AsSpan(i, block).ToArray(), RSAEncryptionPadding.Pkcs1));
        _keys = plain.ToArray();
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(profile.RootElement.GetProperty("masterKey").GetString());
        int length = _keys.Length / 256 * 256;
        if (length > 0)
            aes.DecryptCbc(_keys.AsSpan(0, length), new byte[16], PaddingMode.None).CopyTo(_keys, 0);
        if (_keys.Length == 0 || _keys.Length % 32 != 0)
            throw new InvalidDataException("sk.dat 中的资源密钥表无效。");
    }

    internal void Decode(byte[] data)
    {
        CheckLength(data.Length);
        for (int i = 0; i < _keys.Length / 32; i++)
        {
            int offset = checked(i * RegionSize);
            using var aes = CreateAes(i);
            aes.DecryptCbc(data.AsSpan(offset, PrefixSize), new byte[16], PaddingMode.None).CopyTo(data, offset);
        }
    }

    internal void EncodeFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        CheckLength(stream.Length);
        byte[] prefix = new byte[PrefixSize];
        for (int i = 0; i < _keys.Length / 32; i++)
        {
            long offset = (long)i * RegionSize;
            stream.Position = offset;
            stream.ReadExactly(prefix);
            using var aes = CreateAes(i);
            byte[] encrypted = aes.EncryptCbc(prefix, new byte[16], PaddingMode.None);
            stream.Position = offset;
            stream.Write(encrypted);
        }
        stream.Flush(true);
    }

    private Aes CreateAes(int i)
    {
        var aes = Aes.Create();
        aes.Key = _keys.AsSpan(i * 32, 32).ToArray();
        return aes;
    }

    private void CheckLength(long length)
    {
        // The client iterates the entire key table, even for short last regions.
        long lastStart = (long)(_keys.Length / 32 - 1) * RegionSize;
        if (length < lastStart + PrefixSize || length > lastStart + RegionSize)
            throw new InvalidDataException("修改后的大小跨越 sk.dat 的分段范围。请拆分本次大幅增减内容；当前工具保留原配套 sk.dat。");
    }
}

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Parsed NKPI archive header and section layout read through <see cref="SegmentedSkEnvelope"/>.
/// Field offsets match <see cref="PvfArchive"/> exactly.
/// </summary>
public readonly record struct NkpiArchiveHeader(
    string HeaderKey,
    uint Magic,
    int FileCount,
    int GroupCount,
    int HashSize,
    int NameSize,
    int BodySize,
    long FileTableOffset,
    long HashOffset,
    long NameOffset,
    long GroupOffset,
    long BodyOffset,
    long StringAOffset,
    int StringASize,
    long StringWOffset,
    int StringWSize)
{
    /// <summary>True for client100/client110 archives whose header uses the "iNfO" key.</summary>
    public bool IsClient100Family => string.Equals(HeaderKey, "iNfO", StringComparison.Ordinal);
}

/// <summary>
/// Zero-full-copy random-access reader for segmented sk.dat-encrypted PVF containers
/// (100-cap and 110CN <c>client100_sk_nkpi</c> format).
/// Only the first <see cref="EncryptedPrefixSize"/> bytes (default 10 KiB) of each
/// <see cref="SegmentSize"/> (default 10 MiB) segment are decrypted and retained in memory;
/// all remaining plaintext bytes are served directly via <see cref="RandomAccess"/>.
/// </summary>
public sealed class SegmentedSkEnvelope : IDisposable
{
    public const int DefaultSegmentSize = 0xA00000;
    public const int DefaultEncryptedPrefixSize = 0x2800;
    public const int AesKeySizeBytes = 32;
    public const int AesBlockSizeBytes = 16;
    public const uint NkpiMagicSignature = 0x69706B6Eu;
    public const int NkpiHeaderSize = 0x30;

    private const int NkpiFileItemSize = 0x18;
    private const int NkpiGroupItemSize = 8;
    private const uint ProtectedHeaderMagic = 0x269EC3u;
    private const uint Client100StringAXor = 0xE7ADF7EAu;
    private const uint Client100StringWXor = 0xB8DEA7ACu;
    private const uint LegacyStringAXor = 0xAA74472Eu;
    private const uint LegacyStringWXor = 0x9A82F037u;

    private readonly SafeFileHandle _handle;
    private readonly byte[] _decryptedPrefixes;
    private readonly long _length;
    private readonly int _segmentCount;
    private readonly int _segmentSize;
    private readonly int _encryptedPrefixSize;
    private int _disposed;

    public SegmentedSkEnvelope(
        string pvfPath,
        IReadOnlyList<byte[]> segmentKeys,
        int segmentSize = DefaultSegmentSize,
        int encryptedPrefixSize = DefaultEncryptedPrefixSize,
        FileShare fileShare = FileShare.Read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pvfPath);
        ArgumentNullException.ThrowIfNull(segmentKeys);

        if (segmentKeys.Count == 0)
            throw new ArgumentException("Segment key list cannot be empty.", nameof(segmentKeys));
        if (segmentSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(segmentSize), "Segment size must be positive.");
        if (encryptedPrefixSize <= 0 || encryptedPrefixSize > segmentSize)
            throw new ArgumentOutOfRangeException(nameof(encryptedPrefixSize), "Encrypted prefix size must be positive and not exceed segment size.");
        if (encryptedPrefixSize % AesBlockSizeBytes != 0)
            throw new ArgumentOutOfRangeException(nameof(encryptedPrefixSize), $"Encrypted prefix size must be a multiple of {AesBlockSizeBytes} bytes.");

        int segmentCount = segmentKeys.Count;
        for (int i = 0; i < segmentCount; i++)
        {
            byte[]? key = segmentKeys[i];
            if (key is null || key.Length != AesKeySizeBytes)
                throw new ArgumentException($"Segment key at index {i} must be exactly {AesKeySizeBytes} bytes (AES-256).", nameof(segmentKeys));
        }

        int totalPrefixBytes = checked(segmentCount * encryptedPrefixSize);
        SafeFileHandle handle = File.OpenHandle(pvfPath, FileMode.Open, FileAccess.Read, fileShare, FileOptions.RandomAccess);
        try
        {
            long fileLength = RandomAccess.GetLength(handle);
            long lastSegmentStart = checked((long)(segmentCount - 1) * segmentSize);
            long minLength = checked(lastSegmentStart + encryptedPrefixSize);
            long maxLength = checked(lastSegmentStart + segmentSize);
            if (fileLength < minLength || fileLength > maxLength)
            {
                throw new InvalidDataException(
                    $"Segmented PVF length {fileLength} is outside the valid range [{minLength}, {maxLength}] for {segmentCount} segment(s).");
            }

            byte[] decryptedPrefixes = new byte[totalPrefixBytes];
            byte[] cipherBuffer = new byte[encryptedPrefixSize];
            ReadOnlySpan<byte> zeroIv = stackalloc byte[AesBlockSizeBytes];

            using (var aes = Aes.Create())
            {
                for (int i = 0; i < segmentCount; i++)
                {
                    long segmentOffset = (long)i * segmentSize;
                    ReadHandleExactly(handle, cipherBuffer, segmentOffset);
                    aes.Key = segmentKeys[i];
                    Span<byte> target = decryptedPrefixes.AsSpan(i * encryptedPrefixSize, encryptedPrefixSize);
                    int written = aes.DecryptCbc(cipherBuffer, zeroIv, target, PaddingMode.None);
                    if (written != encryptedPrefixSize)
                        throw new InvalidDataException($"Segment {i} decrypted prefix length mismatch: expected {encryptedPrefixSize}, got {written}.");
                }
            }

            SourcePath = pvfPath;
            _handle = handle;
            _decryptedPrefixes = decryptedPrefixes;
            _length = fileLength;
            _segmentCount = segmentCount;
            _segmentSize = segmentSize;
            _encryptedPrefixSize = encryptedPrefixSize;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public string SourcePath { get; }
    public long Length => _length;
    public int SegmentCount => _segmentCount;
    public int SegmentSize => _segmentSize;
    public int EncryptedPrefixSize => _encryptedPrefixSize;
    public int CachedEncryptedPrefixBytes => _decryptedPrefixes.Length;

    /// <summary>
    /// Reads exactly <paramref name="destination"/>.Length decrypted bytes starting at <paramref name="offset"/>,
    /// seamlessly spanning encrypted prefix caches and unencrypted on-disk plaintext regions across segments.
    /// </summary>
    public void ReadExactly(long offset, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Read offset cannot be negative.");
        if (offset > _length || destination.Length > _length - offset)
            throw new ArgumentOutOfRangeException(nameof(destination),
                $"Requested range [{offset}, {offset} + {destination.Length}) exceeds envelope length {_length}.");

        if (destination.IsEmpty)
            return;

        long currentOffset = offset;
        int written = 0;
        while (written < destination.Length)
        {
            int segmentIndex = checked((int)(currentOffset / _segmentSize));
            int inSegmentOffset = (int)(currentOffset % _segmentSize);
            int remaining = destination.Length - written;

            if (inSegmentOffset < _encryptedPrefixSize)
            {
                int availableInPrefix = _encryptedPrefixSize - inSegmentOffset;
                int toCopy = Math.Min(remaining, availableInPrefix);
                int cacheStart = checked(segmentIndex * _encryptedPrefixSize + inSegmentOffset);
                _decryptedPrefixes.AsSpan(cacheStart, toCopy).CopyTo(destination.Slice(written, toCopy));
                written += toCopy;
                currentOffset += toCopy;
            }
            else
            {
                int availableInPlain = _segmentSize - inSegmentOffset;
                int toRead = Math.Min(remaining, availableInPlain);
                ReadHandleExactly(_handle, destination.Slice(written, toRead), currentOffset);
                written += toRead;
                currentOffset += toRead;
            }
        }
    }

    /// <summary>Allocates and reads <paramref name="count"/> decrypted bytes starting at <paramref name="offset"/>.</summary>
    public byte[] ReadBytes(long offset, int count)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Read offset cannot be negative.");
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Read count cannot be negative.");
        if (offset > _length || count > _length - offset)
            throw new ArgumentOutOfRangeException(nameof(count),
                $"Requested range [{offset}, {offset} + {count}) exceeds envelope length {_length}.");

        if (count == 0)
            return [];

        byte[] result = new byte[count];
        ReadExactly(offset, result);
        return result;
    }

    /// <summary>
    /// Attempts to decode the NKPI archive header and string-pool byte boundaries (<c>_strA</c>/<c>_strW</c>)
    /// using only constant-size reads against <paramref name="envelope"/>.
    /// </summary>
    public static bool TryReadNkpiHeader(SegmentedSkEnvelope envelope, out NkpiArchiveHeader header)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        header = default;

        if (envelope.Length < NkpiHeaderSize)
            return false;

        byte[] rawHeader = envelope.ReadBytes(0, NkpiHeaderSize);
        string headerKey = "iNfO";
        byte[]? decrypted = PvfArchive.DecryptProtectedCore(headerKey, rawHeader, ProtectedHeaderMagic);
        if (decrypted is null || decrypted.Length < NkpiHeaderSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(decrypted.AsSpan(0, 4)) != NkpiMagicSignature)
        {
            headerKey = "hEAd";
            decrypted = PvfArchive.DecryptProtectedCore(headerKey, rawHeader, ProtectedHeaderMagic);
            if (decrypted is null || decrypted.Length < NkpiHeaderSize ||
                BinaryPrimitives.ReadUInt32LittleEndian(decrypted.AsSpan(0, 4)) != NkpiMagicSignature)
            {
                return false;
            }
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(decrypted.AsSpan(0, 4));
        int fileCount = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(24, 4));
        int bodySize = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(32, 4));
        int groupCount = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(36, 4));
        int hashSize = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(40, 4));
        int nameSize = BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(44, 4));

        if (fileCount < 0 || groupCount < 0 || hashSize < 0 || nameSize < 0 || bodySize < 0)
            return false;

        long fileTableOffset = NkpiHeaderSize;
        long hashOffset;
        long nameOffset;
        long groupOffset;
        long bodyOffset;
        long bodyEnd;
        try
        {
            long fileTableBytes = checked((long)fileCount * NkpiFileItemSize);
            hashOffset = checked(fileTableOffset + fileTableBytes);
            nameOffset = checked(hashOffset + hashSize);
            groupOffset = checked(nameOffset + nameSize);
            bodyOffset = checked(groupOffset + (long)groupCount * NkpiGroupItemSize);
            bodyEnd = checked(bodyOffset + bodySize);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (bodyOffset > envelope.Length || bodyEnd > envelope.Length)
            return false;

        long stringAOffset = 0;
        int stringASize = 0;
        long stringWOffset = 0;
        int stringWSize = 0;

        if (nameSize >= 16)
        {
            bool isClient100 = string.Equals(headerKey, "iNfO", StringComparison.Ordinal);
            uint xorA = isClient100 ? Client100StringAXor : LegacyStringAXor;
            uint xorW = isClient100 ? Client100StringWXor : LegacyStringWXor;
            int rel = 8;
            Span<byte> poolHeader = stackalloc byte[8];

            if (rel + 8 <= nameSize)
            {
                envelope.ReadExactly(nameOffset + rel, poolHeader);
                int encSizeA = unchecked((int)(BinaryPrimitives.ReadUInt32LittleEndian(poolHeader) ^ xorA));
                rel += 8;
                if (encSizeA > 0 && encSizeA <= nameSize - rel)
                {
                    stringAOffset = nameOffset + rel;
                    stringASize = encSizeA;
                    rel += encSizeA;
                }
            }

            if (rel + 8 <= nameSize)
            {
                envelope.ReadExactly(nameOffset + rel, poolHeader);
                int encSizeW = unchecked((int)(BinaryPrimitives.ReadUInt32LittleEndian(poolHeader) ^ xorW));
                rel += 8;
                if (encSizeW > 0 && encSizeW <= nameSize - rel)
                {
                    stringWOffset = nameOffset + rel;
                    stringWSize = encSizeW;
                }
            }
        }

        header = new NkpiArchiveHeader(
            HeaderKey: headerKey,
            Magic: magic,
            FileCount: fileCount,
            GroupCount: groupCount,
            HashSize: hashSize,
            NameSize: nameSize,
            BodySize: bodySize,
            FileTableOffset: fileTableOffset,
            HashOffset: hashOffset,
            NameOffset: nameOffset,
            GroupOffset: groupOffset,
            BodyOffset: bodyOffset,
            StringAOffset: stringAOffset,
            StringASize: stringASize,
            StringWOffset: stringWOffset,
            StringWSize: stringWSize);
        return true;
    }

    /// <summary>
    /// Decodes an external <c>sk.dat</c> sidecar into per-segment 32-byte AES-256 keys using an explicit
    /// external <c>ClientProfile</c> JSON file (<c>rsaPem</c> + <c>masterKey</c>). No private keys are embedded.
    /// </summary>
    public static byte[][] DecodeSegmentKeys(ReadOnlySpan<byte> sidecarBytes, string clientProfilePath)
    {
        if (string.IsNullOrWhiteSpace(clientProfilePath))
            throw new InvalidDataException("Segmented PVF requires an explicit external Resources:ClientProfile path.");

        using var profileStream = new FileStream(clientProfilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (profileStream.Length is <= 0 or > 65536)
            throw new InvalidDataException("External resource client profile length is invalid.");

        using var profile = JsonDocument.Parse(profileStream);
        var rsaElement = profile.RootElement.GetProperty("rsaPem");
        if (rsaElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("External resource client profile 'rsaPem' must be a string.");

        string? rsaPem = rsaElement.GetString();
        if (string.IsNullOrWhiteSpace(rsaPem))
            throw new InvalidDataException("External resource client profile 'rsaPem' is empty.");

        var masterKeyElement = profile.RootElement.GetProperty("masterKey");
        if (masterKeyElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("External resource client profile 'masterKey' must be a string.");

        string? masterKeyHex = masterKeyElement.GetString();
        if (string.IsNullOrWhiteSpace(masterKeyHex))
            throw new InvalidDataException("External resource client profile 'masterKey' is empty.");

        using var rsa = RSA.Create();
        rsa.ImportFromPem(rsaPem);
        int rsaBlockBytes = rsa.KeySize / 8;
        if (sidecarBytes.IsEmpty || sidecarBytes.Length % rsaBlockBytes != 0)
            throw new InvalidDataException("Sidecar sk.dat length is not a positive multiple of the RSA block size.");

        using var plainKeysStream = new MemoryStream();
        for (int offset = 0; offset < sidecarBytes.Length; offset += rsaBlockBytes)
        {
            byte[] block = sidecarBytes.Slice(offset, rsaBlockBytes).ToArray();
            byte[] decryptedBlock = rsa.Decrypt(block, RSAEncryptionPadding.Pkcs1);
            plainKeysStream.Write(decryptedBlock, 0, decryptedBlock.Length);
        }

        byte[] rawKeys = plainKeysStream.ToArray();
        byte[] masterKey;
        try
        {
            masterKey = Convert.FromHexString(masterKeyHex);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("External resource client profile 'masterKey' is not valid hexadecimal.", ex);
        }

        if (masterKey.Length != AesKeySizeBytes)
            throw new InvalidDataException($"External resource client profile 'masterKey' must be {AesKeySizeBytes} bytes.");

        using (var aes = Aes.Create())
        {
            aes.Key = masterKey;
            int cbcLength = rawKeys.Length / 256 * 256;
            if (cbcLength > 0)
            {
                ReadOnlySpan<byte> zeroIv = stackalloc byte[AesBlockSizeBytes];
                aes.DecryptCbc(rawKeys.AsSpan(0, cbcLength), zeroIv, PaddingMode.None).CopyTo(rawKeys, 0);
            }
        }

        if (rawKeys.Length == 0 || rawKeys.Length % AesKeySizeBytes != 0)
            throw new InvalidDataException("Decoded sk.dat key table length is not a positive multiple of 32 bytes.");

        int keyCount = rawKeys.Length / AesKeySizeBytes;
        var keys = new byte[keyCount][];
        for (int i = 0; i < keyCount; i++)
        {
            keys[i] = rawKeys.AsSpan(i * AesKeySizeBytes, AesKeySizeBytes).ToArray();
        }
        return keys;
    }

    /// <summary>Opens a segmented PVF using its companion <c>sk.dat</c> sidecar and external profile JSON.</summary>
    public static SegmentedSkEnvelope OpenWithSidecar(
        string pvfPath,
        string sidecarPath,
        string clientProfilePath,
        int segmentSize = DefaultSegmentSize,
        int encryptedPrefixSize = DefaultEncryptedPrefixSize,
        FileShare fileShare = FileShare.Read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pvfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sidecarPath);

        byte[] sidecarBytes = File.ReadAllBytes(sidecarPath);
        byte[][] keys = DecodeSegmentKeys(sidecarBytes, clientProfilePath);
        return new SegmentedSkEnvelope(pvfPath, keys, segmentSize, encryptedPrefixSize, fileShare);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _handle.Dispose();
        }
    }

    private static void ReadHandleExactly(SafeFileHandle handle, Span<byte> destination, long fileOffset)
    {
        int totalRead = 0;
        while (totalRead < destination.Length)
        {
            int read = RandomAccess.Read(handle, destination.Slice(totalRead), fileOffset + totalRead);
            if (read <= 0)
                throw new EndOfStreamException($"Unexpected end of segmented PVF at offset {fileOffset + totalRead}.");
            totalRead += read;
        }
    }
}

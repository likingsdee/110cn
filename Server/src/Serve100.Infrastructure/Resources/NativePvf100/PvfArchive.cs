#nullable disable
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Serve100.Infrastructure.Resources.NativePvf100
{
    /// <summary>
    /// PVF 内单个文件条目。保持为紧凑值类型：百万级目录项不能各自持有
    /// Name/Directory/Path 三份字符串和独立对象头。运行期只保留字符串表偏移
    /// 以及读取正文所需的整数；完整路径由 PvfArchive.GetPath 按需重建。
    /// </summary>
    public readonly struct PvfEntry
    {
        public PvfEntry(int nameOffset, int directoryOffset, int chunk, int dataOffset, int dataSize, int dataType)
        {
            NameOffset = nameOffset;
            DirectoryOffset = directoryOffset;
            Chunk = chunk;
            DataOffset = dataOffset;
            DataSize = dataSize;
            DataType = dataType;
        }

        public int NameOffset { get; }
        public int DirectoryOffset { get; }
        public int Chunk { get; }
        public int DataOffset { get; }
        public int DataSize { get; }
        public int DataType { get; }
    }

    /// <summary>
    /// DNF Script.pvf (protected_nkpi) 只读读取器。
    ///
    /// V2 低内存版：
    /// - 不再 File.ReadAllBytes 整个 Script.pvf；
    /// - 目录区按需读取，正文 chunk 使用 RandomAccess 区间读取；
    /// - 解压 chunk 缓存按字节预算限制，而不是按 chunk 数量；
    /// - 单个超大 chunk 超过预算时直接使用但不缓存。
    /// </summary>
    public sealed class PvfArchive : IDisposable
    {
        private const uint MagicSignature = 0x69706B6E;
        private const int HeaderSize = 0x30;
        private const int FileItemSize = 0x18;
        private const int GroupItemSize = 8;
        private const int StrWCacheHeaderSize = 24;
        private static readonly byte[] StrWCacheMagic = "S100STRW"u8.ToArray();
        private const int IndexCacheHeaderSize = 32;
        private const int IndexCacheTrailerSize = 32;
        private const long MaxIndexCacheBytes = 512L * 1024 * 1024;
        private static readonly byte[] IndexCacheMagic = "S100IDX1"u8.ToArray();

        private SafeFileHandle _handle;
        private long _fileLength;
        private long _sourceLastWriteUtcTicks;
        private byte[] _strA = Array.Empty<byte>();
        private byte[] _strW = Array.Empty<byte>();
        private MemoryMappedFile _strWMmap;
        private MemoryMappedViewAccessor _strWView;
        private long _strWLength;
        private int[] _groupEnd = Array.Empty<int>();
        private PvfEntry[] _items = Array.Empty<PvfEntry>();
        // 百万文件只常驻 32-bit OrdinalIgnoreCase hash -> index。真正路径按需由
        // NameOffset/DirectoryOffset 从字符串表重建；hash 冲突再走极小 collision 列表。
        private readonly Dictionary<int, int> _pathIndex = new();
        private readonly Dictionary<int, List<int>> _pathCollisions = new();
        private long _bodyOffset;
        private bool _isClient100;
        private SegmentedSkEnvelope _segmentedEnvelope;

        private readonly object _loadSync = new();
        private readonly bool _stableSource;
        private readonly string _stringPoolCachePath;
        private readonly string _indexCachePath;
        private readonly ResourceReadCache<int, byte[]> _chunkCache;
        private readonly long _chunkCacheLimitBytes;
        private readonly Action<int> _beforeChunkLoad;
        private bool _loadStarted, _loading;
        private bool _disposed;

        public PvfArchive() : this(ResourceCacheSettings.Default, null) { }

        internal PvfArchive(ResourceCacheSettings settings, Action<int> beforeChunkLoad, bool stableSource = false, string stringPoolCachePath = null, string indexCachePath = null)
        {
            _stableSource=stableSource;
            _stringPoolCachePath = string.IsNullOrWhiteSpace(stringPoolCachePath) ? null : stringPoolCachePath;
            _indexCachePath = string.IsNullOrWhiteSpace(indexCachePath) ? null : indexCachePath;
            _chunkCacheLimitBytes = settings.ChunkBytes;
            _beforeChunkLoad = beforeChunkLoad;
            _chunkCache = new(settings.ChunkBytes, settings.ChunkEntries, settings.ChunkLoads,
                static bytes => bytes.LongLength);
        }

        public int FileCount { get; private set; }
        public int GroupCount { get; private set; }
        public int HashSize { get; private set; }
        public int NameSize { get; private set; }
        public string Format { get; private set; } = "unknown";
        public string SourcePath { get; private set; } = "";
        public IReadOnlyList<PvfEntry> Items => _items;
        public long ChunkCacheBytes
        {
            get { return _chunkCache.Info.Size; }
        }
        public long ChunkCacheLimitBytes => _chunkCacheLimitBytes;
        internal ResourceReadCacheInfo ChunkCacheInfo => _chunkCache.Info;
        internal bool IsStringPoolMapped => _strWView != null;
        internal bool IsIndexCacheLoaded { get; private set; }
        internal long SourceFileLength => _fileLength;
        internal long SourceLastWriteUtcTicks => _sourceLastWriteUtcTicks;
        internal long StringPoolWideBytes => _strWView != null ? _strWLength : _strW.LongLength;
        internal void DrainChunkReads() => _chunkCache.Dispose();

        public bool IsSourceCurrent()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(SourcePath) || _handle == null || _handle.IsClosed)
                    return false;
                // Windows sharing denies both mutation and replacement for the
                // lifetime of this handle. Other platforms retain metadata checks.
                if(_stableSource&&OperatingSystem.IsWindows())return true;
                var info = new FileInfo(SourcePath);
                return info.Exists &&
                       info.Length == _fileLength &&
                       info.LastWriteTimeUtc.Ticks == _sourceLastWriteUtcTicks;
            }
            catch
            {
                return false;
            }
        }

        public static PvfArchive Open(string path, string clientProfilePath = null)
        {
            var archive = new PvfArchive();
            try { archive.Load(path, clientProfilePath); return archive; }
            catch { archive.Dispose(); throw; }
        }

        public static PvfArchive Open(string path, string clientProfilePath, string stringPoolCachePath)
        {
            var archive = new PvfArchive(ResourceCacheSettings.Default, null, false, stringPoolCachePath);
            try { archive.Load(path, clientProfilePath); return archive; }
            catch { archive.Dispose(); throw; }
        }

        internal static PvfArchive OpenWithCache(string path, string clientProfilePath, string stringPoolCachePath, string indexCachePath)
        {
            var archive = new PvfArchive(ResourceCacheSettings.Default, null, false, stringPoolCachePath, indexCachePath);
            try { archive.Load(path, clientProfilePath); return archive; }
            catch { archive.Dispose(); throw; }
        }

        public void Load(string path, string clientProfilePath = null)
        {
            lock (_loadSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_loadStarted) throw new InvalidOperationException("PVF archive identity is fixed; create a new archive to load another source");
                _loadStarted = true;
                _loading = true;
            }
            try { LoadSource(path, clientProfilePath); }
            finally { lock (_loadSync) { _loading = false; Monitor.PulseAll(_loadSync); } }
        }

        private void LoadSource(string path, string clientProfilePath)
        {
            SourcePath = path ?? "";
            if (string.IsNullOrWhiteSpace(SourcePath))
                throw new InvalidOperationException("PVF 路径为空");

            var sourceInfo = new FileInfo(SourcePath);
            _handle = File.OpenHandle(SourcePath, FileMode.Open, FileAccess.Read, _stableSource?FileShare.Read:FileShare.ReadWrite, FileOptions.RandomAccess);
            _fileLength = sourceInfo.Length;
            _sourceLastWriteUtcTicks = sourceInfo.LastWriteTimeUtc.Ticks;
            if (_fileLength < HeaderSize)
                throw new InvalidOperationException("PVF 文件过短，头部不完整");

            var rawHeader = ReadRange(0, HeaderSize);
            var header = DecryptProtectedCore("hEAd", rawHeader, 0x269EC3);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != MagicSignature)
            {
                header = DecryptProtectedCore("iNfO", rawHeader, 0x269EC3);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != MagicSignature)
                {
                    // Use SegmentedSkEnvelope so wrapped 100/110 archives cache only the encrypted
                    // segment prefixes (460 KiB for 110CN) instead of File.ReadAllBytes(450 MiB).
                    if (string.IsNullOrWhiteSpace(clientProfilePath))
                        throw new InvalidOperationException("封装PVF需要显式外部 Resources:ClientProfile；仓库不内嵌真实解码配置。");
                    var sidecar = Path.Combine(Path.GetDirectoryName(SourcePath)!, "sk.dat");
                    if (!File.Exists(sidecar)) throw new InvalidOperationException("无法识别 PVF 格式；100封装资源需要同目录配套 sk.dat。");
                    _segmentedEnvelope = SegmentedSkEnvelope.OpenWithSidecar(
                        SourcePath, sidecar, clientProfilePath,
                        fileShare: _stableSource ? FileShare.Read : FileShare.ReadWrite);
                    header = DecryptProtectedCore("iNfO", _segmentedEnvelope.ReadBytes(0, HeaderSize), 0x269EC3);
                    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != MagicSignature)
                        throw new InvalidOperationException("不支持的 PVF 格式（100 NKPI 签名不匹配）");
                }
                _isClient100 = true;
            }

            FileCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(24));
            var bodySize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(32));
            GroupCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(36));
            HashSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(40));
            NameSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44));
            Format = _isClient100 ? _segmentedEnvelope == null ? "client100_nkpi" : "client100_sk_nkpi" : "protected_nkpi";

            if (FileCount < 0 || GroupCount < 0 || HashSize < 0 || NameSize < 0 || bodySize < 0)
                throw new InvalidOperationException("PVF 头部字段非法");

            long tableOffset = HeaderSize;
            long tableBytes = checked((long)FileCount * FileItemSize);
            long pos = checked(tableOffset + tableBytes + HashSize);
            long nameOffset = pos;
            pos = checked(pos + NameSize);
            long groupOffset = pos;
            pos = checked(pos + (long)GroupCount * GroupItemSize);
            _bodyOffset = pos;

            if (_bodyOffset > _fileLength)
                throw new InvalidOperationException("PVF 目录区越界，文件可能已损坏");

            BuildStringBuffers(nameOffset, NameSize);
            BuildGroups(groupOffset);
            BuildItems(tableOffset);
        }

        private byte[] ReadRange(long offset, int length)
        {
            if (_handle == null || _handle.IsInvalid || _handle.IsClosed)
                throw new ObjectDisposedException(nameof(PvfArchive));
            if (offset < 0 || length < 0 || offset + (long)length > _fileLength)
                throw new InvalidOperationException($"PVF 读取区间越界: offset={offset}, length={length}");

            var data = new byte[length];
            if (_segmentedEnvelope != null)
            {
                _segmentedEnvelope.ReadExactly(offset, data);
                return data;
            }
            var total = 0;
            while (total < length)
            {
                var read = RandomAccess.Read(_handle, data.AsSpan(total), offset + total);
                if (read <= 0)
                    throw new EndOfStreamException($"PVF 读取提前结束: {offset}+{length}");
                total += read;
            }
            return data;
        }

        private void BuildStringBuffers(long nameOffset, int nameSize)
        {
            if (nameSize < 16 || nameOffset < 0 || nameOffset + nameSize > _fileLength)
                return;
            var buf = ReadRange(nameOffset, nameSize);
            int at = 8;
            _strA = ReadPString(buf, _isClient100 ? "stAs" : "StRa", _isClient100 ? 0xE7ADF7EAu : 0xAA74472Eu, ref at) ?? Array.Empty<byte>();
            _strW = LoadWideStringPool(buf, _isClient100 ? "stWs" : "StRw", _isClient100 ? 0xB8DEA7ACu : 0x9A82F037u, ref at);
        }

        private byte[] LoadWideStringPool(byte[] buf, string key, uint xorConst, ref int at)
        {
            if (_stringPoolCachePath == null)
                return ReadPString(buf, key, xorConst, ref at) ?? Array.Empty<byte>();

            if (at + 8 > buf.Length)
                return Array.Empty<byte>();
            int encSize = unchecked((int)(BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(at)) ^ xorConst));
            at += 8;
            if (encSize <= 0 || at + encSize > buf.Length)
                return Array.Empty<byte>();
            int encStart = at;
            at += encSize;

            uint sourceTag = ComputeStrWSourceTag(buf.AsSpan(encStart, encSize), FileCount, NameSize);
            if (TryMapStrWCache(_stringPoolCachePath, encSize, sourceTag))
                return Array.Empty<byte>();

            var dec = DecryptPString(key, buf.AsSpan(encStart, encSize).ToArray());

            if (TryWriteAndMapStrWCache(_stringPoolCachePath, dec, encSize, sourceTag))
                return Array.Empty<byte>();

            // Graceful fallback to in-memory byte[] when cache storage is read-only or unavailable.
            try { return Inflate(dec); }
            catch { return Array.Empty<byte>(); }
        }

        private static uint ComputeStrWSourceTag(ReadOnlySpan<byte> enc, int fileCount, int nameSize)
        {
            uint hash = 2166136261u;
            static void Mix(ref uint h, uint value)
            {
                h ^= value & 0xFFu; h *= 16777619u;
                h ^= (value >> 8) & 0xFFu; h *= 16777619u;
                h ^= (value >> 16) & 0xFFu; h *= 16777619u;
                h ^= (value >> 24) & 0xFFu; h *= 16777619u;
            }
            Mix(ref hash, unchecked((uint)enc.Length));
            Mix(ref hash, unchecked((uint)fileCount));
            Mix(ref hash, unchecked((uint)nameSize));
            int head = Math.Min(64, enc.Length);
            for (int i = 0; i < head; i++) { hash ^= enc[i]; hash *= 16777619u; }
            int tailStart = Math.Max(head, enc.Length - 64);
            for (int i = tailStart; i < enc.Length; i++) { hash ^= enc[i]; hash *= 16777619u; }
            return hash;
        }

        private bool TryMapStrWCache(string cachePath, int expectedEncSize, uint expectedTag)
        {
            FileStream stream = null;
            MemoryMappedFile mmap = null;
            MemoryMappedViewAccessor view = null;
            try
            {
                if (!File.Exists(cachePath))
                    return false;
                stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                long fileLen = stream.Length;
                if (fileLen <= StrWCacheHeaderSize)
                    return false;
                Span<byte> header = stackalloc byte[StrWCacheHeaderSize];
                stream.ReadExactly(header);
                if (!header.Slice(0, StrWCacheMagic.Length).SequenceEqual(StrWCacheMagic))
                    return false;
                long rawLength = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(8, 8));
                int encSize = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(16, 4));
                uint sourceTag = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
                if (rawLength <= 0 || rawLength > int.MaxValue
                    || fileLen != StrWCacheHeaderSize + rawLength
                    || encSize != expectedEncSize
                    || sourceTag != expectedTag)
                    return false;

                mmap = MemoryMappedFile.CreateFromFile(stream, mapName: null, capacity: 0,
                    MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
                stream = null;
                view = mmap.CreateViewAccessor(StrWCacheHeaderSize, rawLength, MemoryMappedFileAccess.Read);

                _strWMmap = mmap;
                _strWView = view;
                _strWLength = rawLength;
                mmap = null;
                view = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
            finally
            {
                if (view != null) { try { view.Dispose(); } catch { } }
                if (mmap != null) { try { mmap.Dispose(); } catch { } }
                if (stream != null) { try { stream.Dispose(); } catch { } }
            }
        }

        private bool TryWriteAndMapStrWCache(string cachePath, byte[] decryptedZlib, int encSize, uint sourceTag)
        {
            string tempPath = null;
            try
            {
                string parent = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                long rawLength;
                using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
                {
                    Span<byte> header = stackalloc byte[StrWCacheHeaderSize];
                    header.Clear();
                    output.Write(header);

                    using (var input = new MemoryStream(decryptedZlib, false))
                    using (var zlib = new ZLibStream(input, CompressionMode.Decompress))
                    {
                        zlib.CopyTo(output, 64 * 1024);
                    }

                    rawLength = output.Length - StrWCacheHeaderSize;
                    if (rawLength > 0 && rawLength <= int.MaxValue)
                    {
                        StrWCacheMagic.AsSpan().CopyTo(header);
                        BinaryPrimitives.WriteInt64LittleEndian(header.Slice(8, 8), rawLength);
                        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(16, 4), encSize);
                        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(20, 4), sourceTag);
                        output.Position = 0;
                        output.Write(header);
                        output.Flush(flushToDisk: false);
                    }
                }

                if (rawLength <= 0 || rawLength > int.MaxValue)
                {
                    TryDeleteFile(tempPath);
                    tempPath = null;
                    return rawLength == 0;
                }

                try
                {
                    File.Move(tempPath, cachePath, overwrite: true);
                    tempPath = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    TryDeleteFile(tempPath);
                    tempPath = null;
                    return TryMapStrWCache(cachePath, encSize, sourceTag);
                }

                return TryMapStrWCache(cachePath, encSize, sourceTag);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                if (tempPath != null)
                    TryDeleteFile(tempPath);
                return false;
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }

        private static byte[] ReadPString(byte[] buf, string key, uint xorConst, ref int at)
        {
            if (at + 8 > buf.Length)
                return null;
            int encSize = unchecked((int)(BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(at)) ^ xorConst));
            at += 8;
            if (encSize <= 0 || at + encSize > buf.Length)
                return null;
            var enc = new byte[encSize];
            Buffer.BlockCopy(buf, at, enc, 0, encSize);
            at += encSize;
            var dec = DecryptPString(key, enc);
            try { return Inflate(dec); }
            catch { return null; }
        }

        private void BuildGroups(long groupOffset)
        {
            _groupEnd = new int[GroupCount];
            if (GroupCount == 0)
                return;
            var byteLength = checked(GroupCount * GroupItemSize);
            var bytes = ReadRange(groupOffset, byteLength);
            bytes = DecryptProtectedCore(_isClient100 ? "Gidx" : "grpi", bytes, 0x269EC3);
            for (var i = 0; i < GroupCount; i++)
                _groupEnd[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i * GroupItemSize));
        }

        private void BuildItems(long tableOffset)
        {
            IsIndexCacheLoaded = false;
            var tableSize = checked(FileCount * FileItemSize);
            uint indexSourceTag = _indexCachePath != null ? ComputeIndexSourceTag(tableOffset, tableSize) : 0;
            if (_indexCachePath != null && TryLoadIndexCache(_indexCachePath, indexSourceTag))
            {
                IsIndexCacheLoaded = true;
                return;
            }

            _items = new PvfEntry[FileCount];
            _pathIndex.Clear();
            _pathCollisions.Clear();
            _pathIndex.EnsureCapacity(FileCount);
            var table = ReadRange(tableOffset, tableSize);
            // 110CN has 3.81M items sharing ~316K unique UTF-16 directory offsets.
            // Cache each normalized directory once per BuildItems pass while preserving
            // byte-for-byte identical normalized paths and index hashes.
            var directoryCache = new Dictionary<int, string>();
            byte[] utf16Scratch = new byte[512];
            char[] nameScratch = new char[256];

            bool TryGetCachedDirectory(int directoryOffset, out string dir)
            {
                if (directoryCache.TryGetValue(directoryOffset, out dir))
                    return true;
                var rawDir = ResolveString(directoryOffset);
                if (rawDir.Length == 0)
                {
                    dir = "";
                    directoryCache[directoryOffset] = dir;
                    return true;
                }
                if (!char.IsWhiteSpace(rawDir[^1]))
                {
                    var normalizedDir = NormalizePath(rawDir);
                    if (normalizedDir.Length > 0)
                    {
                        dir = normalizedDir;
                        directoryCache[directoryOffset] = dir;
                        return true;
                    }
                }
                dir = null;
                return false;
            }

            string ResolveFullPath(int nameOffset, int directoryOffset)
            {
                var name = ResolveString(nameOffset);
                if (!TryGetCachedDirectory(directoryOffset, out var dir))
                {
                    var rawDir = ResolveString(directoryOffset);
                    return NormalizePath(rawDir + "/" + name);
                }

                if (dir.Length == 0)
                    return NormalizePath(name);
                if (IsCanonicalFileSegment(name.AsSpan()))
                    return dir + "/" + name;
                return NormalizePath(dir + "/" + name);
            }

            for (var i = 0; i < FileCount; i++)
            {
                var off = i * FileItemSize;
                var nameOff = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off));
                var pathOff = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off + 4));
                var chunk = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off + 8));
                var dataOff = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off + 12));
                var dataSize = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off + 16));
                var dataType = BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(off + 20));

                _items[i] = new PvfEntry(nameOff, pathOff, chunk, dataOff, dataSize, dataType);

                int hash;
                string full = null;
                if (TryGetCachedDirectory(pathOff, out var cachedDir)
                    && cachedDir.Length > 0
                    && TryResolveSegmentChars(nameOff, ref utf16Scratch, ref nameScratch, out int nameLen)
                    && IsCanonicalFileSegment(nameScratch.AsSpan(0, nameLen)))
                {
                    hash = ComputePathHash(cachedDir.AsSpan(), nameScratch.AsSpan(0, nameLen));
                    if (_pathIndex.TryAdd(hash, i))
                        continue;
                    full = string.Concat(cachedDir, "/", new string(nameScratch, 0, nameLen));
                }
                else
                {
                    full = ResolveFullPath(nameOff, pathOff);
                    if (full.Length == 0)
                        continue;
                    hash = ComputePathHash(full.AsSpan());
                    if (_pathIndex.TryAdd(hash, i))
                        continue;
                }

                var first = _pathIndex[hash];
                var firstEntry = _items[first];
                if (string.Equals(ResolveFullPath(firstEntry.NameOffset, firstEntry.DirectoryOffset), full, StringComparison.OrdinalIgnoreCase))
                    continue; // duplicate path: preserve the first entry, matching the old dictionary behavior.

                if (!_pathCollisions.TryGetValue(hash, out var collisions))
                {
                    collisions = new List<int>(1);
                    _pathCollisions[hash] = collisions;
                }
                var duplicate = false;
                foreach (var candidate in collisions)
                {
                    var candidateEntry = _items[candidate];
                    if (!string.Equals(ResolveFullPath(candidateEntry.NameOffset, candidateEntry.DirectoryOffset), full, StringComparison.OrdinalIgnoreCase))
                        continue;
                    duplicate = true;
                    break;
                }
                if (!duplicate)
                    collisions.Add(i);
            }

            if (_indexCachePath != null)
                TryWriteIndexCache(_indexCachePath, indexSourceTag);
        }

        private bool TryResolveSegmentChars(int off, ref byte[] utf16Scratch, ref char[] charScratch, out int charCount)
        {
            charCount = 0;
            if (off < 0)
                return false;
            if ((off & 1) != 0)
            {
                int byteStart = (off >> 1) * 2;
                var view = _strWView;
                if (view != null)
                {
                    if (byteStart < 0 || byteStart + 1L >= _strWLength)
                        return false;
                    int toRead = (int)Math.Min(utf16Scratch.Length, (_strWLength - byteStart) & ~1L);
                    if (toRead < 2)
                        return false;
                    int read = view.ReadArray(byteStart, utf16Scratch, 0, toRead) & ~1;
                    if (read < 2)
                        return false;
                    int nullAt = FindUtf16Null(utf16Scratch, 0, read);
                    if (nullAt < 0)
                    {
                        int filled = read;
                        while (byteStart + (long)filled + 1L < _strWLength)
                        {
                            int nextChunk = (int)Math.Min(Math.Max(filled, 512), (_strWLength - byteStart - filled) & ~1L);
                            if (nextChunk < 2) break;
                            int needed = filled + nextChunk;
                            if (needed > utf16Scratch.Length)
                                Array.Resize(ref utf16Scratch, needed);
                            int more = view.ReadArray(byteStart + filled, utf16Scratch, filled, nextChunk) & ~1;
                            if (more < 2) break;
                            int found = FindUtf16Null(utf16Scratch, filled, more);
                            if (found >= 0) { nullAt = found; break; }
                            filled += more;
                        }
                        if (nullAt < 0) nullAt = filled;
                    }
                    if (nullAt <= 0)
                        return false;
                    int charsNeeded = nullAt >> 1;
                    if (charsNeeded > charScratch.Length)
                        Array.Resize(ref charScratch, charsNeeded);
                    charCount = Encoding.Unicode.GetChars(utf16Scratch, 0, nullAt, charScratch, 0);
                    return charCount > 0;
                }

                var wide = _strW;
                if (wide == null || byteStart < 0 || byteStart + 1 >= wide.Length)
                    return false;
                int end = byteStart;
                while (end + 1 < wide.Length)
                {
                    if (wide[end] == 0 && wide[end + 1] == 0) break;
                    end += 2;
                }
                int len = end - byteStart;
                if (len <= 0)
                    return false;
                int wideChars = len >> 1;
                if (wideChars > charScratch.Length)
                    Array.Resize(ref charScratch, wideChars);
                charCount = Encoding.Unicode.GetChars(wide, byteStart, len, charScratch, 0);
                return charCount > 0;
            }

            int start = off >> 1;
            var ascii = _strA;
            if (ascii == null || start < 0 || start >= ascii.Length)
                return false;
            int endA = Array.IndexOf(ascii, (byte)0, start);
            if (endA <= start)
                return false;
            int countA = endA - start;
            if (countA > charScratch.Length)
                Array.Resize(ref charScratch, countA);
            for (int k = 0; k < countA; k++)
            {
                byte b = ascii[start + k];
                if (b >= 0x80)
                    return false; // non-ASCII CString falls back to full decoder
                charScratch[k] = (char)b;
            }
            charCount = countA;
            return true;
        }

        internal static int ComputePathHash(ReadOnlySpan<char> path)
        {
            uint hash = 2166136261u;
            hash = MixPathHash(hash, path);
            return unchecked((int)hash);
        }

        private static int ComputePathHash(ReadOnlySpan<char> dir, ReadOnlySpan<char> name)
        {
            uint hash = 2166136261u;
            hash = MixPathHash(hash, dir);
            hash ^= (byte)'/';
            hash *= 16777619u;
            hash ^= 0;
            hash *= 16777619u;
            hash = MixPathHash(hash, name);
            return unchecked((int)hash);
        }

        private static uint MixPathHash(uint hash, ReadOnlySpan<char> text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((uint)(c - 'A') <= ('Z' - 'A'))
                    c = (char)(c | 0x20);
                else if (c > 0x7F)
                    c = char.ToUpperInvariant(c);
                hash ^= (byte)c;
                hash *= 16777619u;
                hash ^= (byte)(c >> 8);
                hash *= 16777619u;
            }
            return hash;
        }

        private uint ComputeIndexSourceTag(long tableOffset, long tableBytes)
        {
            uint hash = 2166136261u;
            static void Mix(ref uint h, uint value)
            {
                h ^= value & 0xFFu; h *= 16777619u;
                h ^= (value >> 8) & 0xFFu; h *= 16777619u;
                h ^= (value >> 16) & 0xFFu; h *= 16777619u;
                h ^= (value >> 24) & 0xFFu; h *= 16777619u;
            }
            Mix(ref hash, unchecked((uint)FileCount));
            Mix(ref hash, unchecked((uint)GroupCount));
            Mix(ref hash, unchecked((uint)HashSize));
            Mix(ref hash, unchecked((uint)NameSize));
            Mix(ref hash, unchecked((uint)_fileLength));
            Mix(ref hash, unchecked((uint)(_fileLength >> 32)));
            if (tableBytes > 0)
            {
                int headLen = (int)Math.Min(256L, tableBytes);
                var head = ReadRange(tableOffset, headLen);
                for (int i = 0; i < head.Length; i++) { hash ^= head[i]; hash *= 16777619u; }
                if (tableBytes > headLen)
                {
                    int tailLen = (int)Math.Min(256L, tableBytes - headLen);
                    var tail = ReadRange(tableOffset + tableBytes - tailLen, tailLen);
                    for (int i = 0; i < tail.Length; i++) { hash ^= tail[i]; hash *= 16777619u; }
                }
            }
            return hash;
        }

        private bool TryLoadIndexCache(string cachePath, uint expectedSourceTag)
        {
            try
            {
                if (!File.Exists(cachePath))
                    return false;
                using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                long fileLen = stream.Length;
                if (fileLen < IndexCacheHeaderSize + 8 + IndexCacheTrailerSize || fileLen > MaxIndexCacheBytes || fileLen > int.MaxValue)
                    return false;
                byte[] raw = GC.AllocateUninitializedArray<byte>((int)fileLen);
                stream.ReadExactly(raw);
                int bodyLen = raw.Length - IndexCacheTrailerSize;
                if (!raw.AsSpan(0, IndexCacheMagic.Length).SequenceEqual(IndexCacheMagic))
                    return false;
                int cachedFileCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(8, 4));
                int cachedGroupCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(12, 4));
                int cachedHashSize = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(16, 4));
                int cachedNameSize = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(20, 4));
                uint cachedSourceTag = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(24, 4));
                int cachedFlags = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(28, 4));
                if (cachedFileCount != FileCount || cachedGroupCount != GroupCount || cachedHashSize != HashSize
                    || cachedNameSize != NameSize || cachedSourceTag != expectedSourceTag || cachedFlags != 0)
                    return false;

                Span<byte> digest = stackalloc byte[IndexCacheTrailerSize];
                SHA256.HashData(raw.AsSpan(0, bodyLen), digest);
                if (!digest.SequenceEqual(raw.AsSpan(bodyLen, IndexCacheTrailerSize)))
                    return false;

                int offset = IndexCacheHeaderSize;
                long itemsBytes = (long)FileCount * FileItemSize;
                if (itemsBytes > bodyLen - offset - 8)
                    return false;
                var items = new PvfEntry[FileCount];
                for (int i = 0; i < FileCount; i++)
                {
                    int nameOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
                    int dirOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 4, 4));
                    int chunk = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 8, 4));
                    int dataOff = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 12, 4));
                    int dataSize = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 16, 4));
                    int dataType = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 20, 4));
                    items[i] = new PvfEntry(nameOff, dirOff, chunk, dataOff, dataSize, dataType);
                    offset += FileItemSize;
                }

                int indexCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4)); offset += 4;
                if (indexCount < 0 || indexCount > FileCount || (long)indexCount * 8 > bodyLen - offset - 4)
                    return false;
                _pathIndex.Clear();
                _pathCollisions.Clear();
                _pathIndex.EnsureCapacity(indexCount);
                for (int i = 0; i < indexCount; i++)
                {
                    int h = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
                    int idx = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 4, 4));
                    offset += 8;
                    if (idx < 0 || idx >= FileCount || !_pathIndex.TryAdd(h, idx))
                        throw new InvalidDataException();
                }

                int collisionBuckets = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4)); offset += 4;
                if (collisionBuckets < 0 || collisionBuckets > indexCount)
                    throw new InvalidDataException();
                for (int b = 0; b < collisionBuckets; b++)
                {
                    if (bodyLen - offset < 8)
                        throw new InvalidDataException();
                    int h = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
                    int count = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 4, 4));
                    offset += 8;
                    if (count <= 0 || (long)count * 4 > bodyLen - offset)
                        throw new InvalidDataException();
                    var list = new List<int>(count);
                    for (int k = 0; k < count; k++)
                    {
                        int idx = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
                        offset += 4;
                        if (idx < 0 || idx >= FileCount)
                            throw new InvalidDataException();
                        list.Add(idx);
                    }
                    if (!_pathCollisions.TryAdd(h, list))
                        throw new InvalidDataException();
                }

                if (offset != bodyLen)
                    throw new InvalidDataException();
                _items = items;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                _pathIndex.Clear();
                _pathCollisions.Clear();
                _items = Array.Empty<PvfEntry>();
                return false;
            }
        }

        private void TryWriteIndexCache(string cachePath, uint sourceTag)
        {
            string tempPath = null;
            try
            {
                string parent = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                    int buffered = 0;
                    try
                    {
                        void FlushBuf()
                        {
                            if (buffered == 0) return;
                            hash.AppendData(buffer, 0, buffered);
                            output.Write(buffer, 0, buffered);
                            buffered = 0;
                        }
                        void EnsureSpace(int needed)
                        {
                            if (buffered + needed > buffer.Length) FlushBuf();
                        }
                        void WriteInt(int value)
                        {
                            EnsureSpace(4);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered, 4), value);
                            buffered += 4;
                        }

                        EnsureSpace(IndexCacheHeaderSize);
                        IndexCacheMagic.AsSpan().CopyTo(buffer.AsSpan(buffered));
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 8, 4), FileCount);
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 12, 4), GroupCount);
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 16, 4), HashSize);
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 20, 4), NameSize);
                        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(buffered + 24, 4), sourceTag);
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 28, 4), 0);
                        buffered += IndexCacheHeaderSize;

                        for (int i = 0; i < _items.Length; i++)
                        {
                            EnsureSpace(FileItemSize);
                            var item = _items[i];
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered, 4), item.NameOffset);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 4, 4), item.DirectoryOffset);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 8, 4), item.Chunk);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 12, 4), item.DataOffset);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 16, 4), item.DataSize);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 20, 4), item.DataType);
                            buffered += FileItemSize;
                        }

                        WriteInt(_pathIndex.Count);
                        foreach (var pair in _pathIndex)
                        {
                            EnsureSpace(8);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered, 4), pair.Key);
                            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(buffered + 4, 4), pair.Value);
                            buffered += 8;
                        }

                        WriteInt(_pathCollisions.Count);
                        foreach (var pair in _pathCollisions)
                        {
                            WriteInt(pair.Key);
                            WriteInt(pair.Value.Count);
                            foreach (var idx in pair.Value)
                                WriteInt(idx);
                        }

                        FlushBuf();
                        Span<byte> trailer = stackalloc byte[IndexCacheTrailerSize];
                        hash.GetHashAndReset(trailer);
                        output.Write(trailer);
                        output.Flush(flushToDisk: false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                File.Move(tempPath, cachePath, overwrite: true);
                tempPath = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                if (tempPath != null) TryDeleteFile(tempPath);
            }
        }

        private static bool IsCanonicalFileSegment(ReadOnlySpan<char> name)
        {
            return name.Length > 0
                && !(name.Length == 1 && name[0] == '.')
                && !(name.Length == 2 && name[0] == '.' && name[1] == '.')
                && !char.IsWhiteSpace(name[^1])
                && name.IndexOf('/') < 0
                && name.IndexOf('\\') < 0;
        }

        public string GetPath(int idx)
        {
            if (idx < 0 || idx >= _items.Length)
                return "";
            var entry = _items[idx];
            var name = ResolveString(entry.NameOffset);
            var dir = ResolveString(entry.DirectoryOffset);
            return string.IsNullOrEmpty(dir) ? NormalizePath(name) : NormalizePath(dir + "/" + name);
        }

        public int Find(string relPath)
        {
            var normalized = NormalizePath(relPath);
            if (normalized.Length == 0)
                return -1;
            var hash = ComputePathHash(normalized.AsSpan());
            if (!_pathIndex.TryGetValue(hash, out var idx))
                return -1;
            if (string.Equals(GetPath(idx), normalized, StringComparison.OrdinalIgnoreCase))
                return idx;
            if (!_pathCollisions.TryGetValue(hash, out var collisions))
                return -1;
            foreach (var candidate in collisions)
            {
                if (string.Equals(GetPath(candidate), normalized, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return -1;
        }

        public List<int> FindFuzzy(string keyword, int limit)
        {
            var result = new List<int>();
            var kw = (keyword ?? "").Trim();
            if (kw.Length == 0 || limit <= 0)
                return result;
            // Fuzzy path search is diagnostic-only and has no production callers.
            // Reconstruct paths on demand instead of retaining one million strings.
            for (var i = 0; i < _items.Length; i++)
            {
                if (!GetPath(i).Contains(kw, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(i);
                if (result.Count >= limit)
                    break;
            }
            return result;
        }

        public string ResolveString(int off)
        {
            if (off < 0) return "";
            if ((off & 1) != 0)
            {
                var view = _strWView;
                return view != null
                    ? ReadUtf16(view, _strWLength, (off >> 1) * 2)
                    : ReadUtf16(_strW, (off >> 1) * 2);
            }
            return ReadCString(_strA, off >> 1);
        }

        private byte[] Chunk(int idx)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _chunkCache.Get(idx, () => ReadChunk(idx));
        }

        // Adapted from Serve100 fd59e68 NativePvf100/PvfArchive.cs. The cache
        // registers bounded shared flights before doing I/O/decryption/inflation.
        private byte[] ReadChunk(int idx)
        {
            _beforeChunkLoad?.Invoke(idx);
            if (idx < 0 || idx >= _groupEnd.Length)
                throw new InvalidOperationException("PVF chunk 下标越界: " + idx);
            var prev = idx > 0 ? _groupEnd[idx - 1] : 0;
            var curr = _groupEnd[idx];
            if (curr <= prev) throw new InvalidOperationException("PVF chunk 区间非法: " + idx);
            var size = curr - prev;
            var start = _bodyOffset + prev;
            if (start < 0 || start + size > _fileLength)
                throw new InvalidOperationException("PVF chunk 数据越界: " + idx);
            var enc = ReadRange(start, size);
            enc = DecryptProtectedCore(_isClient100 ? "mAIn" : "bODy", enc, 0x269EC3);
            return Inflate(enc);
        }

        public byte[] ReadRaw(int idx)
        {
            var entry = _items[idx];
            var chunk = Chunk(entry.Chunk);
            if (entry.DataOffset < 0 || entry.DataSize < 0 || entry.DataOffset + (long)entry.DataSize > chunk.Length)
                return Array.Empty<byte>();
            var raw = new byte[entry.DataSize];
            Buffer.BlockCopy(chunk, entry.DataOffset, raw, 0, entry.DataSize);
            return raw;
        }

        public Dictionary<int, byte[]> ReadRawBatch(IEnumerable<int> indexes)
        {
            var byChunk = new Dictionary<int, List<int>>();
            foreach (var idx in indexes)
            {
                if (idx < 0 || idx >= _items.Length) continue;
                var chunk = _items[idx].Chunk;
                if (!byChunk.TryGetValue(chunk, out var list)) { list = new List<int>(); byChunk[chunk] = list; }
                list.Add(idx);
            }
            var result = new Dictionary<int, byte[]>();
            foreach (var pair in byChunk)
            {
                byte[] chunk;
                try { chunk = Chunk(pair.Key); }
                catch { continue; }
                foreach (var idx in pair.Value)
                {
                    var entry = _items[idx];
                    if (entry.DataOffset < 0 || entry.DataSize < 0 || entry.DataOffset + (long)entry.DataSize > chunk.Length) continue;
                    var raw = new byte[entry.DataSize];
                    Buffer.BlockCopy(chunk, entry.DataOffset, raw, 0, entry.DataSize);
                    result[idx] = raw;
                }
            }
            return result;
        }

        public string ReadText(int idx)
        {
            var entry = _items[idx];
            return DecodeText(ReadRaw(idx), entry.DataType);
        }

        public string DecodeText(byte[] raw, int dataType)
        {
            if (raw == null || raw.Length == 0) return "";
            if (dataType == 1) return DecodeScript(raw, ResolveDisplayString, _isClient100);
            if (dataType == 3) return Encoding.Unicode.GetString(raw);
            return DecodeByteText(raw);
        }

        internal string DecodeTextBounded(byte[] raw,int dataType,int maximumCharacters)
        {
            if(maximumCharacters<0)throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
            if(raw==null || raw.Length==0)return "";
            if(dataType==1)
            {
                if(raw.Length%5!=0)throw new InvalidDataException("Truncated PVF catalog script token");
                return DecodeScript(raw,ResolveDisplayString,_isClient100,maximumCharacters);
            }
            if(dataType==3 && Encoding.Unicode.GetCharCount(raw)>maximumCharacters)
                throw new InvalidDataException("PVF catalog text exceeds decoded character budget");
            string text=dataType==3?Encoding.Unicode.GetString(raw):DecodeByteText(raw);
            if(text.Length>maximumCharacters)throw new InvalidDataException("PVF catalog text exceeds decoded character budget");
            return text;
        }

        // Map display names are not consumed by dungeon admission or spawn rules.
        // Keep their original string/reference instead of requiring localization;
        // every other tag and value retains the normal strict resolver.
        internal string DecodeDungeonMapTextBounded(byte[] raw,int dataType,int maximumCharacters)
        {
            if(dataType!=1)return DecodeTextBounded(raw,dataType,maximumCharacters);
            return DecodeDungeonMapScriptBounded(raw,ResolveString,ResolveDisplayString,_isClient100,maximumCharacters);
        }
        internal static string DecodeDungeonMapScriptBounded(byte[] raw,Func<int,string> rawString,
            Func<int,string> displayString,bool client100,int maximumCharacters)
        {
            if(maximumCharacters<0)throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
            if(raw.Length%5!=0)throw new InvalidDataException("Truncated PVF dungeon map token");
            return DecodeScript(raw,displayString,client100,maximumCharacters,rawString);
        }

        public string DecodeScript(byte[] raw) => DecodeScript(raw, ResolveDisplayString, _isClient100);

        /// <summary>
        /// 按 Chunk 分组零拷贝批扫脚本文件是否包含指定节标签（如 [expiration date]）。
        /// 每个 Chunk 仅解压一次，二进制脚本仅扫 5 字节 token 的 tag(type=3) 偏移并复用本地缓存，
        /// 零文件拷贝、零文本解码、零文本磁盘缓存污染。
        /// </summary>
        internal uint[] ScanScriptSectionTagMatches(IEnumerable<(uint TemplateId, int ItemIndex)> targets, IReadOnlySet<string> lowerTargetTags)
        {
            var byChunk = new Dictionary<int, List<(uint TemplateId, int ItemIndex)>>();
            foreach (var target in targets)
            {
                if (target.ItemIndex < 0 || target.ItemIndex >= _items.Length) continue;
                int chunkId = _items[target.ItemIndex].Chunk;
                if (!byChunk.TryGetValue(chunkId, out var list))
                {
                    list = new List<(uint, int)>();
                    byChunk[chunkId] = list;
                }
                list.Add(target);
            }
            var offsetCache = new Dictionary<int, bool>(2048);
            var matched = new List<uint>();
            foreach (var pair in byChunk)
            {
                byte[] chunk;
                try { chunk = Chunk(pair.Key); }
                catch { continue; }
                foreach (var (templateId, itemIndex) in pair.Value)
                {
                    var entry = _items[itemIndex];
                    if (entry.DataOffset < 0 || entry.DataSize <= 0 || entry.DataOffset + (long)entry.DataSize > chunk.Length)
                        continue;
                    if (entry.DataType == 1)
                    {
                        var span = chunk.AsSpan(entry.DataOffset, entry.DataSize);
                        int lineCount = span.Length / 5;
                        for (int i = 0; i < lineCount; i++)
                        {
                            int off = i * 5;
                            if (span[off] != 3) continue;
                            int strOff = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(off + 1, 4));
                            if (!offsetCache.TryGetValue(strOff, out bool hit))
                            {
                                string tag = ResolveString(strOff);
                                hit = !string.IsNullOrEmpty(tag) && lowerTargetTags.Contains(tag.Trim().ToLowerInvariant());
                                offsetCache[strOff] = hit;
                            }
                            if (hit)
                            {
                                matched.Add(templateId);
                                break;
                            }
                        }
                    }
                    else
                    {
                        var copy = new byte[entry.DataSize];
                        Buffer.BlockCopy(chunk, entry.DataOffset, copy, 0, entry.DataSize);
                        string text = DecodeText(copy, entry.DataType);
                        foreach (string tag in lowerTargetTags)
                        {
                            if (text.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                matched.Add(templateId);
                                break;
                            }
                        }
                    }
                }
            }
            matched.Sort();
            return matched.ToArray();
        }
        private string ResolveDisplayString(int offset)
        {
            string value = ResolveString(offset);
            return _isClient100 && value.StartsWith('<') ? NativePvf100.LocalizedStrings.Resolve(this, value) : value;
        }

        public static string DecodeScript(byte[] raw, Func<int, string> resolveString)
            => DecodeScript(raw, resolveString, false);

        // character/exptable.tbl uses scalar Type0 values followed by Type9
        // high/low word pairs. Type9 has no generic script-text interpretation:
        // pairing it here must never consume a neighbouring tag/string token.
        internal static ImmutableArray<long> DecodeExperienceThresholds(byte[] raw)
        {
            if(raw.Length==0 || raw.Length%5!=0)throw new InvalidDataException("Truncated or empty PVF experience table");
            var rows=ImmutableArray.CreateBuilder<long>();
            for(int at=0;at<raw.Length;at+=5)
            {
                long threshold;
                if(raw[at]==0)
                {
                    threshold=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
                    if(threshold<0)throw new InvalidDataException("Negative PVF experience threshold");
                }
                else if(raw[at]==9)
                {
                    if(at+10>raw.Length || raw[at+5]!=9)throw new InvalidDataException("Incomplete PVF experience high/low word pair");
                    ulong high=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at+1));
                    ulong low=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at+6));
                    ulong value=(high<<32)|low;
                    if(value>long.MaxValue)throw new InvalidDataException("PVF experience threshold exceeds supported Int64 capacity");
                    threshold=(long)value;at+=5;
                }
                else throw new InvalidDataException("Unexpected PVF experience table token");
                rows.Add(threshold);
            }
            return rows.ToImmutable();
        }

        internal static string DecodeScriptBounded(byte[] raw,Func<int,string> resolveString,int maximumCharacters)
            =>DecodeScript(raw,resolveString,false,maximumCharacters);

        internal string DecodeNpcVisibilityTextBounded(byte[] raw,int dataType,int maximumCharacters)
        {
            if(dataType!=1)return DecodeTextBounded(raw,dataType,maximumCharacters);
            return DecodeNpcVisibilityScriptBounded(raw,ResolveDisplayString,ResolveString,_isClient100,maximumCharacters);
        }

        internal static string DecodeNpcVisibilityScriptBounded(byte[] raw,Func<int,string> displayString,
            Func<int,string> rawString,bool client100,int maximumCharacters)
        {
            if(maximumCharacters<0)throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
            if(raw.Length%5!=0)throw new InvalidDataException("Truncated PVF NPC visibility token");
            return DecodeScript(raw,displayString,client100,maximumCharacters,npcSeparatorString:rawString);
        }

        private static string DecodeScript(byte[] raw, Func<int, string> resolveString, bool client100,int maximumCharacters=int.MaxValue,Func<int,string> mapNameString=null,Func<int,string> npcSeparatorString=null)
        {
            var sb = new StringBuilder(Math.Min(raw.Length,maximumCharacters));
            void Append(string value)
            {
                if(value.Length>maximumCharacters-sb.Length)throw new InvalidDataException("PVF catalog text exceeds decoded character budget");
                sb.Append(value);
            }
            string currentTag="";
            bool npcVisibility=false;
            var lineCount = raw.Length / 5;
            for (var i = 0; i < lineCount; i++)
            {
                var off = i * 5;
                var tokenType = raw[off];
                var value = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(off + 1));
                switch (tokenType)
                {
                    case 0: Append(value.ToString(CultureInfo.InvariantCulture));Append(" "); break;
                    case 2: Append(BitConverter.Int32BitsToSingle(value).ToString(client100 ? "R" : "0.00", CultureInfo.InvariantCulture));Append(" "); break;
                    case 3:
                        currentTag=resolveString(value);
                        if(currentTag=="[npc visibility]")npcVisibility=true;
                        else if(currentTag=="[/npc visibility]")npcVisibility=false;
                        Append("\n");Append(currentTag);Append("\n"); break;
                    case 5: Append("\n{5=``}"); break;
                    case 6: Append("`");Append(currentTag=="[map name]"&&mapNameString is not null?mapNameString(value):resolveString(value));Append("` "); break;
                    case 7:
                        // This type can carry more than list punctuation. Resolve only
                        // the literal comma inside quest NPC targets; preserve all
                        // other markers so their consumers continue to reject them.
                        if(npcSeparatorString is not null&&npcVisibility&&currentTag=="[npc]"&&npcSeparatorString(value)==",")
                            Append(", ");
                        else Append("\n{7=``}");
                        break;
                    case 8 when client100: Append("`");Append(currentTag=="[map name]"&&mapNameString is not null?mapNameString(value):resolveString(value));Append("` "); break;
                }
            }
            return sb.ToString();
        }

        public static byte[] DecryptProtectedCore(string key, byte[] buf, uint magic)
        {
            if (magic is 0x269EC3u or 0x269EC9u)
            {
                if (buf == null) return null;
                var decoded = (byte[])buf.Clone();
                if (magic == 0x269EC3u) NativePvf100.PvfDecryptor.DecryptProtected(key, decoded);
                else NativePvf100.PvfDecryptor.DecryptPString(key, decoded);
                return decoded;
            }
            if (string.IsNullOrEmpty(key) || buf == null || buf.Length < 4 || key.Length < 4) return buf;
            var work = new byte[buf.Length];
            Buffer.BlockCopy(buf, 0, work, 0, buf.Length);
            uint w0 = key[0], w1 = key[1], w2 = key[2], w3 = key[3];
            uint seed = unchecked(0x339E9711u * w0 + 0x393u * (w3 + 0x393u * (w2 + 0x393u * w1)));
            var size = work.Length;
            var quadCount = size >> 2;
            var tail = size - (quadCount << 2);
            for (var i = 0; i < quadCount; i++)
            {
                var t1 = unchecked(0x343FDu * seed + magic);
                seed = unchecked(0x343FDu * t1 + magic);
                var xorKey = unchecked((t1 & 0xFFFF0000u) + (seed >> 16));
                var off = i << 2;
                var v = BinaryPrimitives.ReadUInt32LittleEndian(work.AsSpan(off)) ^ xorKey;
                BinaryPrimitives.WriteUInt32LittleEndian(work.AsSpan(off), v);
            }
            if (tail > 0)
            {
                var t1 = unchecked(0x343FDu * seed + magic);
                var t2 = unchecked(0x343FDu * t1 + magic);
                var finalKey = unchecked((t1 & 0xFFFF0000u) + (t2 >> 16));
                var kb = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(kb, finalKey);
                var start = size - tail;
                for (var i = 0; i < tail; i++) work[start + i] ^= kb[i];
            }
            return work;
        }

        public static byte[] DecryptPString(string key, byte[] buf) => DecryptProtectedCore(key, buf, 0x269EC9);

        private static byte[] Inflate(byte[] data)
        {
            using var input = new MemoryStream(data, false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }

        private static string ReadCString(byte[] buf, int start)
        {
            if (buf == null || start < 0 || start >= buf.Length) return "";
            var end = Array.IndexOf(buf, (byte)0, start);
            if (end < 0) return "";
            return DecodeByteText(buf.AsSpan(start, end - start));
        }

        private static string ReadUtf16(byte[] buf, int start)
        {
            if (buf == null || start < 0 || start >= buf.Length) return "";
            var end = start;
            while (end + 1 < buf.Length) { if (buf[end] == 0 && buf[end + 1] == 0) break; end += 2; }
            if (end <= start) return "";
            return Encoding.Unicode.GetString(buf, start, end - start);
        }

        private static string ReadUtf16(MemoryMappedViewAccessor view, long length, int start)
        {
            if (view == null || start < 0 || start + 1L >= length) return "";
            const int InitialChunk = 256;
            long available = length - start;
            int toRead = (int)Math.Min(InitialChunk, available & ~1L);
            if (toRead < 2) return "";
            byte[] rented = ArrayPool<byte>.Shared.Rent(toRead);
            try
            {
                int read = view.ReadArray(start, rented, 0, toRead) & ~1;
                if (read < 2) return "";
                int nullAt = FindUtf16Null(rented, 0, read);
                if (nullAt >= 0)
                    return nullAt == 0 ? "" : Encoding.Unicode.GetString(rented, 0, nullAt);

                int filled = read;
                while (start + (long)filled + 1L < length)
                {
                    int nextChunk = (int)Math.Min(Math.Max(filled, 512), (length - start - filled) & ~1L);
                    if (nextChunk < 2) break;
                    int needed = filled + nextChunk;
                    if (needed > rented.Length)
                    {
                        byte[] grown = ArrayPool<byte>.Shared.Rent(needed);
                        Buffer.BlockCopy(rented, 0, grown, 0, filled);
                        ArrayPool<byte>.Shared.Return(rented);
                        rented = grown;
                    }
                    int more = view.ReadArray(start + filled, rented, filled, nextChunk) & ~1;
                    if (more < 2) break;
                    int found = FindUtf16Null(rented, filled, more);
                    if (found >= 0)
                        return Encoding.Unicode.GetString(rented, 0, found);
                    filled += more;
                }
                return Encoding.Unicode.GetString(rented, 0, filled);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        private static int FindUtf16Null(byte[] buf, int offset, int count)
        {
            int end = offset + (count & ~1);
            for (int i = offset; i < end; i += 2)
            {
                if (buf[i] == 0 && buf[i + 1] == 0)
                    return i;
            }
            return -1;
        }

        private static readonly Encoding Gb18030 = CreateGb18030();
        private static readonly UTF8Encoding StrictUtf8 = new(false,true);

        private static Encoding CreateGb18030()
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding("gb18030"); }
            catch { return null; }
        }

        public static string DecodeByteText(ReadOnlySpan<byte> raw)
        {
            if (raw.Length == 0) return "";
            try { return StrictUtf8.GetString(raw); }
            catch { }
            if (Gb18030 != null) { try { return Gb18030.GetString(raw); } catch { } }
            return Encoding.Latin1.GetString(raw);
        }

        public static string DecodeByteText(byte[] raw) => raw == null ? "" : DecodeByteText(raw.AsSpan());

        public static string NormalizePath(string value)
        {
            value = (value ?? "").Replace('\\', '/').Trim();
            // Archive names are paths, not linguistic text. A culture comparison
            // can ignore characters and unnecessarily enters native collation.
            while (value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith('/'))
                value = value.StartsWith("./", StringComparison.Ordinal) ? value[2..] : value[1..];
            if (value.Length == 0) return "";
            // Most archive paths are already canonical. Preserve literal separator
            // semantics while avoiding a list and one string per component.
            if(value is not ("." or "..") && !value.EndsWith('/') &&
                !value.Contains("//",StringComparison.Ordinal) && !value.Contains("/./",StringComparison.Ordinal) &&
                !value.Contains("/../",StringComparison.Ordinal) && !value.EndsWith("/.",StringComparison.Ordinal) &&
                !value.EndsWith("/..",StringComparison.Ordinal))return value;
            var parts = new List<string>();
            // Avoid the runtime's params-array Split path here.  The large
            // protected archive can contain malformed/unterminated name
            // entries; on the deployed runtime that overload can throw while
            // it is scanning a separator.  A bounded IndexOf loop preserves
            // the same path semantics and lets invalid entries be skipped by
            // the caller without taking the host down during PVF discovery.
            var start = 0;
            while (start <= value.Length)
            {
                var slash = value.IndexOf('/', start);
                var end = slash < 0 ? value.Length : slash;
                var part = value[start..end];
                if (part.Length != 0 && part != ".")
                {
                    if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                    else parts.Add(part);
                }
                if (slash < 0) break;
                start = slash + 1;
            }
            return string.Join('/', parts);
        }

        public static string PathKey(string value) => NormalizePath(value).ToLowerInvariant();

        private void ResetFile()
        {
            // Provider leases have ended and all registered chunk loads have
            // drained before immutable metadata or the handle is released.
            _pathIndex.Clear();
            _pathCollisions.Clear();
            IsIndexCacheLoaded = false;
            _items = Array.Empty<PvfEntry>();
            _groupEnd = Array.Empty<int>();
            _strA = Array.Empty<byte>();
            _strW = Array.Empty<byte>();
            var strWView = _strWView;
            _strWView = null;
            _strWLength = 0;
            if (strWView != null) { try { strWView.Dispose(); } catch { } }
            var strWMmap = _strWMmap;
            _strWMmap = null;
            if (strWMmap != null) { try { strWMmap.Dispose(); } catch { } }
            _bodyOffset = 0;
            _isClient100 = false;
            _segmentedEnvelope?.Dispose();
            _segmentedEnvelope = null;
            FileCount = 0;
            GroupCount = 0;
            HashSize = 0;
            NameSize = 0;
            Format = "unknown";
            if (_handle != null) { try { _handle.Dispose(); } catch { } _handle = null; }
            _fileLength = 0;
            _sourceLastWriteUtcTicks = 0;
        }

        public void Dispose()
        {
            lock (_loadSync)
            {
                if (_disposed) return;
                _disposed = true;
                while (_loading) Monitor.Wait(_loadSync);
            }
            _chunkCache.Dispose();
            ResetFile();
            GC.SuppressFinalize(this);
        }
    }
}

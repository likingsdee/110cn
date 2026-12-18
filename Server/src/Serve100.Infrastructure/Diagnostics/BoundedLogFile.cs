// This file is also loaded by Windows PowerShell 5 Add-Type. Keep it standalone and C# 5 compatible.
#if NET
// Legacy APIs below are checked for existing paths before use; C# 5 cannot express nullable annotations.
#pragma warning disable CS8600, CS8602, CS8604, CS8618, CS8625
#endif
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Serve100.Infrastructure.Diagnostics
{
    /// <summary>One writer per owned log pool. Quotas include current files, retained generations and
    /// earlier runs of the same source. Complete records are reserved before any bytes are appended.
    /// Ordinary appends use cached lengths; only opening and rotating enumerate the precise pool.</summary>
    public sealed class BoundedLogFile : IDisposable
    {
        public const long TotalQuotaBytes = 4L * 1024 * 1024 * 1024;
        public const long FramesQuotaBytes = 3L * 1024 * 1024 * 1024;
        public const long EventsQuotaBytes = 512L * 1024 * 1024;
        public const long LauncherQuotaBytes = 1L * 1024 * 1024;
        public const int MaximumCatalogEntries = 4096;
        public static readonly TimeSpan DiagnosticRotationInterval = TimeSpan.FromHours(6);
        private readonly object _gate = new object();
        private readonly string _root, _current, _pool;
        private readonly long _quota;
        private readonly bool _standalone, _housekeeping;
        private readonly TimeSpan _rotationInterval;
        private readonly Func<DateTime> _utcNow;
        private readonly FileStream _lease;
        private FileStream _output;
        private readonly List<RetainedFile> _files = new List<RetainedFile>();
        private long _total, _currentLength, _identityLength;
        private DateTime _rotationStartedUtc;
        private bool _disposed, _unfinishedTail;
        private static readonly Regex Generation = new Regex(@"\.\d{20}-[0-9a-f]{32}\.retained$", RegexOptions.CultureInvariant);
        private static readonly StringComparison PathComparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        private sealed class RetainedFile
        {
            internal readonly string Path;
            internal readonly long Length;
            internal readonly DateTime Time;
            internal RetainedFile(string path, long length, DateTime time) { Path = path; Length = length; Time = time; }
        }

        public static long QuotaBytes(string pool)
        {
            switch (pool)
            {
                case "frames": return FramesQuotaBytes;
                case "events": return EventsQuotaBytes;
                case "packets": return 24L * 1024 * 1024;
                case "stdout": case "stderr": return 8L * 1024 * 1024;
                case "viewer": return 2L * 1024 * 1024;
                case "metadata": return 9L * 1024 * 1024;
                default: throw new ArgumentException("Unknown runtime log pool", "pool");
            }
        }

        public string CurrentPath { get { return _current; } }
        public long LimitBytes { get { return _quota; } }
        public long RetainedBytes { get { lock (_gate) { return _total; } } }

        public BoundedLogFile(string ownedRoot, string currentPath, string pool)
            : this(ownedRoot, currentPath, pool, QuotaBytes(pool)) { }

        /// <summary>A smaller quota is supported for isolated tests; production pool limits cannot be raised.</summary>
        public BoundedLogFile(string ownedRoot, string currentPath, string pool, long quotaBytes)
            : this(ownedRoot, currentPath, pool, quotaBytes, false) { }

        internal BoundedLogFile(string ownedRoot, string currentPath, string pool, long quotaBytes,
            TimeSpan rotationInterval, Func<DateTime> utcNow)
            : this(ownedRoot, currentPath, pool, quotaBytes, false, false, rotationInterval, utcNow) { }

        /// <summary>Isolated frame fixtures may own one JSON-lines file outside the production runtime layout.</summary>
        public static BoundedLogFile OpenStandalone(string path) { return OpenStandalone(path, QuotaBytes("frames")); }
        public static BoundedLogFile OpenStandalone(string path, long quotaBytes)
        {
            string full = Path.GetFullPath(path), directory = Path.GetDirectoryName(full);
            for (DirectoryInfo parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
                if (new[] { "src", "data", "config", ".git" }.Any(delegate(string segment) { return string.Equals(parent.Name, segment, StringComparison.OrdinalIgnoreCase); }))
                    throw new InvalidOperationException("Standalone frame diagnostics cannot write source, data or configuration directories: " + full);
            return new BoundedLogFile(directory, full, "frames", quotaBytes, true);
        }
        private BoundedLogFile(string ownedRoot, string currentPath, string pool, long quotaBytes, bool standalone)
            : this(ownedRoot, currentPath, pool, quotaBytes, standalone, false) { }
        private BoundedLogFile(string ownedRoot, string currentPath, string pool, long quotaBytes, bool standalone, bool housekeeping)
            : this(ownedRoot, currentPath, pool, quotaBytes, standalone, housekeeping, DiagnosticRotationInterval, null) { }
        private BoundedLogFile(string ownedRoot, string currentPath, string pool, long quotaBytes, bool standalone,
            bool housekeeping, TimeSpan rotationInterval, Func<DateTime> utcNow)
        {
            if (quotaBytes < 1 || quotaBytes > QuotaBytes(pool)) throw new ArgumentOutOfRangeException("quotaBytes");
            if (rotationInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException("rotationInterval");
            _utcNow = utcNow ?? new Func<DateTime>(delegate { return DateTime.UtcNow; });
            _rotationInterval = (pool == "frames" || pool == "events") ? rotationInterval : TimeSpan.MaxValue;
            _root = TrimRoot(Path.GetFullPath(ownedRoot)); _current = currentPath.Length == 0 && housekeeping ? "" : Path.GetFullPath(currentPath);
            _pool = pool; _quota = quotaBytes; _standalone = standalone; _housekeeping = housekeeping;
            AssertOwnedPath(_root, _current.Length == 0 ? _root : _current);
            if (!housekeeping || pool == "frames") AssertCurrentPath();
            string leaseDirectory = Path.Combine(_root, "runtime", "logs", ".retention");
            AssertOwnedPath(_root, leaseDirectory); Directory.CreateDirectory(leaseDirectory); AssertOwnedPath(_root, leaseDirectory);
            string leasePath = Path.Combine(leaseDirectory, pool + ".lock"); AssertOwnedPath(_root, leasePath);
            _lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            // Lease files stay empty: their handles, rather than process ids in stale metadata, own the writer.
            try
            {
                if (housekeeping) { RefreshFiles(); Prune(0); return; }
                string directory = Path.GetDirectoryName(_current);
                AssertOwnedPath(_root, directory); Directory.CreateDirectory(directory); AssertOwnedPath(_root, _current);
                RefreshFiles();
                _currentLength = File.Exists(_current) ? new FileInfo(_current).Length : 0;
                // Existing over-limit current files are removed as complete files, never sliced at a byte offset.
                if (_currentLength > _quota) { DeleteKnown(_current); _currentLength = 0; }
                Prune(0);
                if (_currentLength != 0)
                    using (var input = new FileStream(_current, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    { input.Position = input.Length - 1; _unfinishedTail = input.ReadByte() != 10; }
                if (_currentLength == 0) _rotationStartedUtc = _utcNow();
                else
                {
                    try { _rotationStartedUtc = File.GetLastWriteTimeUtc(_current); }
                    catch (IOException) { _rotationStartedUtc = _utcNow(); }
                    catch (UnauthorizedAccessException) { _rotationStartedUtc = _utcNow(); }
                    DateTime now = _utcNow();
                    if (_rotationStartedUtc > now) _rotationStartedUtc = now;
                }
                _output = OpenCurrent();
            }
            catch { _lease.Dispose(); throw; }
        }

        private static string TrimRoot(string value)
        {
            string volume = Path.GetPathRoot(value);
            return value.Length > volume.Length ? value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : value;
        }
        private bool Same(string left, string right) { return string.Equals(left, right, PathComparison); }
        private string Relative(string path) { return path.Substring(_root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/'); }
        private void AssertCurrentPath()
        {
            string relative = Relative(_current);
            bool valid = _pool == "frames" && (_standalone ? !relative.Contains("/") && string.Equals(Path.GetExtension(_current), ".jsonl", StringComparison.OrdinalIgnoreCase)
                    : Regex.IsMatch(relative, @"^runtime/logs/[^/]+\.jsonl$", RegexOptions.CultureInvariant))
                || _pool == "events" && Regex.IsMatch(relative, @"^runtime/logs/server/[0-9a-f]{32}/events\.jsonl$", RegexOptions.CultureInvariant)
                || (_pool == "packets" || _pool == "viewer") && Regex.IsMatch(relative, @"^runtime/logs/captures/[0-9a-f]{32}/" + _pool + @"\.log$", RegexOptions.CultureInvariant)
                || _pool == "stdout" && relative == "runtime/local-server.stdout.log"
                || _pool == "stderr" && relative == "runtime/local-server.stderr.log";
            if (!valid) throw new InvalidOperationException("Unexpected current file for runtime log pool " + _pool + ": " + _current);
        }
        private FileStream OpenCurrent()
        {
            AssertOwnedPath(_root, _current);
            return new FileStream(_current, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete, 8192);
        }
        private bool IsGenerationOf(string path, string original)
        {
            return path.StartsWith(original + ".", PathComparison) && Generation.IsMatch(path.Substring(original.Length));
        }
        private void AddCandidate(string path)
        {
            AssertOwnedPath(_root, path);
            var file = new FileInfo(path);
            if (!file.Exists) return;
            if (_files.Count >= MaximumCatalogEntries) throw new IOException("Runtime log retention catalog exceeds its bounded file capacity");
            _files.Add(new RetainedFile(path, file.Length, file.LastWriteTimeUtc)); _total = checked(_total + file.Length);
        }
        private void CollectSeries(string original)
        {
            AssertOwnedPath(_root, original);
            if (File.Exists(original)) AddCandidate(original);
            string directory = Path.GetDirectoryName(original);
            if (!Directory.Exists(directory)) return;
            AssertOwnedPath(_root, directory);
            foreach (string path in Directory.EnumerateFiles(directory, Path.GetFileName(original) + ".*.retained", SearchOption.TopDirectoryOnly))
                if (IsGenerationOf(path, original)) AddCandidate(path);
        }
        private void RefreshFiles()
        {
            _files.Clear(); _total = 0; _identityLength = 0;
            if (_pool == "events" || _pool == "packets" || _pool == "viewer")
            {
                string directory = Path.Combine(_root, "runtime", "logs", _pool == "events" ? "server" : "captures");
                AssertOwnedPath(_root, directory);
                if (Directory.Exists(directory))
                    foreach (string run in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (!Regex.IsMatch(Path.GetFileName(run), @"^[0-9a-f]{32}$", RegexOptions.CultureInvariant)) continue;
                        AssertOwnedPath(_root, run);
                        CollectSeries(Path.Combine(run, _pool == "events" ? "events.jsonl" : _pool + ".log"));
                        if (_pool != "events") continue;
                        string identity = Path.Combine(run, "run.json"); if (File.Exists(identity)) AddCandidate(identity);
                        foreach (string fatal in Directory.EnumerateFiles(run, "fatal-*.json", SearchOption.TopDirectoryOnly))
                            if (Regex.IsMatch(Path.GetFileName(fatal), @"^fatal-\d{8}T\d{13}-[0-9a-f]{32}\.json$", RegexOptions.CultureInvariant)) AddCandidate(fatal);
                    }
            }
            else if (_pool == "frames" && !_standalone)
            {
                string directory = Path.GetDirectoryName(_current);
                AssertOwnedPath(_root, directory);
                if (Directory.Exists(directory))
                {
                    foreach (string original in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly)) CollectSeries(original);
                    // A retired current file can leave a retained generation behind after old-run pruning.
                    foreach (string path in Directory.EnumerateFiles(directory, "*.jsonl.*.retained", SearchOption.TopDirectoryOnly))
                    {
                        string original = Generation.Replace(path, "");
                        if (!Generation.IsMatch(path) || File.Exists(original)) continue;
                        AddCandidate(path);
                    }
                }
            }
            else CollectSeries(_housekeeping ? Path.Combine(_root, "runtime", "local-server." + _pool + ".log") : _current);
            _files.Sort(delegate(RetainedFile left, RetainedFile right)
            { int time = left.Time.CompareTo(right.Time); return time != 0 ? time : string.CompareOrdinal(left.Path, right.Path); });
            if (_pool == "events" && _current.Length != 0)
            {
                string identityPath = Path.Combine(Path.GetDirectoryName(_current), "run.json");
                RetainedFile identity = _files.Find(delegate(RetainedFile file) { return Same(file.Path, identityPath); });
                _identityLength = identity == null ? 0 : identity.Length;
            }
        }
        private void DeleteKnown(string path)
        {
            AssertOwnedPath(_root, path);
            RetainedFile file = _files.Find(delegate(RetainedFile candidate) { return Same(candidate.Path, path); });
            if (file == null) throw new IOException("Runtime log was not accounted before retention: " + path);
            // Do not follow a junction/symlink replaced since enumeration.
            File.Delete(path); _total -= file.Length; _files.Remove(file);
        }
        private void Prune(long reservation)
        {
            while (_total > _quota - reservation)
            {
                string identity = !_housekeeping && _pool == "events" ? Path.Combine(Path.GetDirectoryName(_current), "run.json") : "";
                RetainedFile oldest = _files.Find(delegate(RetainedFile file) { return _housekeeping || !Same(file.Path, _current) && !Same(file.Path, identity); });
                if (oldest == null) throw new IOException("Runtime log pool cannot reserve a complete record: " + _pool);
                DeleteKnown(oldest.Path);
            }
        }
        private void Rotate()
        {
            _output.Flush(); _output.Dispose();
            AssertOwnedPath(_root, _current);
            foreach (RetainedFile file in _files.ToArray()) if (IsGenerationOf(file.Path, _current)) DeleteKnown(file.Path);
            string archive = _current + "." + DateTime.UtcNow.Ticks.ToString("D20", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".retained";
            AssertOwnedPath(_root, archive); File.Move(_current, archive);
            _currentLength = 0; _unfinishedTail = false; _rotationStartedUtc = _utcNow();
            // Refresh sees the just-flushed current generation and metadata written by this same owner.
            RefreshFiles(); _output = OpenCurrent();
        }
        private bool RotationDue()
        {
            if (_rotationInterval == TimeSpan.MaxValue || _currentLength == 0) return false;
            return _utcNow() - _rotationStartedUtc >= _rotationInterval;
        }
        private void EnsureOpen()
        { if (_disposed) throw new ObjectDisposedException("BoundedLogFile"); if (_housekeeping) throw new InvalidOperationException("A retention maintenance lease cannot append records"); }
        public void AppendRecord(byte[] record)
        {
            if (record == null) throw new ArgumentNullException("record");
            if (record.Length == 0 || record[record.Length - 1] != 10) throw new ArgumentException("A log record must end at a complete LF line boundary", "record");
            if (record.LongLength > _quota) throw new IOException("Complete runtime log record exceeds the " + _pool + " pool limit (" + _quota + " bytes); the record was not truncated or written");
            lock (_gate)
            {
                EnsureOpen();
                // Leave room for the preceding event generation. Filling the
                // entire pool would make the next small append prune it all.
                long rotationLimit = _pool == "events" || _rotationInterval == TimeSpan.MaxValue ? _quota / 2 : _quota;
                if (_currentLength != 0 && (_unfinishedTail || RotationDue() ||
                    _currentLength > rotationLimit - record.LongLength ||
                    _currentLength + _identityLength > _quota - record.LongLength)) Rotate();
                // Aggregate pressure may come from older runs. Prune them before
                // deleting this source's previous generation through a rotation.
                Prune(record.LongLength);
                _output.Write(record, 0, record.Length); _currentLength += record.LongLength; _total += record.LongLength;
            }
        }
        public void Flush() { lock (_gate) { EnsureOpen(); _output.Flush(); } }

        /// <summary>Events identity/emergency evidence shares the events pool, bypasses the queue and flushes to disk.</summary>
        public void WriteNewFile(string path, byte[] content)
        {
            if (content == null) throw new ArgumentNullException("content");
            path = Path.GetFullPath(path); AssertOwnedPath(_root, path);
            string relative = Relative(path);
            if (_pool != "events" || !Regex.IsMatch(relative, @"^runtime/logs/server/[0-9a-f]{32}/(run\.json|fatal-\d{8}T\d{13}-[0-9a-f]{32}\.json)$", RegexOptions.CultureInvariant))
                throw new InvalidOperationException("Unexpected evidence file for runtime log pool: " + path);
            if (content.LongLength > _quota) throw new IOException("Complete runtime evidence file exceeds the events pool limit; the file was not truncated or written");
            lock (_gate)
            {
                EnsureOpen();
                if (File.Exists(path)) throw new IOException("Runtime diagnostic identity already exists: " + path);
                _output.Flush(); RefreshFiles();
                string identityPath = Path.Combine(Path.GetDirectoryName(_current), "run.json");
                long protectedLength = _currentLength + _identityLength;
                // Only retire the current file when protected bytes themselves
                // prevent a full evidence write, or its time interval is due.
                if ((protectedLength > _quota - content.LongLength || RotationDue()) && _currentLength != 0) Rotate();
                Prune(content.LongLength);
                if (_files.Count >= MaximumCatalogEntries) throw new IOException("Runtime log retention catalog cannot reserve another evidence file");
                AssertOwnedPath(_root, path);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete))
                { output.Write(content, 0, content.Length); output.Flush(true); }
                _files.Add(new RetainedFile(path, content.LongLength, DateTime.UtcNow)); _total += content.LongLength;
                if (Same(path, identityPath)) _identityLength = content.LongLength;
                _files.Sort(delegate(RetainedFile left, RetainedFile right) { return left.Time.CompareTo(right.Time); });
            }
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return; _disposed = true;
                try { if (!_housekeeping) _output.Dispose(); } finally { _lease.Dispose(); }
            }
        }

        /// <summary>Small metadata writers share a short lease across processes. JSON replacement
        /// reserves the temporary file as well as the old file, and active receipts can be protected.
        /// Append accepts one complete text record and rotates whole files at record boundaries.</summary>
        public static void WriteMetadata(string ownedRoot, string path, byte[] content, bool append, string[] protectedPaths)
        { WriteMetadata(ownedRoot, path, content, append, protectedPaths, QuotaBytes("metadata")); }

        public static void WriteMetadata(string ownedRoot, string path, byte[] content, bool append, string[] protectedPaths, long quotaBytes)
        {
            if (content == null) throw new ArgumentNullException("content");
            if (quotaBytes < 1 || quotaBytes > QuotaBytes("metadata")) throw new ArgumentOutOfRangeException("quotaBytes");
            if (content.LongLength > quotaBytes) throw new IOException("Complete runtime metadata exceeds its pool limit; no bytes were written or truncated");
            if (append && (content.Length == 0 || content[content.Length - 1] != 10))
                throw new ArgumentException("An appended metadata record must end at a complete LF line boundary", "content");
            string root = TrimRoot(Path.GetFullPath(ownedRoot)); path = Path.GetFullPath(path);
            AssertOwnedPath(root, path);
            if (!IsMetadata(root, path)) throw new InvalidOperationException("Unexpected runtime metadata file: " + path);
            var protect = new HashSet<string>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            protect.Add(path);
            if (protectedPaths != null)
                foreach (string entry in protectedPaths) { string full = Path.GetFullPath(entry); AssertOwnedPath(root, full); protect.Add(full); }
            string leaseDirectory = Path.Combine(root, "runtime", "logs", ".retention");
            AssertOwnedPath(root, leaseDirectory); Directory.CreateDirectory(leaseDirectory); AssertOwnedPath(root, leaseDirectory);
            string leasePath = Path.Combine(leaseDirectory, "metadata.lock"); AssertOwnedPath(root, leasePath);
            using (FileStream lease = AcquireMetadataLease(leasePath))
            {
                string directory = Path.GetDirectoryName(path); AssertOwnedPath(root, directory);
                Directory.CreateDirectory(directory); AssertOwnedPath(root, path);
                var files = MetadataFiles(root); long total = files.Sum(delegate(RetainedFile file) { return file.Length; });
                long current = File.Exists(path) ? new FileInfo(path).Length : 0;
                bool unfinishedTail = false;
                if (append && current != 0)
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    { input.Position = input.Length - 1; unfinishedTail = input.ReadByte() != 10; }
                if (append && current != 0 && (unfinishedTail || current > quotaBytes / 2 - content.LongLength))
                {
                    foreach (RetainedFile old in files.ToArray())
                        if (IsStaticGenerationOf(old.Path, path)) { MetadataDelete(root, files, old); total -= old.Length; }
                    string archive = path + "." + DateTime.UtcNow.Ticks.ToString("D20", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".retained";
                    AssertOwnedPath(root, path); AssertOwnedPath(root, archive); File.Move(path, archive);
                    files = MetadataFiles(root); total = files.Sum(delegate(RetainedFile file) { return file.Length; }); current = 0;
                }
                while (total > quotaBytes - content.LongLength)
                {
                    RetainedFile oldest = files.Find(delegate(RetainedFile candidate) { return !protect.Contains(candidate.Path); });
                    if (oldest == null) throw new IOException("Runtime metadata pool cannot reserve a complete write without removing active receipts");
                    MetadataDelete(root, files, oldest); total -= oldest.Length;
                }
                AssertOwnedPath(root, path);
                if (append)
                {
                    using (var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete, 8192))
                    { output.Write(content, 0, content.Length); output.Flush(); }
                    return;
                }
                string pending = path + ".pending-" + Guid.NewGuid().ToString("N"); AssertOwnedPath(root, pending);
                try
                {
                    using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete))
                    { output.Write(content, 0, content.Length); output.Flush(true); }
                    AssertOwnedPath(root, path); AssertOwnedPath(root, pending);
                    if (File.Exists(path)) File.Replace(pending, path, null); else File.Move(pending, path);
                }
                finally
                {
                    AssertOwnedPath(root, pending); if (File.Exists(pending)) File.Delete(pending);
                }
            }
        }
        private static FileStream AcquireMetadataLease(string path)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1); }
                catch (IOException) { if (DateTime.UtcNow >= deadline) throw; Thread.Sleep(10); }
            }
        }
        private static bool IsStaticGenerationOf(string path, string original)
        { return path.StartsWith(original + ".", PathComparison) && Generation.IsMatch(path.Substring(original.Length)); }
        private static bool IsMetadata(string root, string path)
        {
            string relative = path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
            relative = Generation.Replace(relative, "");
            relative = Regex.Replace(relative, @"\.pending-[0-9a-f]{32}$", "", RegexOptions.CultureInvariant);
            return Regex.IsMatch(relative, @"^runtime/logs/captures/[0-9a-f]{32}/(session|status)\.json$", RegexOptions.CultureInvariant)
                || Regex.IsMatch(relative, @"^runtime/diagnostics/sessions/[0-9a-f]{32}/([A-Za-z0-9_.-]+\.jsonl?|archived-launcher-before-start\.log)$", RegexOptions.CultureInvariant)
                || relative == "runtime/local-run.json";
        }
        private static List<RetainedFile> MetadataFiles(string root)
        {
            var files = new List<RetainedFile>();
            foreach (string branch in new[] { "logs/captures", "diagnostics/sessions" })
            {
                string directory = Path.GetFullPath(Path.Combine(root, "runtime", branch)); AssertOwnedPath(root, directory);
                if (!Directory.Exists(directory)) continue;
                foreach (string run in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    if (!Regex.IsMatch(Path.GetFileName(run), @"^[0-9a-f]{32}$", RegexOptions.CultureInvariant)) continue;
                    AssertOwnedPath(root, run);
                    foreach (string path in Directory.EnumerateFiles(run, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (!IsMetadata(root, path)) continue; AssertOwnedPath(root, path);
                        var file = new FileInfo(path); AddMetadataCandidate(files, file);
                    }
                }
            }
            foreach (string leaf in new[] { "runtime/local-run.json" })
            {
                string path = Path.GetFullPath(Path.Combine(root, leaf)); AssertOwnedPath(root, path); string directory = Path.GetDirectoryName(path);
                if (!Directory.Exists(directory)) continue;
                foreach (string filePath in Directory.EnumerateFiles(directory, Path.GetFileName(path) + "*", SearchOption.TopDirectoryOnly))
                {
                    if (!IsMetadata(root, filePath)) continue; AssertOwnedPath(root, filePath);
                    var file = new FileInfo(filePath); AddMetadataCandidate(files, file);
                }
            }
            files.Sort(delegate(RetainedFile left, RetainedFile right)
            { int time = left.Time.CompareTo(right.Time); return time != 0 ? time : string.CompareOrdinal(left.Path, right.Path); });
            return files;
        }
        private static void MetadataDelete(string root, List<RetainedFile> files, RetainedFile file)
        { AssertOwnedPath(root, file.Path); File.Delete(file.Path); files.Remove(file); }
        private static void AddMetadataCandidate(List<RetainedFile> files, FileInfo file)
        {
            if (files.Count >= MaximumCatalogEntries) throw new IOException("Runtime metadata retention catalog exceeds its bounded file capacity");
            files.Add(new RetainedFile(file.FullName, file.Length, file.LastWriteTimeUtc));
        }

        /// <summary>Startup history maintenance runs after the caller has stopped and verified all
        /// owned producers. Sources disabled for the next run still share their historical quotas.
        /// This method opens only ownership leases and existing log files, never synthetic current paths.</summary>
        public static void MaintainRuntimeHistory(string ownedRoot, string framePath, string[] protectedPaths)
        { MaintainRuntimeHistory(ownedRoot, framePath, protectedPaths, 0); }
        /// <summary>Quota scale divisor is for isolated fixtures only and may only lower production limits.</summary>
        public static void MaintainRuntimeHistory(string ownedRoot, string framePath, string[] protectedPaths, int quotaScaleDivisor)
        {
            if (quotaScaleDivisor < 0) throw new ArgumentOutOfRangeException("quotaScaleDivisor");
            int divisor = quotaScaleDivisor == 0 ? 1 : quotaScaleDivisor;
            string root = TrimRoot(Path.GetFullPath(ownedRoot)); AssertOwnedPath(root, root);
            string frames = Path.GetFullPath(framePath);
            foreach (string pool in new[] { "frames", "events", "packets", "stdout", "stderr", "viewer" })
                using (var maintenance = new BoundedLogFile(root, pool == "frames" ? frames : "", pool, Math.Max(1, QuotaBytes(pool) / divisor), false, true)) { }
            string leaseDirectory = Path.Combine(root, "runtime", "logs", ".retention");
            string leasePath = Path.Combine(leaseDirectory, "metadata.lock"); AssertOwnedPath(root, leasePath);
            using (var lease = AcquireMetadataLease(leasePath))
            {
                var files = MetadataFiles(root); long total = files.Sum(delegate(RetainedFile file) { return file.Length; });
                var protect = new HashSet<string>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                protect.Add(Path.GetFullPath(Path.Combine(root, "runtime", "local-run.json")));
                if (protectedPaths != null)
                    foreach (string path in protectedPaths) { string full = Path.GetFullPath(path); AssertOwnedPath(root, full); protect.Add(full); }
                long quota = Math.Max(1, QuotaBytes("metadata") / divisor);
                while (total > quota)
                {
                    RetainedFile oldest = files.Find(delegate(RetainedFile file) { return !protect.Contains(file.Path); });
                    if (oldest == null) throw new IOException("Runtime history metadata exceeds its quota while active receipts remain protected");
                    MetadataDelete(root, files, oldest); total -= oldest.Length;
                }
            }
            string launcher = Path.GetFullPath(Path.Combine(root, "runtime", "client-launch", "runtime", "logs", "client-launcher-latest.log"));
            AssertOwnedPath(root, launcher);
            if (File.Exists(launcher))
                using (var exclusive = new FileStream(launcher, FileMode.Open, FileAccess.Read, FileShare.Delete))
                    if (exclusive.Length > Math.Max(1, LauncherQuotaBytes / divisor))
                    { AssertOwnedPath(root, launcher); File.Delete(launcher); }
        }

        public static void AssertOwnedPath(string ownedRoot, string path)
        {
            string root = TrimRoot(Path.GetFullPath(ownedRoot)), full = Path.GetFullPath(path);
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? root : root + Path.DirectorySeparatorChar;
            if (!string.Equals(full, root, PathComparison) && !full.StartsWith(prefix, PathComparison))
                throw new InvalidOperationException("Runtime log path is outside its owned root: " + full);
            for (DirectoryInfo parent = new DirectoryInfo(root); parent != null; parent = parent.Parent) RejectReparse(parent.FullName);
            string current = root;
            string relative = full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            { current = Path.Combine(current, part); RejectReparse(current); }
        }
        private static void RejectReparse(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Reparse points are not supported in runtime log paths: " + path);
        }
    }
}

using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Durable delivery intents, not a second player-asset store. Only the normal game owner grants assets.</summary>
public sealed class LocalGmMailOutbox(string root, Guid databaseId = default)
{
    public sealed record Entry(LocalGmMailGrantCommand Intent, string State, DateTimeOffset Created, string ResourceHash,
        string? Result = null, Guid DatabaseId = default);
    private readonly string directory = databaseId == Guid.Empty
        ? Path.Combine(Path.GetFullPath(root), "runtime", "gm-mail-outbox")
        : Path.Combine(Path.GetFullPath(root), "runtime", "gm-mail-outbox", databaseId.ToString("N"));
    private readonly object sync = new();
    private readonly Dictionary<Guid, Entry> queuedIndex = new();
    private readonly HashSet<Guid> terminalIndex = new();
    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
    private static void Validate(LocalGmMailGrantCommand intent)
    {
        if (intent.OperationId == Guid.Empty || !LocalAccountIdentity.IsValid(intent.Account) || intent.Character == 0
            || (!intent.IsGoldOnly && (intent.TemplateId == 0 || intent.Count is 0 or > 1_000_000))
            || string.IsNullOrWhiteSpace(intent.Reason)
            || intent.Reason.Length > 256 || intent.Reason.Any(char.IsControl)) throw new InvalidDataException("Invalid mail intent");
        if (intent.QualityPercent > 100 || intent.Reinforcement > 31 || intent.Forge > 8 || intent.AmplificationType > 4
            || (intent.AmplificationType == 0 ? intent.AmplificationValue != 0 : intent.AmplificationValue == 0))
            throw new InvalidDataException("Invalid mail craft or quality attributes");
        if (intent.Weiyang is { } custom)
        {
            if (intent.Count > 100 || custom.State is null) throw new InvalidDataException("Invalid bounded custom mail intent");
            bool ended = false;
            foreach (var option in new[] { custom.State.First, custom.State.Second, custom.State.Third, custom.State.Fourth })
            {
                if (option is null) { ended = true; continue; }
                if (ended || option.Value == 0 || option.MountingId > 3
                    || !LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId, out _)
                    || (option.MountingId == 0 ? option.Value is < -128 or > 127 : option.Value is < 1 or > 255))
                    throw new InvalidDataException("Invalid custom mail option shape");
            }
            if (custom.State.First is null) throw new InvalidDataException("Custom mail options are absent");
        }
    }
    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        return new(Path.Combine(directory, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }
    public Entry? Read(Guid id)
    {
        string path = FilePath(id);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16384) throw new InvalidDataException("Mail intent exceeds size limit");
        var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path)) ?? throw new InvalidDataException("Mail intent is absent");
        Validate(entry.Intent);
        if (entry.ResourceHash is not { Length: 64 } || !entry.ResourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Mail resource identity is absent");
        if (entry.Intent.OperationId != id) throw new InvalidDataException("Mail intent identity differs");
        if (entry.DatabaseId != databaseId) throw new InvalidDataException("Mail intent belongs to a different database.");
        return entry;
    }
    public Entry Enqueue(LocalGmMailGrantCommand intent, string resourceHash)
    {
        Validate(intent);
        if (resourceHash.Length != 64 || !resourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException("Mail resource identity is absent");
        lock (sync)
        {
            using var lease = Lock();
            if (Read(intent.OperationId) is { } existing)
            {
                if (existing.Intent != intent || existing.ResourceHash != resourceHash) throw new InvalidDataException("Mail operation conflicts with its saved intent");
                TrackLocked(existing);
                return existing;
            }
            SyncPendingLocked();
            if (queuedIndex.Count >= 1000) throw new InvalidDataException("离线待投递邮件已达 1000 封，请先上线处理。");
            var entry = new Entry(intent, "Queued", DateTimeOffset.UtcNow, resourceHash, DatabaseId: databaseId);
            Save(entry, overwrite: false);
            TrackLocked(entry);
            return entry;
        }
    }
    internal Entry EnqueueReviewed(LocalGmMailGrantCommand intent, string resourceHash)
    {
        if (databaseId == Guid.Empty)
            throw new InvalidDataException("A reviewed mail stage requires a target database scope.");
        for (string? part = directory; part is not null; part = Path.GetDirectoryName(part))
            RequireOrdinaryPath(part, directoryExpected: true);
        RequireOrdinaryPath(Path.Combine(directory, "writer.lock"), directoryExpected: false);
        RequireOrdinaryPath(FilePath(intent.OperationId), directoryExpected: false);
        return Enqueue(intent, resourceHash);
    }
    private static void RequireOrdinaryPath(string path, bool directoryExpected)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            ((attributes & FileAttributes.Directory) != 0) != directoryExpected)
            throw new InvalidDataException("A reviewed mail stage requires regular target outbox paths.");
    }
    public IEnumerable<Entry> Pending()
    {
        lock (sync)
        {
            SyncPendingLocked();
            return queuedIndex.Values.ToArray();
        }
    }
    public void Complete(LocalGmMailGrantCommand intent, string state, string result)
    {
        lock (sync)
        {
            using var lease = Lock();
            var previous = Read(intent.OperationId);
            if (previous is null) return;
            if (previous.Intent != intent) throw new InvalidDataException("Mail operation conflicts with its saved intent");
            var updated = previous with { State = state, Result = result };
            Save(updated, overwrite: true);
            TrackLocked(updated);
        }
    }
    private void TrackLocked(Entry entry)
    {
        if (entry.State == "Queued")
        {
            terminalIndex.Remove(entry.Intent.OperationId);
            queuedIndex[entry.Intent.OperationId] = entry;
        }
        else
        {
            queuedIndex.Remove(entry.Intent.OperationId);
            terminalIndex.Add(entry.Intent.OperationId);
        }
    }
    private void SyncPendingLocked()
    {
        if (!Directory.Exists(directory))
        {
            queuedIndex.Clear();
            terminalIndex.Clear();
            return;
        }
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
            if (terminalIndex.Contains(id) || queuedIndex.ContainsKey(id)) continue;
            if (Read(id) is { } entry) TrackLocked(entry);
        }
    }
    private void Save(Entry entry, bool overwrite)
    {
        string path = FilePath(entry.Intent.OperationId), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { owned = true; output.Write(bytes); output.Flush(true); }
            File.Move(temporary, path, overwrite);
        }
        finally { if (owned) File.Delete(temporary); }
    }
}

using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Bounded durable wallet intents. Asset balances and receipts remain owned by the normal game owner.</summary>
public sealed class LocalGmWalletOutbox(string root, Guid databaseId = default)
{
    public sealed record Entry(LocalGmWalletGrantCommand Intent, string State, DateTimeOffset Created,
        string? Result = null, Guid DatabaseId = default);
    private const int MaximumFileBytes = 16 * 1024;
    private readonly string directory = databaseId == Guid.Empty
        ? Path.Combine(Path.GetFullPath(root), "runtime", "gm-wallet-outbox")
        : Path.Combine(Path.GetFullPath(root), "runtime", "gm-wallet-outbox", databaseId.ToString("N"));
    private readonly object sync = new();
    private readonly Dictionary<Guid, Entry> queuedIndex = new();
    private readonly HashSet<Guid> terminalIndex = new();
    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
    public static void Validate(LocalGmWalletGrantCommand intent)
    {
        Span<byte> bytes = stackalloc byte[16]; intent.OperationId.TryWriteBytes(bytes);
        if (!LocalAccountIdentity.IsValid(intent.Account) || intent.Character == 0
            || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != intent.Character || bytes[2] != 0x57 || bytes[3] != 0x31
            || intent.CeraAmount is < 0 or > int.MaxValue || intent.GoldAmount is < 0 or > int.MaxValue
            || intent.CeraAmount == 0 && intent.GoldAmount == 0 || string.IsNullOrWhiteSpace(intent.Reason)
            || intent.Reason.Length > 256 || intent.Reason.Any(char.IsControl))
            throw new InvalidDataException("Invalid bounded wallet intent or character-bound operation identity");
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
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > MaximumFileBytes) throw new InvalidDataException("Wallet intent exceeds size limit");
        var entry = JsonSerializer.Deserialize<Entry>(input) ?? throw new InvalidDataException("Wallet intent is absent");
        Validate(entry.Intent);
        if (entry.Intent.OperationId != id || entry.DatabaseId != databaseId)
            throw new InvalidDataException("Wallet intent identity or database scope differs");
        if (entry.State is not ("Queued" or "Delivered" or "Rejected") || entry.State != "Queued" && entry.Result is null)
            throw new InvalidDataException("Wallet intent state or terminal result is invalid");
        return entry;
    }
    public Entry Enqueue(LocalGmWalletGrantCommand intent)
    {
        Validate(intent);
        lock (sync)
        {
            using var lease = Lock();
            if (Read(intent.OperationId) is { } previous)
            {
                if (previous.Intent != intent) throw new InvalidDataException("Wallet operation conflicts with its saved intent");
                TrackLocked(previous);
                return previous;
            }
            SyncPendingLocked();
            if (queuedIndex.Count >= 1000) throw new InvalidDataException("Pending wallet intent limit is 1000");
            var entry = new Entry(intent, "Queued", DateTimeOffset.UtcNow, DatabaseId: databaseId);
            Save(entry, false);
            TrackLocked(entry);
            return entry;
        }
    }
    public IEnumerable<Entry> Pending()
    {
        lock (sync)
        {
            SyncPendingLocked();
            return queuedIndex.Values.ToArray();
        }
    }
    public void Complete(LocalGmWalletGrantCommand intent, string state, string result)
    {
        if (state is not ("Delivered" or "Rejected")) throw new InvalidDataException("Invalid terminal wallet state");
        lock (sync)
        {
            using var lease = Lock();
            var previous = Read(intent.OperationId) ?? throw new InvalidDataException("Wallet intent is absent");
            if (previous.Intent != intent) throw new InvalidDataException("Wallet operation conflicts with its saved intent");
            if (previous.State != "Queued")
            {
                if (previous.State != state || previous.Result != result) throw new InvalidDataException("Wallet terminal result conflicts");
                TrackLocked(previous);
                return;
            }
            var updated = previous with { State = state, Result = result };
            Save(updated, true);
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
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("Wallet intent exceeds size limit");
        string path = FilePath(entry.Intent.OperationId), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { owned = true; output.Write(bytes); output.Flush(true); }
            File.Move(temporary, path, overwrite);
        }
        finally { if (owned) File.Delete(temporary); }
    }
}

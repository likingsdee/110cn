using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.LegacySqliteImport;

internal sealed class SourceFieldMap(Encoding textEncoding, IFoundationCapture? capture = null, ISnapshotCapture? snapshot = null)
{
    internal sealed record Column(string Name, string StorageClass, bool Required, int KeyOrdinal);
    internal sealed record Text(byte[] Utf8, string? Decoded = null)
    {
        internal string Value => Decoded ?? SourceSnapshotPlanner.StrictUtf8.GetString(Utf8);
    }
    private readonly HashSet<long> _characters = [];
    private readonly HashSet<long> _receiptCharacters = [];
    private readonly ISourceAssetFacts _assetFacts = snapshot?.AssetFacts ?? new MemorySourceAssetFacts();
    private long? _selected;
    private long? _petSerialNext;
    private bool _hasLocalAccount;

    internal SourceTablePlan Scan(SqliteConnection db, SqliteTransaction read, string table, CancellationToken token)
    {
        Column[] columns = ReadColumns(db, read, table);
        Column[] keys = columns.Where(column => column.KeyOrdinal != 0).OrderBy(column => column.KeyOrdinal).ToArray();
        if (keys.Length == 0)
            throw new InvalidDataException($"Published source table {table} has no primary key.");
        var indexes = columns.Select((column, index) => (column.Name, Index: index))
            .ToDictionary(column => column.Name, column => column.Index, StringComparer.Ordinal);
        int[] keyIndexes = keys.Select(key => indexes[key.Name]).ToArray();
        var captured = snapshot?.PrepareTable(db, read, table, columns, keyIndexes);

        using var query = db.CreateCommand();
        query.Transaction = read;
        string fields = string.Join(',', columns.Select(column =>
        {
            string name = Quote(column.Name);
            return $"typeof({name}), CASE WHEN typeof({name})='text' THEN CAST({name} AS BLOB) ELSE {name} END";
        }));
        string order = string.Join(',', keys.Select(key => Quote(key.Name) + " COLLATE BINARY"));
        query.CommandText = $"SELECT {fields} FROM {Quote(table)} ORDER BY {order}";
        using var rows = query.ExecuteReader();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Format v1 frames column/row boundaries and each typed value. The
        // source SQLite primary-key ordering and UTF-8 value bytes are explicit.
        HashBytes(digest, 4, SourceSnapshotPlanner.StrictUtf8.GetBytes(table));
        foreach (var column in columns)
        {
            HashBytes(digest, 4, SourceSnapshotPlanner.StrictUtf8.GetBytes(column.Name));
            HashInteger(digest, 5, column.KeyOrdinal);
        }
        long count = 0;
        var values = new object?[columns.Length];
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            count = checked(count + 1);
            for (int index = 0; index < columns.Length; index++)
                values[index] = ReadField(rows, index * 2, columns[index], table, count);
            Observe(table, indexes, values);
            if (captured is not null)
                snapshot!.AddRow(captured, values, token);

            digest.AppendData([0x10]);
            foreach (int key in keyIndexes)
                HashField(digest, values[key]);
            digest.AppendData([0x11]);
            foreach (object? value in values)
                HashField(digest, value);
        }
        return new(table, count, Convert.ToHexString(digest.GetHashAndReset()));
    }

    private object? ReadField(SqliteDataReader row, int ordinal, Column column, string table, long index)
    {
        string storage = row.GetString(ordinal);
        if (storage == "null" && !column.Required)
            return null;
        if (storage != column.StorageClass)
            throw new InvalidDataException($"{table}.{column.Name} at ordered row {index} requires {column.StorageClass}, found {storage}.");
        if (storage == "integer")
            return row.GetInt64(ordinal + 1);
        byte[] bytes = row.GetFieldValue<byte[]>(ordinal + 1);
        if (storage == "blob")
            return bytes;
        try
        {
            if (ReferenceEquals(textEncoding, SourceSnapshotPlanner.StrictUtf8))
            {
                // Large receipt fields are validated and hashed as bytes.
                // Only facts that need text materialize the decoded string.
                _ = textEncoding.GetCharCount(bytes);
                return new Text(bytes);
            }
            string text = textEncoding.GetString(bytes);
            return new Text(SourceSnapshotPlanner.StrictUtf8.GetBytes(text), text);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException($"{table}.{column.Name} at ordered row {index} has invalid source text encoding.", error);
        }
    }

    private static Column[] ReadColumns(SqliteConnection db, SqliteTransaction read, string table)
    {
        using var query = db.CreateCommand();
        query.Transaction = read;
        query.CommandText = "SELECT name,type,\"notnull\",pk,hidden FROM pragma_table_xinfo($table) ORDER BY cid";
        query.Parameters.AddWithValue("$table", table);
        using var rows = query.ExecuteReader();
        var columns = new List<Column>();
        while (rows.Read())
        {
            string name = rows.GetString(0);
            string type = rows.GetString(1).ToLowerInvariant();
            int key = rows.GetInt32(3);
            // The published source uses UNIQUE NOT NULL rather than PRIMARY
            // KEY for these two GUID columns. They are the target row keys.
            if (name == "instance_id" && table is "local_item_assets" or "local_weapon_assets")
                key = 1;
            if (type is not ("integer" or "text" or "blob") || rows.GetInt32(4) != 0)
                throw new InvalidDataException($"{table}.{name} has an unsupported published column type.");
            columns.Add(new(name, type, rows.GetInt32(2) != 0 || key != 0, key));
        }
        return columns.ToArray();
    }

    private void Observe(string table, IReadOnlyDictionary<string, int> indexes, object?[] values)
    {
        object? Field(string name) => values[indexes[name]];
        string String(string name) => ((Text)Field(name)!).Value;
        long Number(string name) => (long)Field(name)!;
        switch (table)
        {
            case "foundation_state" when capture is not null:
                capture.Add(((Text)Field("key")!).Utf8, ((Text)Field("value")!).Utf8);
                break;
            case "local_entry_accounts":
                if (_hasLocalAccount || String("account") != "local" || Number("cera") > int.MaxValue)
                    throw new InvalidDataException("The local account identity or wallet is invalid.");
                _hasLocalAccount = true;
                _selected = (long?)Field("selected_id");
                if (Field("owner") is Text owner && !Guid.TryParseExact(owner.Value, "N", out _))
                    throw new InvalidDataException("The local owner lease identity is invalid.");
                break;
            case "local_entry_characters":
                _characters.Add(Number("id"));
                string name = String("name");
                if (!LocalEntryRules.ValidName(name) || LocalEntryRules.NameKey(name) != String("name_key"))
                    throw new InvalidDataException("A character name or its persisted name key is invalid.");
                int returnFields = new[] { "return_town", "return_area", "return_x", "return_y", "return_direction" }
                    .Count(field => Field(field) is not null);
                if (returnFields is not (0 or 5))
                    throw new InvalidDataException("A character return point is incomplete.");
                ObserveGameplay(String("stats_json"), String("gameplay_json"), Number("job"), Number("level"));
                break;
            case "local_character_receipts":
                _receiptCharacters.Add(Number("character_id"));
                break;
            case "local_asset_sequences":
                if (_petSerialNext is not null || String("name") != "pet_serial" || Number("next") is < 1 or > 4294967296)
                    throw new InvalidDataException("The pet serial high water is invalid.");
                _petSerialNext = Number("next");
                break;
            case "local_weapon_assets":
            case "local_item_assets":
                long location = Number("location");
                if (location == 255)
                    throw new InvalidDataException("The snapshot contains a committed staging position 255.");
                if (location is 12 or 44 or 45 && !_assetFacts.AddPosition(location, Number("slot")))
                    throw new InvalidDataException("An account asset position is duplicated across tables.");
                goto case "local_shared_material_assets";
            case "local_shared_material_assets":
                if (!Guid.TryParseExact(String("instance_id"), "N", out Guid uid))
                    throw new InvalidDataException("A relational asset UID is malformed.");
                AddIdentity(uid, physical: true);
                break;
            case "local_fate_exchange_purchases":
                try
                {
                    var grants = JsonSerializer.Deserialize<LocalAssetGrantResult[]>(String("receipt_grants_json"))
                        ?? throw new InvalidDataException("Fate exchange grant history is absent.");
                    foreach (var grant in grants)
                        _assetFacts.AddFateGrant(grant?.InstanceId ?? throw new InvalidDataException("A Fate exchange grant is absent."));
                }
                catch (JsonException error) { throw new InvalidDataException("Fate exchange grant history is malformed.", error); }
                break;
            case "local_name_reservations":
                if (((Text)Field("name_key")!).Utf8.Length > 120)
                    throw new InvalidDataException("A name reservation exceeds the target name key width.");
                break;
            case "test_counter_state":
                if (Number("id") is < 0 or > uint.MaxValue || Number("last_delta") is < int.MinValue or > int.MaxValue ||
                    !Guid.TryParseExact(String("owner"), "N", out _))
                    throw new InvalidDataException("A counter identity, increment or owner lease is invalid.");
                break;
            case "test_counter_commits":
                if (Number("counter_id") is < 0 or > uint.MaxValue || Number("delta") is < int.MinValue or > int.MaxValue)
                    throw new InvalidDataException("A counter receipt identity or increment is invalid.");
                break;
        }
    }

    private void ObserveGameplay(string stats, string gameplay, long job, long level)
    {
        try
        {
            if (JsonSerializer.Deserialize<LocalCharacterStats>(stats)?.Values is null)
                throw new InvalidDataException("A character stats aggregate is absent.");
            var profile = gameplay == "{}" ? LocalGameplayProfile.Empty : JsonSerializer.Deserialize<LocalGameplayProfile>(gameplay)
                ?? throw new InvalidDataException("A character gameplay aggregate is absent.");
            foreach (var reserved in profile.ReservedAssets())
                AddIdentity(reserved.InstanceId);
            LocalSpecialAssetsRules.Validate(profile.SpecialAssets);
            foreach (var asset in profile.SpecialAssets.Items)
            {
                AddIdentity(asset.InstanceId);
                AddIdentity(LocalSpecialAssetsRules.DetailIdentity(asset));
                if (asset.Pet is { } pet && !_assetFacts.AddPetSerial(pet.NativeSerial))
                    throw new InvalidDataException("A native pet serial is duplicated across characters.");
                if (asset.Location == 3 && (asset.Template.MinimumLevel > level || (asset.Template.UsableJobs & (1 << (int)job)) == 0))
                    throw new InvalidDataException("A saved special asset does not match its wearer.");
            }
            foreach (var transfer in profile.Mailbox.ClaimTransfers.Values
                .Where(transfer => transfer.Targets.All(target => target.InstanceId != transfer.Source.InstanceId)))
                AddIdentity(transfer.Source.InstanceId);
            foreach (var import in profile.SharedMaterialImports.Values.Where(import => import.Source.InstanceId != import.Target))
                AddIdentity(import.Source.InstanceId);
        }
        catch (Exception error) when (error is JsonException or NullReferenceException)
        {
            throw new InvalidDataException("A character gameplay or stats aggregate is malformed.", error);
        }
    }

    private void AddIdentity(Guid uid, bool physical = false)
    {
        if (!_assetFacts.AddUid(uid, physical))
            throw new InvalidDataException("An asset UID is empty or duplicated across owners.");
    }

    internal LocalEntrySourcePlan FinishLocalEntry(SqliteConnection db, SqliteTransaction read)
    {
        if (!_hasLocalAccount || (_selected is long id && !_characters.Contains(id)))
            throw new InvalidDataException("The local account or its selected character is absent.");
        if (!_receiptCharacters.SetEquals(_characters))
            throw new InvalidDataException("A character receipt row is missing or has no owner.");
        long maxId = _characters.Count == 0 ? 0 : _characters.Max();
        using var query = db.CreateCommand();
        query.Transaction = read;
        query.CommandText = "SELECT name,seq FROM sqlite_sequence";
        using var rows = query.ExecuteReader();
        if (!rows.Read() || rows.GetValue(0) is not string name || name != "local_entry_characters" ||
            rows.GetValue(1) is not long highWater || highWater < maxId || highWater > ushort.MaxValue || rows.Read())
            throw new InvalidDataException("The character ID high water is absent, duplicated or invalid.");
        long nextPet = _petSerialNext ?? throw new InvalidDataException("The pet serial high water is absent.");
        var assets = _assetFacts.Finish();
        return new(highWater, maxId, nextPet, assets.MaxPetSerial, assets.Uids, assets.Positions);
    }

    internal static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static void HashField(IncrementalHash digest, object? value)
    {
        switch (value)
        {
            case null: digest.AppendData([0]); break;
            case long number: HashInteger(digest, 1, number); break;
            case Text text: HashBytes(digest, 2, text.Utf8); break;
            case byte[] bytes: HashBytes(digest, 3, bytes); break;
            default: throw new InvalidDataException("An unexpected field type reached the source digest.");
        }
    }

    private static void HashInteger(IncrementalHash digest, byte tag, long value)
    {
        Span<byte> frame = stackalloc byte[9];
        frame[0] = tag;
        BinaryPrimitives.WriteInt64LittleEndian(frame[1..], value);
        digest.AppendData(frame);
    }

    private static void HashBytes(IncrementalHash digest, byte tag, byte[] bytes)
    {
        HashInteger(digest, tag, bytes.Length);
        digest.AppendData(bytes);
    }
}

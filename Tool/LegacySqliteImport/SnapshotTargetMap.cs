using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal static partial class SnapshotTargetMap
{
    // v35 keeps its mailbox in gameplay_json. A sealed import has no facts in
    // these later tables. Keep their absence out of the published batch digest.
    internal static readonly string[] EmptyTargetTables =
    [
        MySqlSchemaDefinition.ReceiptArchive.Name, MySqlSchemaDefinition.QuickChat.Name,
        MySqlSchemaDefinition.Adventure.Name, MySqlSchemaDefinition.GuildApplications.Name,
        MySqlSchemaDefinition.MailboxRows.Name, "local_raid_bidding_auctions", "local_raid_bidding_credits"
    ];

    private static readonly string[] InsertOrder =
    [
        "foundation_key_buckets", "foundation_state",
        "test_counter_state", "test_counter_commits", "test_adjustment_state",
        // Business-row triggers can remember identities while importing. Seed
        // the permanent registry first, including identities retired in history.
        "local_asset_uid_registry",
        "local_entry_accounts", "local_entry_characters", "local_character_id_sequence", "local_character_receipts",
        "local_character_receipt_appends", "local_character_receipt_archives",
        "local_asset_sequences", "local_account_premium", "local_account_character_services", "local_account_battle_pass",
        "local_account_quick_chat", "local_account_adventure",
        "local_cash_purchases", "local_name_reservations", "local_fate_exchange_purchases",
        "local_weapon_assets", "local_item_assets", "local_shared_material_assets",
        "local_asset_position_registry",
        "local_guilds", "local_guild_members", "local_guild_applications", "local_guild_cargo_state", "local_guild_cargo_items", "local_guild_services", "local_guild_progress", "local_guild_progress_receipts",
        "local_raid_attempts", "local_raid_phase_reward_credits", "local_raid_completions",
        "local_raid_reward_entitlements", "local_raid_shared_currency_credits", "local_raid_bidding_auctions", "local_raid_bidding_credits", "local_rental_balance"
    ];

    internal static ImportTable[] Full(SnapshotImportSource source, CancellationToken token)
    {
        var tables = new Dictionary<string, ImportTable>(source.Tables, StringComparer.Ordinal);
        var foundation = tables["foundation_state"];
        int key = foundation.ColumnIndex("key"), value = foundation.ColumnIndex("value");
        foreach (var mapped in Foundation(foundation.Rows.Select(row => new FoundationSourceRow((byte[])row[key]!, (byte[])row[value]!))))
            tables[mapped.Name] = mapped;

        if (source.Plan.LocalEntry is { } local)
        {
            byte[] account = "local"u8.ToArray();
            var highWater = CharacterHighWater();
            highWater.Rows.Add([account, local.CharacterIdHighWater]);
            tables.Add(highWater.Name, highWater);
            var appends = ReceiptAppends();
            tables.Add(appends.Name, appends);
            tables["local_weapon_assets"] = WithAccountSlot(tables["local_weapon_assets"], item: false);
            tables["local_item_assets"] = WithAccountSlot(tables["local_item_assets"], item: true);
            var assetIds = new HashSet<Guid>(source.AssetIds);
            IncludeReceiptIdentities(tables["local_character_receipts"], assetIds, token);
            var uids = AssetUidRegistry();
            uids.Rows.AddRange(assetIds.Select(id => new object?[] { id.ToByteArray(bigEndian: true) }));
            tables.Add(uids.Name, uids);
            var positions = AssetPositionRegistry();
            positions.Rows.AddRange(source.SharedPositions.Select(position => new object?[] { account, position.Location, position.Slot }));
            tables.Add(positions.Name, positions);
            foreach(var table in EmptyAccountAndGuildTables())tables.TryAdd(table.Name,table);
            foreach(var table in EmptyRaidTables())tables.TryAdd(table.Name,table);
        }

        var ordered = OrderTables(tables.Keys, source.Plan.Modules).Select(name => tables[name]).ToArray();
        foreach (var table in ordered)
        {
            token.ThrowIfCancellationRequested();
            table.SortByKey();
        }
        return ordered;
    }

    // The supported SQLite catalog has none of these newer target facts. They
    // still receive explicit empty ledgers; a captured table takes precedence.
    // The schema owner initializes the mandatory guild sequence.
    internal static ImportTable[] EmptyAccountAndGuildTables()=>
    [
        new("local_character_receipt_archives",
            [new("character_id",ImportField.Integer), new("archive_no",ImportField.Integer), new("created_at",ImportField.Integer), new("block_count",ImportField.Integer), new("payload_sha256",ImportField.Bytes), new("payload_gzip",ImportField.Bytes)],[0,1],[]),
        new("local_account_quick_chat",
            [new("account",ImportField.Bytes), new("block0",ImportField.Bytes), new("block1",ImportField.Bytes)],[0],[]),
        new("local_account_adventure",
            [new("account",ImportField.Bytes), new("name_key",ImportField.Bytes), new("state_json",ImportField.Bytes)],[0],[]),
        new("local_guilds",
            [new("id",ImportField.Integer), new("name",ImportField.Unicode), new("name_key",ImportField.Bytes), new("master_id",ImportField.Integer), new("mark",ImportField.Integer), new("created",ImportField.Integer)],[0],[]),
        new("local_guild_members",
            [new("character_id",ImportField.Integer), new("guild_id",ImportField.Integer), new("grade",ImportField.Integer)],[0],[]),
        new("local_guild_applications",
            [new("character_id",ImportField.Integer), new("guild_id",ImportField.Integer), new("request_id",ImportField.Bytes), new("message",ImportField.Unicode), new("created",ImportField.Integer)],[0],[]),
        new("local_guild_cargo_state",
            [new("guild_id",ImportField.Integer), new("revision",ImportField.Integer), new("capacity",ImportField.Integer)],[0],[]),
        new("local_guild_cargo_items",
            [new("uid",ImportField.Bytes), new("guild_id",ImportField.Integer), new("slot",ImportField.Integer), new("item_json",ImportField.Bytes)],[0],[]),
        new("local_guild_services",
            [new("guild_id",ImportField.Integer), new("revision",ImportField.Integer), new("notice",ImportField.Unicode), new("memos_json",ImportField.Bytes)],[0],[]),
        new("local_guild_progress",
            [new("guild_id",ImportField.Integer), new("revision",ImportField.Integer), new("state_json",ImportField.Bytes)],[0],[]),
        new("local_guild_progress_receipts",
            [new("guild_id",ImportField.Integer), new("source_key",ImportField.Bytes), new("character_id",ImportField.Integer), new("created",ImportField.Integer), new("input_json",ImportField.Bytes), new("result_json",ImportField.Bytes)],[0, 1],[]),
        new("local_rental_balance",
            [new("account",ImportField.Bytes), new("points",ImportField.Integer)],[0],[]),
    ];

    internal static string[] OrderTables(IEnumerable<string> tables, IReadOnlyList<SourceModulePlan> modules)
    {
        var expected = modules.SelectMany(module => MySqlSchemaDefinition.ForModule(module.Name))
            // Triggers maintain receipt generations and the identity locator;
            // the schema owner initializes the guild sequence.
            .Where(table => table.Name != MySqlSchemaMigrations.ReceiptGenerationTable &&
                table.Name != MySqlSchemaDefinition.AssetIdentityLookup.Name && table.Name != "local_guild_state" &&
                table.Name != MySqlSchemaDefinition.RaidCharacterIdentities.Name)
            .Select(table => table.Name).Except(EmptyTargetTables, StringComparer.Ordinal)
            .Except(MySqlSchemaDefinition.AuctionIndexTables.Select(table => table.Name),StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var actual = tables.ToHashSet(StringComparer.Ordinal);
        var ordered = InsertOrder.Where(actual.Contains).ToArray();
        if (!expected.SetEquals(actual) || ordered.Length != actual.Count)
            throw new InvalidDataException("The source table map does not cover the published MySQL modules exactly. " +
                $"Missing [{string.Join(',',expected.Except(actual))}], unexpected [{string.Join(',',actual.Except(expected))}], unordered [{string.Join(',',actual.Except(ordered))}].");
        return ordered;
    }

    internal static ImportTable SourceTable(string table, SourceFieldMap.Column[] columns, int[] keys) =>
        new(table, columns.Select(column => new ImportColumn(column.Name,
            column.StorageClass == "integer" ? ImportField.Integer :
            table == "local_entry_characters" && column.Name == "name" ? ImportField.Unicode : ImportField.Bytes)).ToArray(), keys, []);

    internal static ImportTable[] Foundation(IEnumerable<FoundationSourceRow> source)
    {
        var buckets = FoundationBuckets();
        var state = FoundationState();
        foreach (var bucket in source.GroupBy(row => Convert.ToHexString(SHA256.HashData(row.Key)), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            byte[] hash = Convert.FromHexString(bucket.Key);
            buckets.Rows.Add([hash]);
            long ordinal = 0;
            var ordered = bucket.OrderBy(row => row.Key, Comparer<byte[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right)));
            foreach (var row in ordered)
                state.Rows.Add([hash, ++ordinal, row.Key, row.Value]);
        }
        return [buckets, state];
    }

    internal static ImportTable FoundationBuckets() =>
        new("foundation_key_buckets", [new("key_hash", ImportField.Bytes)], [0], []);

    internal static ImportTable FoundationState() => new("foundation_state",
        [new("key_hash", ImportField.Bytes), new("ordinal", ImportField.Integer),
            new("key", ImportField.Bytes), new("value", ImportField.Bytes)], [0, 1], []);

    internal static ImportTable CharacterHighWater() => new("local_character_id_sequence",
        [new("account", ImportField.Bytes), new("high_water", ImportField.Integer)], [0], []);

    internal static ImportTable ReceiptAppends() => new("local_character_receipt_appends",
        [new("character_id", ImportField.Integer), new("append_no", ImportField.Integer), new("receipts_json", ImportField.Bytes)], [0, 1], []);

    internal static ImportTable AssetUidRegistry() => new("local_asset_uid_registry", [new("uid", ImportField.Bytes)], [0], []);

    internal static ImportTable AssetPositionRegistry() => new("local_asset_position_registry",
        [new("account", ImportField.Bytes), new("location", ImportField.Integer), new("slot", ImportField.Integer)], [0, 1, 2], []);

    internal static ImportTable AddAccountSlotColumn(ImportTable table) =>
        table with { Columns = [.. table.Columns, new("account_slot", ImportField.Integer, Generated: true)] };

    internal static object?[] AddAccountSlot(object?[] row, int location, int slot, bool item)
    {
        long place = (long)row[location]!;
        bool shared = place == 12 || item && place is 44 or 45;
        return [.. row, shared ? row[slot] : null];
    }

    private static ImportTable WithAccountSlot(ImportTable source, bool item)
    {
        int location = source.ColumnIndex("location"), slot = source.ColumnIndex("slot");
        return AddAccountSlotColumn(source) with
        {
            Rows = source.Rows.Select(row => AddAccountSlot(row, location, slot, item)).ToList()
        };
    }

    private static void IncludeReceiptIdentities(ImportTable receipts, HashSet<Guid> assetIds, CancellationToken token)
    {
        int json = receipts.ColumnIndex("receipts_json");
        foreach (var row in receipts.Rows)
            VisitReceiptIdentities((byte[])row[json]!, id => assetIds.Add(id), token);
    }

    internal static void VisitReceiptIdentities(byte[] bytes, Action<Guid> add, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var history = JsonSerializer.Deserialize<ImmutableDictionary<string, LocalRewardReceipt>>(bytes)
                ?? throw new InvalidDataException("Saved permanent receipt history is absent.");
            foreach (var (key, receipt) in history)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(key) || receipt is null || receipt.Key != key ||
                    receipt.Input is null || receipt.Result is null || receipt.Grants.IsDefault)
                    throw new InvalidDataException("A saved permanent receipt is malformed.");
                foreach (var grant in receipt.Grants)
                    Remember(grant?.InstanceId ?? Guid.Empty);
                if (receipt.SpecialGrants.IsDefault)
                    continue;
                foreach (var grant in receipt.SpecialGrants)
                {
                    if (grant is null)
                        throw new InvalidDataException("A saved special receipt grant is absent.");
                    Remember(grant.InstanceId);
                    Remember(LocalSpecialAssetsRules.DetailIdentity(grant));
                }
            }
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Saved permanent receipt history cannot be read.", error);
        }

        void Remember(Guid id)
        {
            if (id == Guid.Empty)
                throw new InvalidDataException("A historical receipt asset UID is empty.");
            // A previously granted or merged instance can occur in several
            // historical receipts and still have only one current owner.
            add(id);
        }
    }
}

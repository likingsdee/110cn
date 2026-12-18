using System.Collections.Immutable;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;
using Serve100.Tests;

internal static class SnapshotImportTests
{
    private static readonly string[] Modules = ["foundation", "counter", "adjustment", "local-entry"];
    private const int CanonicalTables = 35;

    internal static Task RoundtripAsync() => RoundtripAsync(batched: false);

    internal static Task RoundtripBatchesAsync() => RoundtripAsync(batched: true);

    internal static async Task VerifyDerivedBatchesAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        using var legacy = await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(31, marked: true);
        string originalSha256 = Hash(legacy.Source);
        var upgraded = await SourceWorkCopyUpgrade.UpgradeAsync(legacy.Source, originalSha256, legacy.Destination, token);
        string normalizedSha256 = upgraded.Plan.SourceSha256;
        Check(originalSha256 != normalizedSha256, "Published upgrade did not produce a distinct normalized seal");

        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(target.Factory, ["foundation", "local-entry"], token);
        using var different = await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(31, marked: true);
        different.Execute(different.Source, "UPDATE local_entry_accounts SET cera=988 WHERE account='local'");
        string differentSha256 = Hash(different.Source);
        await Reject(async () => await SnapshotBatchImport.ImportAsync(legacy.Destination, normalizedSha256, differentSha256,
            target.Factory, state.DatabaseId, token, different.Source), "differs from the reproduced");
        await using (var db = await target.Factory.OpenAsync(token))
            Check(await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token) == state,
                "Unrelated original seal changed the prepared target");
        var imported = await SnapshotBatchImport.ImportAsync(legacy.Destination, normalizedSha256, originalSha256,
            target.Factory, state.DatabaseId, token, legacy.Source);
        await Reject(async () => await Verify(null, originalSha256), "distinct original");
        await Reject(async () => await Verify(legacy.Source, normalizedSha256), "SHA-256");
        await Reject(async () => await Verify(different.Source, differentSha256), "differs from the reproduced");

        var proof = await Verify(legacy.Source, originalSha256);
        Check(proof.Lineage == "ReproducedUpgrade" && proof.OriginalSha256 == originalSha256 &&
            proof.NormalizedSha256 == normalizedSha256 && proof.MigrationId == imported.MigrationId &&
            proof.Batches == imported.Batches && proof.ServerUuid == target.Factory.ServerUuid &&
            proof.DatabaseId == state.DatabaseId, "Verification did not bind the proven original and normalized seals");
        Check(proof == await Verify(legacy.Source, originalSha256), "Reproduced upgrade verification was not deterministic");
        Check(Hash(legacy.Source) == originalSha256 && Hash(legacy.Destination) == normalizedSha256,
            "Read-only verification changed an input seal");

        Task<SnapshotBatchVerificationReport> Verify(string? originalPath, string sha256) =>
            SnapshotBatchImport.VerifyAsync(legacy.Destination, normalizedSha256, sha256, target.Factory, state.DatabaseId,
                token, originalPath);

        static async Task Reject(Func<Task> action, string reason)
        {
            try { await action(); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Expected derivation rejection containing {reason}");
        }

        static string Hash(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
    }

    private sealed record FullMapSeed(string Gameplay, string Receipts, string Weapon, string[] Uids);

    private static FullMapSeed SeedFullMap(Fixture source, bool batched)
    {
        const string weapon = "01AB456789ABCDEF1032547698BADCFE";
        const string item = "02ab456789abcdef1032547698badcfe";
        const string shared = "03ab456789abcdef1032547698badcfe";
        const string collection = "09ab456789abcdef1032547698badcfe";
        const string common = "0aab456789abcdef1032547698badcfe";
        const string bag = "0bab456789abcdef1032547698badcfe";
        var pet = new LocalSpecialAsset(Guid.ParseExact("04ab456789abcdef1032547698badcfe", "N"),
            new(3010, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, new string('A', 64)),
            7, 0, new(0, 0), ImmutableArray.CreateRange(new byte[153]),
            Pet: new(Guid.ParseExact("05ab456789abcdef1032547698badcfe", "N"), 42, "雪", 1, 0, 100, 0, 0, 0, 0, 0));
        Guid fateUid = Guid.ParseExact("06ab456789abcdef1032547698badcfe", "N");
        Guid historyUid = Guid.ParseExact("07ab456789abcdef1032547698badcfe", "N");
        Guid escrowUid = Guid.ParseExact("08ab456789abcdef1032547698badcfe", "N");
        const uint product = 490023504;
        var offerItem = new LocalItemTemplate(product, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
            999, 0, 1, ushort.MaxValue, new string('B', 64));
        var material = new LocalItemTemplate(LocalFateExchangeRules.MaterialId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue,
            int.MaxValue, 0, 1, ushort.MaxValue, new string('C', 64)) { AccountCommonInventory = true };
        var shop = new LocalFateExchangeShop(400001285, 400000197, 38, 1);
        var offer = new LocalFateExchangeOffer(offerItem, material, 300, 0, "2030-11-11 06:00:00");
        var input = new LocalFateExchangeInput(offer, shop, new(1, product, 1, shop.Npc, shop.Shop), "", 1_792_972_800, new string('A', 64));
        var grant = new LocalFateExchangeGrant(offerItem, 1, 300, material);
        var escrow = new LocalItemAsset(escrowUid, offerItem, 1, 0, 65, new(0, 0),
            ImmutableArray.CreateRange(new byte[119]), []);
        var mail = new LocalMail(1, "test-mail", "frozen", "寄件人", "雪", "正文", 0, 1, [new(1, escrow)]);
        var listing=new LocalAuctionListing((7L<<32)|2,1,null,2681725,1,100,1_000_000,100,200);
        var sale=new LocalAuctionSale((7L<<32)|1,0,8,2681725,1,1,80,0,90,new(0,0));
        var profile = LocalGameplayProfile.Empty with
        {
            SpecialAssets = new([pet]),
            Auction = new(3,[listing]) {Market=new([sale],[])},
            Mailbox = new([mail], ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty.Add(mail.DeliveryKey, new("frozen", 1)))
        };
        string gameplay = JsonSerializer.Serialize(profile);
        gameplay = gameplay[..^1] + ""","Future":{"Large":18446744073709551615,"Text":"雪","Text":"峰"}}""";
        string receipts = JsonSerializer.Serialize(ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add("history",
            new("history", "source", "frozen", 8) { Grants = [new(historyUid, product, 0, 65, 1)] }));
        receipts = " " + receipts[..^2] + ""","Unknown":{"U":18446744073709551615,"U":18446744073709551614}}}""" + "\r\n";
        if (batched)
            receipts = receipts[..^5] + ",\"Payload\":\"" + new string('x', 33 * 1024 * 1024) + "\"}}}\r\n";
        source.Execute("""
            INSERT INTO foundation_state VALUES('x'||char(0)||'雪','v'||char(0)||'峰');
            INSERT INTO test_counter_state VALUES(4294967295,-9223372036854775807,1,71,-2147483648,3,'89abcdef0123456789abcdef01234567');
            INSERT INTO test_counter_commits VALUES(4294967295,1,71,-2147483648,-9223372036854775807);
            INSERT INTO test_adjustment_state VALUES(4294967295,-2147483648,1,-9223372036854775807,1);
            UPDATE local_entry_accounts SET owner='abcdef0123456789abcdef0123456789',epoch=12,phase=4,selected_id=7,cera=77,
                asset_revision=8,cargo_capacity=10,game_options=ZEROBLOB(372),hotkeys=X'00FF',cargo_gold=99;
            UPDATE local_entry_characters SET revision=9,gold=1000,coin=11,gameplay_json=$gameplay WHERE id=7;
            UPDATE local_character_receipts SET receipts_json=$receipts WHERE character_id=7;
            UPDATE sqlite_sequence SET seq=321 WHERE name='local_entry_characters';
            UPDATE local_asset_sequences SET next=4294967296 WHERE name='pet_serial';
            INSERT INTO local_account_battle_pass VALUES('local','{}');
            INSERT INTO local_account_character_services VALUES('local',6,600);
            INSERT INTO local_account_premium VALUES('local',84,900);
            INSERT INTO local_cash_purchases VALUES('local',4294967295,199,17);
            INSERT INTO local_name_reservations VALUES('旧名',321,999);
            INSERT INTO local_weapon_assets(instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,
                usable_jobs,resource_hash,location,slot,raw119,detail)
                VALUES($weapon,123,11,0,20,1,65535,REPLACE(HEX(ZEROBLOB(32)),'0','A'),12,1,ZEROBLOB(119),X'00FF80');
            INSERT INTO local_item_assets(instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES($item,$template,1,12,2,'{"QualitySeed":0,"Durability":0}',ZEROBLOB(119),X'FF00'),
                    ($collection,$collectionTemplate,1,44,3,'null',ZEROBLOB(119),X''),
                    ($common,$commonTemplate,2,45,4,'null',ZEROBLOB(119),X'');
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(7,$bag,$template,1,0,65,'null',ZEROBLOB(119),X'');
            INSERT INTO local_shared_material_assets(instance_id,template_json,count,slot,attributes_json,raw119,detail)
                VALUES($shared,'{"TemplateId":3033}',4294967295,363,'null',ZEROBLOB(119),X'');
            INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
                VALUES('local',4171,490023504,0,'',1,321,8,9,'fate-exchange:4171:490023504:0:',$input,$result,$grants);
            """, ("$gameplay", gameplay), ("$receipts", receipts), ("$weapon", weapon), ("$item", item), ("$shared", shared),
            ("$collection", collection), ("$common", common), ("$bag", bag),
            ("$collectionTemplate", JsonSerializer.Serialize(offerItem with { FateCollection = true })),
            ("$commonTemplate", JsonSerializer.Serialize(material)),
            ("$template", JsonSerializer.Serialize(offerItem)), ("$input", JsonSerializer.Serialize(input)),
            ("$result", JsonSerializer.Serialize(grant)),
            ("$grants", JsonSerializer.Serialize(new[] { new LocalAssetGrantResult(fateUid, product, 0, 65, 1) })));
        if (batched)
            source.Execute("""
                WITH RECURSIVE n(revision) AS (SELECT 2 UNION ALL SELECT revision+1 FROM n WHERE revision<4201)
                    INSERT INTO test_counter_commits SELECT 4294967295,revision,71,-2147483648,-1 FROM n;
                """);
        return new(gameplay, receipts, weapon,
            [weapon, item, shared, pet.InstanceId.ToString("N"), pet.Pet!.DetailId.ToString("N"),
                fateUid.ToString("N"), historyUid.ToString("N"), escrowUid.ToString("N"), collection, common, bag]);
    }

    private static async Task RoundtripAsync(bool batched)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(encoding: batched ? "UTF-8" : "UTF-16le", allModules: true);
        var seed = SeedFullMap(source, batched);
        string hash = source.Hash();
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(target.Factory, Modules, token);
        await using var db = await target.Factory.OpenAsync(token);
        string migrationId;
        if (batched)
        {
            await RejectVerification("Validated");
            await Sql("""
                CREATE TRIGGER interrupt_full_batch BEFORE INSERT ON s9a1_import_ledger FOR EACH ROW BEGIN
                    IF NEW.table_name='local_character_receipts' THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic full-map receipt batch fault';
                    END IF;
                END
                """);
            try
            {
                await ImportBatches();
                throw new InvalidOperationException("Receipt batch fault did not interrupt import");
            }
            catch (MySqlException error) when (error.Message.Contains("synthetic full-map receipt batch fault", StringComparison.Ordinal)) { }
            Check(await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token) == prepared,
                "Interrupted full import changed the closed SchemaReady state");
            Check((long)(await Scalar("SELECT COUNT(*) FROM local_entry_characters"))! == 1 &&
                (long)(await Scalar("SELECT COUNT(*) FROM local_character_receipts"))! == 0 &&
                (long)(await Scalar("SELECT COUNT(*) FROM test_counter_commits"))! == 4201,
                "A prior role batch did not persist or the interrupted receipt batch leaked");
            Check(Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM local_auction_active_index"))==1 &&
                Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM local_auction_sale_index"))==1,
                "The interrupted import lost the committed role's auction index");
            await Sql("UPDATE local_entry_characters SET revision=91 WHERE id=7");
            try
            {
                await ImportBatches();
                throw new InvalidOperationException("Changed committed role was accepted");
            }
            catch (InvalidDataException error) when (error.Message.Contains("readback", StringComparison.Ordinal)) { }
            await Sql("UPDATE local_entry_characters SET revision=9 WHERE id=7; DROP TRIGGER interrupt_full_batch");
            var resumed = await ImportBatches();
            Check(!resumed.Replayed && resumed.Tables == CanonicalTables && resumed.SourceRows == 4220 &&
                resumed.Batches > CanonicalTables && resumed.PreviouslyCommittedBatches > 0, "Full import did not resume its exact batches");
            migrationId = resumed.MigrationId;
        }
        else
        {
            var imported = await SnapshotRehearsal.ImportAsync(source.Path, hash, target.Factory, prepared.DatabaseId, token);
            Check(!imported.Replayed && imported.Tables == CanonicalTables && imported.SourceRows == 20, "Full import did not map all source and derived tables");
            migrationId = imported.MigrationId;
        }
        var validated = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
        Check(validated is { Phase: MySqlStoragePhase.Validated, WriteAdmissionOpened: false, WriterGeneration: 0, WriterConnection: null },
            "Full import did not retain the closed admission state");
        Check((long)(await Scalar("SELECT high_water FROM local_character_id_sequence"))! == 321, "Deleted role high water changed");
        Check((long)(await Scalar("SELECT `next` FROM local_asset_sequences"))! == 4294967296L, "Native pet high water changed");
        Check((long)(await Scalar("SELECT COUNT(*) FROM local_asset_uid_registry"))! == 11, "UID registry omitted owned or retired history");
        foreach (string uid in seed.Uids)
            Check((long)(await Scalar("SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=UNHEX(@uid)", uid))! == 1,
                "UID registry byte order differs");
        Check((long)(await Scalar("SELECT COUNT(*) FROM local_asset_position_registry WHERE (location=12 AND slot IN (1,2)) OR (location=44 AND slot=3) OR (location=45 AND slot=4)"))! == 4 &&
            (long)(await Scalar("SELECT COUNT(*) FROM local_asset_position_registry"))! == 4,
            "Shared position registry differs");
        Check((long)(await Scalar("SELECT account_slot FROM local_weapon_assets"))! == 1 &&
            (long)(await Scalar("SELECT COUNT(*) FROM local_item_assets WHERE (location IN (12,44,45) AND account_slot=slot) OR (location=0 AND account_slot IS NULL)"))! == 4,
            "Generated account slots differ");
        Check((string)(await Scalar("SELECT name FROM local_entry_characters"))! == "雪山", "Character name was not stored as Unicode text");
        Check(((byte[])(await Scalar("SELECT gameplay_json FROM local_entry_characters"))!).SequenceEqual(Encoding.UTF8.GetBytes(seed.Gameplay)),
            "Gameplay bytes or unknown fields changed");
        Check(Convert.ToInt64(await Scalar("SELECT unit_price FROM local_auction_active_index WHERE character_id=7"))==100 &&
            Convert.ToInt64(await Scalar("SELECT occurred_at FROM local_auction_sale_index WHERE character_id=7"))==90,
            "The role import did not publish its auction listing and sale in the same batch");
        Check(((byte[])(await Scalar("SELECT receipts_json FROM local_character_receipts"))!).SequenceEqual(Encoding.UTF8.GetBytes(seed.Receipts)),
            "Permanent receipt bytes changed");
        Check((long)(await Scalar("SELECT COUNT(*) FROM local_character_receipts r JOIN local_character_receipt_generations g ON g.character_id=r.character_id WHERE OCTET_LENGTH(g.receipt_generation)=32"))! == 1,
            "Imported receipt history is missing its database-maintained generation seal");
        Check((long)(await Scalar("SELECT COUNT(*) FROM s9a1_import_ledger WHERE table_name='local_character_receipt_generations'"))! == 0,
            "A random derived generation seal changed the source import ledger");
        Check((long)(await Scalar("SELECT COUNT(*) FROM local_asset_identity_lookup"))! > 0 &&
            (long)(await Scalar("SELECT COUNT(*) FROM s9a1_import_ledger WHERE table_name='local_asset_identity_lookup'"))! == 0,
            "The trigger-maintained identity locator was omitted or imported as source facts");
        Check(((byte[])(await Scalar("SELECT instance_id FROM local_weapon_assets"))!).SequenceEqual(Encoding.ASCII.GetBytes(seed.Weapon)),
            "Original UID spelling changed");
        Check((long)(await Scalar("SELECT COUNT(DISTINCT table_name) FROM s9a1_import_ledger"))! == CanonicalTables, "Table ledger omitted a table");
        await Sql("UPDATE local_auction_active_index SET unit_price=101 WHERE character_id=7");
        try
        {
            if(batched)await VerifyBatches();
            else await SnapshotRehearsal.ImportAsync(source.Path,hash,target.Factory,prepared.DatabaseId,token);
            throw new InvalidOperationException("Replay accepted a changed auction index");
        }
        catch(InvalidDataException error) when(error.Message.Contains("Auction index differs",StringComparison.Ordinal)) { }
        Check(Convert.ToInt64(await Scalar("SELECT unit_price FROM local_auction_active_index WHERE character_id=7"))==101,
            "Read-only replay rewrote the index");
        await Sql("UPDATE local_auction_active_index SET unit_price=100 WHERE character_id=7");
        using (var forbid = db.CreateCommand())
        {
            forbid.CommandText = """
                CREATE TRIGGER forbid_full_replay BEFORE UPDATE ON s9a1_storage_state
                    FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replay wrote state';
                """;
            await forbid.ExecuteNonQueryAsync(token);
        }
        if (batched)
        {
            var replay = await ImportBatches();
            Check(replay.Replayed && replay.MigrationId == migrationId && replay.Batches == replay.PreviouslyCommittedBatches,
                "Full-map batch replay did not verify its original seal");
            var verified = await VerifyBatches();
            Check(verified is { Phase: "Validated", WriterGeneration: 0, WriteAdmissionOpened: false } &&
                verified.MigrationId == migrationId && verified.Batches == replay.Batches &&
                verified.LedgerSha256.Length == 64 && verified.NormalizedSha256 == hash &&
                verified.OriginalSha256 == hash && verified.DatabaseId == prepared.DatabaseId,
                "Read-only verification did not bind the exact closed target and source");
            await Sql("UPDATE local_entry_characters SET revision=91 WHERE id=7");
            await RejectVerification("readback");
            await Sql("UPDATE local_entry_characters SET revision=9 WHERE id=7");
            Check(await VerifyBatches() == verified, "Repeated read-only verification changed its proof");
        }
        else
        {
            var replay = await SnapshotRehearsal.ImportAsync(source.Path, hash, target.Factory, prepared.DatabaseId, token);
            Check(replay.Replayed && replay.MigrationId == migrationId, "Full-map replay did not verify its original seal");
        }
        Check(source.Hash() == hash, "The full import changed its sealed source");

        Task<SnapshotBatchImportReport> ImportBatches() =>
            SnapshotBatchImport.ImportAsync(source.Path, hash, null, target.Factory, prepared.DatabaseId, token);

        Task<SnapshotBatchVerificationReport> VerifyBatches() =>
            SnapshotBatchImport.VerifyAsync(source.Path, hash, null, target.Factory, prepared.DatabaseId, token);

        async Task RejectVerification(string reason)
        {
            try { await VerifyBatches(); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Expected read-only verification rejection containing {reason}");
        }

        async Task Sql(string sql)
        {
            using var query = db.CreateCommand();
            query.CommandText = sql;
            await query.ExecuteNonQueryAsync(token);
        }

        async Task<object?> Scalar(string sql, string? uid = null)
        {
            using var query = db.CreateCommand();
            query.CommandText = sql;
            if (uid is not null) query.Parameters.AddWithValue("@uid", uid);
            return await query.ExecuteScalarAsync(token);
        }
    }

    internal static async Task InterruptEveryBatchAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        using var source = await Fixture.CreateAsync(allModules: true);
        _ = SeedFullMap(source, batched: false);
        string hash = source.Hash();
        byte[] sourceDigest = Convert.FromHexString(hash);
        await using var target = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(target.Factory, Modules, token);
        Check(state is { Phase: MySqlStoragePhase.SchemaReady, WriteAdmissionOpened: false, WriterGeneration: 0, WriterConnection: null },
            "The matrix requires a closed SchemaReady target");
        var origin = BatchDatabaseIdentity.FromFactory(target.Factory, state.DatabaseId);
        MappedBatch[] batches;
        byte[] migration;
        string modules;
        using (var sealedSource = await SealedSqliteSnapshot.OpenAsync(source.Path, hash, token))
        using (var spool = SnapshotSpool.Create())
        {
            var (plan, expected) = await SnapshotBatchImport.PrepareAsync(sealedSource, hash, origin, spool, token);
            Check(plan.Tables.Sum(table => table.Rows) == 20, "Expected the small full-map source");
            batches = expected.ReadBatches(token).ToArray();
            migration = expected.MigrationId;
            modules = expected.Modules;
            Check(batches.Length == CanonicalTables && batches.Select(batch => batch.Table.Name).SequenceEqual(expected.Tables)
                && batches.Select(batch => batch.Number).SequenceEqual(Enumerable.Range(0, CanonicalTables).Select(number => (long)number)),
                "The fixture must cover every canonical table with one contiguous batch per table");
        }
        byte[][] payloads = batches.Select(batch => batch.Table.Digest(token)).ToArray();
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        fingerprint.AppendData("S9A1-ImportLedger/v1\n"u8);
        fingerprint.AppendData(migration);
        fingerprint.AppendData(sourceDigest);
        foreach (byte[] digest in payloads)
            fingerprint.AppendData(digest);
        string ledgerSha256 = Convert.ToHexString(fingerprint.GetHashAndReset());

        await using var db = await target.Factory.OpenAsync(token, dedicated: true);
        await CheckPrefix(0, state);
        await RequireUnvalidated();
        for (int ordinal = 0; ordinal < batches.Length; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            string fault = $"full-map ledger interruption {ordinal}";
            // Ledger insertion follows the table write in the same transaction.
            await Sql($"""
                DROP TRIGGER IF EXISTS interrupt_full_map_ordinal;
                CREATE TRIGGER interrupt_full_map_ordinal BEFORE INSERT ON s9a1_import_ledger
                    FOR EACH ROW BEGIN
                        IF NEW.batch_no={ordinal} THEN
                            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='{fault}';
                        END IF;
                    END
                """);
            try
            {
                await Import();
                throw new InvalidOperationException($"Full import did not hit ordinal {ordinal}");
            }
            catch (MySqlException error) when (error.Number == 1644 && error.SqlState == "45000" && error.Message == fault) { }
            await CheckPrefix(ordinal, state);
            Console.WriteLine($"M06 interrupted batch {ordinal} ({batches[ordinal].Table.Name}), retained {ordinal} closed batches");
        }
        await RequireUnvalidated();
        await Sql("DROP TRIGGER interrupt_full_map_ordinal");
        var resumed = await Import();
        string migrationId = Convert.ToHexString(migration);
        Check(resumed is { Replayed: false, Tables: CanonicalTables, SourceRows: 20, Batches: CanonicalTables } && resumed.PreviouslyCommittedBatches == CanonicalTables-1
            && resumed.Database == origin.Database && resumed.DatabaseId == origin.DatabaseId && resumed.Modules == modules
            && resumed.MigrationId == migrationId && resumed.SourceSha256 == hash && resumed.OriginalSha256 == hash,
            "The final invocation did not validate the same source and exact committed prefix");
        var validated = state with { Phase = MySqlStoragePhase.Validated };
        await CheckPrefix(batches.Length, validated);
        var proof = await Verify();
        Check(proof is { Phase: "Validated", WriterGeneration: 0, WriteAdmissionOpened: false, Batches: CanonicalTables }
            && proof.Database == origin.Database && proof.DatabaseId == origin.DatabaseId && proof.ServerUuid == origin.ServerUuid
            && proof.Port == origin.Port && proof.Modules == modules && proof.MigrationId == migrationId
            && proof.OriginalSha256 == hash && proof.NormalizedSha256 == hash && proof.LedgerSha256 == ledgerSha256,
            "Verification differs from the closed target and sealed full-map fingerprint");

        await Sql("""
            CREATE TRIGGER forbid_full_map_replay_ledger BEFORE INSERT ON s9a1_import_ledger
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replay inserted ledger';
            CREATE TRIGGER forbid_full_map_replay_state BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='replay changed state';
            """);
        Check(await Import() == resumed with { Replayed = true, PreviouslyCommittedBatches = CanonicalTables },
            "Validated replay changed the migration identity or committed batch count");
        Check(await Verify() == proof, "Read-only verification after replay changed the proof");
        await CheckPrefix(batches.Length, validated);
        Check(source.Hash() == hash, "The interruption matrix changed the original sealed source");

        Task<SnapshotBatchImportReport> Import() =>
            SnapshotBatchImport.ImportAsync(source.Path, hash, null, target.Factory, state.DatabaseId, token);

        Task<SnapshotBatchVerificationReport> Verify() =>
            SnapshotBatchImport.VerifyAsync(source.Path, hash, null, target.Factory, state.DatabaseId, token);

        async Task RequireUnvalidated()
        {
            try { await Verify(); }
            catch (InvalidDataException error) when (error.Message.Contains("requires an already Validated target", StringComparison.Ordinal))
            { return; }
            throw new InvalidOperationException("Read-only verification accepted an incomplete target");
        }

        async Task Sql(string text)
        {
            using var command = new MySqlCommand(text, db);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task CheckPrefix(int count, MySqlStorageState expectedState)
        {
            await using var read = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            Check(await MySqlSchemaMigrations.ReadStateAsync(db, read, "", token) == expectedState,
                $"Prefix {count} changed the closed storage state");
            using (var command = new MySqlCommand("""
                SELECT batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count
                FROM s9a1_import_ledger ORDER BY batch_no
                """, db, read))
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                for (int index = 0; index < count; index++)
                {
                    var batch = batches[index];
                    Check(await rows.ReadAsync(token) && rows.GetInt64(0) == batch.Number
                        && rows.GetFieldValue<byte[]>(1).SequenceEqual(migration)
                        && rows.GetFieldValue<byte[]>(2).SequenceEqual(sourceDigest)
                        && rows.GetFieldValue<byte[]>(3).SequenceEqual(Encoding.UTF8.GetBytes(batch.Table.Name))
                        && rows.GetFieldValue<byte[]>(4).SequenceEqual(payloads[index])
                        && rows.GetInt64(5) == batch.Table.Rows.Count,
                        $"Prefix {count} differs at committed ledger ordinal {index}");
                }
                Check(!await rows.ReadAsync(token), $"An interrupted batch leaked a ledger row at prefix {count}");
            }
            string counts = "SELECT " + string.Join(',', batches.Select(batch =>
                $"(SELECT COUNT(*) FROM {ImportTable.Quote(batch.Table.Name)})"));
            using (var command = new MySqlCommand(counts, db, read))
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                Check(await rows.ReadAsync(token), $"Prefix {count} has no target table counts");
                for (int index = 0; index < batches.Length; index++)
                    Check(rows.GetInt64(index) == (index < count ? batches[index].Table.Rows.Count : 0),
                        $"Prefix {count} has missing or leaked rows in {batches[index].Table.Name}");
            }
            if (count > 0)
            {
                var newest = batches[count - 1];
                await MappedTableWriter.VerifyBatchAsync(db, read, newest.Table, newest.AfterKey, token);
            }
            // The next normal import verifies the exact row facts of the entire committed prefix
            // before it can write the next batch. Here we also cold-read the newly committed table.
            await read.CommitAsync(token);
        }
    }

    private static void Check(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException(text);
    }
}

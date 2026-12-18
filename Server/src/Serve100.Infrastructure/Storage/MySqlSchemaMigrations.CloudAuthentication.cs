using System.Data;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    internal static async Task<MySqlStorageState> EnableCloudAuthenticationAsync(
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token)
    {
        if (databaseId == Guid.Empty)
            throw new ArgumentException("An existing game database identity is required.", nameof(databaseId));
        await using var db = await factory.OpenAsync(token, dedicated: true);
        await AcquireMaintenanceLockAsync(db, LockName(factory), token);
        await MySqlSchemaValidator.ValidateTableAsync(db, StateTable, token);
        var before = await ReadStateAsync(db, null, "", token);
        if (before is null || before.DatabaseId != databaseId ||
            before.Phase is not (MySqlStoragePhase.SchemaReady or MySqlStoragePhase.Validated or MySqlStoragePhase.Active) ||
            !before.Modules.Split(',').Contains("local-entry", StringComparer.Ordinal))
            throw new InvalidDataException("Cloud authentication requires an existing prepared or active game database.");
        if (before.Modules != string.Join(',', OrderModules(before.Modules.Split(','))))
            throw new InvalidDataException("The existing game module manifest is not in its published order.");
        bool registered=before.Modules.Split(',').Contains(CloudAccountSchema.Module, StringComparer.Ordinal);
        string modules = registered?before.Modules:string.Join(',', OrderModules(before.Modules.Split(',').Append(CloudAccountSchema.Module).ToArray()));
        var definitions = before.Modules.Split(',').SelectMany(MySqlSchemaDefinition.ForModule).Prepend(ImportLedgerTable).ToArray();
        using var format=db.CreateCommand();format.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int version=Convert.ToInt32(await format.ExecuteScalarAsync(token));
        if (version < 12)
            definitions = definitions.Select(table => table.Name is "local_item_assets" or "local_weapon_assets"
                ? MySqlSchemaDefinition.BeforeExtendedCargo.Single(old => old.Name == table.Name)
                : table).ToArray();
        bool beforeQuickChat=version<4;
        if(version<8)definitions=definitions.Except(MySqlSchemaDefinition.AuctionIndexTables).ToArray();
        if(version<6)definitions=definitions.Where(table=>table!=MySqlSchemaDefinition.AssetIdentityLookup).ToArray();
        if(version<7)definitions=definitions.Where(table=>table!=MySqlSchemaDefinition.MailboxRows).ToArray();
        if(version<5)definitions=definitions.Except(MySqlSchemaDefinition.Format5Tables).ToArray();
        if(beforeQuickChat)definitions=definitions.Where(table=>table!=MySqlSchemaDefinition.QuickChat).ToArray();
        var expected = definitions.Select(table => table.Name).Append(StateTable.Name).Append(CloudAccountSchema.TableName).Append(MySqlSchemaDefinition.QuickChat.Name).Concat(MySqlSchemaDefinition.Format5Tables.Select(table=>table.Name)).ToHashSet(StringComparer.Ordinal);
        var present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
        if (version < 11 && !present.ContainsKey(MySqlSchemaDefinition.RaidCharacterIdentities.Name))
            definitions = MySqlSchemaDefinition.BeforeRaidCharacterIdentities(definitions);
        expected.Add(MySqlSchemaDefinition.AssetIdentityLookup.Name);
        if(version<6&&present.ContainsKey(MySqlSchemaDefinition.AssetIdentityLookup.Name))
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.AssetIdentityLookup,token);
        expected.Add(MySqlSchemaDefinition.MailboxRows.Name);
        foreach(var table in MySqlSchemaDefinition.AuctionIndexTables)
        {
            expected.Add(table.Name);
            if(version<8&&present.ContainsKey(table.Name))await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
        if(version<7&&present.ContainsKey(MySqlSchemaDefinition.MailboxRows.Name))
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.MailboxRows,token);
        if(version<5)
            foreach(var table in MySqlSchemaDefinition.Format5Tables.Where(table=>present.ContainsKey(table.Name)))
                await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        if(beforeQuickChat&&present.ContainsKey(MySqlSchemaDefinition.QuickChat.Name))
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.QuickChat,token);
        var guildTables=MySqlSchemaDefinition.GuildTables.Concat(MySqlSchemaDefinition.GuildCargoTables).Concat(MySqlSchemaDefinition.GuildServicesTables).Concat(MySqlSchemaDefinition.GuildProgressTables).Select(t=>t.Name).ToHashSet(StringComparer.Ordinal);
        bool guildMarked=false;
        if (present.Keys.Any(name => !expected.Contains(name)) ||
            definitions.Any(table => !present.ContainsKey(table.Name)&&!guildTables.Contains(table.Name)))
            throw new InvalidDataException("The game database contains missing or unsupported schema objects.");
        var authentication = MySqlSchemaDefinition.ForModule(CloudAccountSchema.Module).Single();
        if (present.ContainsKey(authentication.Name))
            await MySqlSchemaValidator.ValidateTableAsync(db, authentication, token);
        foreach (var table in definitions)
        {
            if(guildTables.Contains(table.Name)&&!present.ContainsKey(table.Name))continue;
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
                if(table.Name=="local_entry_accounts")guildMarked=true;
            }
            catch (InvalidDataException) when (table.Name is "local_entry_accounts" or "local_entry_characters")
            {
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(legacy=>legacy.Name==table.Name),token);
                    continue;
                }
                catch(InvalidDataException){/* Continue with another exact historical guild account. */}
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildServicesLocalEntry.Single(legacy=>legacy.Name==table.Name),token);
                    continue;
                }
                catch(InvalidDataException){/* Continue with another exact historical guild account. */}
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildCargoLocalEntry.Single(legacy=>legacy.Name==table.Name),token);
                    continue;
                }
                catch(InvalidDataException){/* Preserve the exact guild-v1 path before older schemas. */}
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        MySqlSchemaDefinition.PreGuildLocalEntry.Single(legacy=>legacy.Name==table.Name),token);
                    continue;
                }
                catch(InvalidDataException){/* Continue with the exact older account schemas. */}
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        MySqlSchemaDefinition.CloudAccountsV2.Single(legacy=>legacy.Name==table.Name),token);
                }
                catch(InvalidDataException)
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        MySqlSchemaDefinition.LocalEntryV1.Single(legacy => legacy.Name == table.Name), token);
                }
            }
            catch(InvalidDataException) when(table.Name is "local_item_assets" or "local_asset_position_registry")
            {
                // Authentication can be enabled on the exact published V3 game
                // schema before its Weiyang inventories have been upgraded.
                var legacyInventory = MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(legacy => legacy.Name == table.Name);
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        version >= 12 ? MySqlSchemaDefinition.WithExtendedCargo(legacyInventory) : legacyInventory, token);
                }
                catch (InvalidDataException)
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        MySqlSchemaDefinition.PreWeiyangLocalEntry.Single(legacy => legacy.Name == table.Name), token);
                }
            }
            catch(InvalidDataException) when(table.Name=="local_guild_services")
            {
                // Only the guild progress migration may widen this published
                // member-memo budget after validating its owning marker.
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(legacy=>legacy.Name==table.Name),token);
            }
        }
        await EnsureFateExchangeGuardsAsync(db, createMissing: false, token);
        if(version>=6)await EnsureAssetIdentityGuardsAsync(db,createMissing:false,token);
        if(version>=8)await EnsureMailIdentityGuardsAsync(db,createMissing:false,token);
        if(version>=11)await EnsureRaidCharacterIdentityGuardAsync(db,createMissing:false,token);
        await EnsureReceiptGenerationGuardsAsync(db, createMissing: false, token);
        await ValidateReceiptGenerationRowsAsync(db, token);
        if(registered)
        {
            // Authentication registration can predate the campaign columns.
            // Retain its credentials/MIDs and lifecycle record while upgrading
            // only exact published game schemas under this same maintenance lock.
            await UpgradeCloudAccountsV2Async(db,present,token);
            await UpgradeMileageV3Async(db,present,token);
            await UpgradeWeiyangInventoriesAsync(db,present,token);
            await UpgradeGuildAsync(db,await MySqlSchemaValidator.ReadTablesAsync(db,token),false,token);
            foreach(var table in definitions)await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
            return before;
        }
        using (var identities = db.CreateCommand())
        {
            identities.CommandText = "SELECT EXISTS(SELECT 1 FROM local_entry_accounts WHERE account<>'local')";
            if (Convert.ToInt64(await identities.ExecuteScalarAsync(token)) != 0)
                throw new InvalidDataException("Existing cloud game identities require reviewed credential migration preserving their original MIDs.");
        }
        // A reviewed first-writer receipt must be consumed before changing its
        // candidate manifest. Pristine release markers can be rebound atomically.
        await using (var preflight = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token))
            await MySqlStorageActivation.RebindFreshCloudModulesAsync(db, preflight, factory, before, modules, apply: false, token,
                preGuildTables:guildMarked?null:guildTables.Where(present.ContainsKey).ToHashSet(StringComparer.Ordinal));
        await UpgradeCloudAccountsV2Async(db, present, token);
        await UpgradeMileageV3Async(db,present,token);
        await UpgradeWeiyangInventoriesAsync(db,present,token);
        await UpgradeGuildAsync(db,await MySqlSchemaValidator.ReadTablesAsync(db,token),false,token);
        foreach (var table in definitions)
            await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        await EnsureFateExchangeGuardsAsync(db, createMissing: false, token);
        await EnsureReceiptGenerationGuardsAsync(db, createMissing: false, token);
        await ValidateReceiptGenerationRowsAsync(db, token);
        if (!present.ContainsKey(authentication.Name))
            await ExecuteAsync(db, authentication.CreateSql, token);
        await MySqlSchemaValidator.ValidateTableAsync(db, authentication, token);
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (await ReadStateAsync(db, transaction, " FOR UPDATE", token) != before)
            throw new InvalidDataException("The stopped game database changed during authentication preparation.");
        await MySqlStorageActivation.RebindFreshCloudModulesAsync(db, transaction, factory, before, modules, apply: true, token);
        using var update = new MySqlCommand("""
            UPDATE s9a1_storage_state SET modules=@next
            WHERE singleton=1 AND database_id=@id AND modules=@previous AND phase=@phase
                AND writer_generation=@generation AND writer_connection <=> @connection
                AND write_admission_opened=@open
            """, db, transaction);
        update.Parameters.AddWithValue("@next", modules);
        update.Parameters.AddWithValue("@id", databaseId.ToByteArray());
        update.Parameters.AddWithValue("@previous", before.Modules);
        update.Parameters.AddWithValue("@phase", before.Phase.ToString());
        update.Parameters.AddWithValue("@generation", before.WriterGeneration);
        update.Parameters.AddWithValue("@connection", (object?)before.WriterConnection ?? DBNull.Value);
        update.Parameters.AddWithValue("@open", before.WriteAdmissionOpened);
        if (await update.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The database module manifest could not be extended.");
        token.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None);
        return before with { Modules = modules };
    }
}

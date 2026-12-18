using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeMileageV3Async(MySqlConnection db,IReadOnlyDictionary<string,(string Type,string? Engine)> present,CancellationToken token)
    {
        if(!present.ContainsKey("local_entry_accounts"))return;
        var current=MySqlSchemaDefinition.ForModule("local-entry").Single(table=>table.Name=="local_entry_accounts");
        try{await MySqlSchemaValidator.ValidateTableAsync(db,current,token);return;}
        catch(InvalidDataException){/* An exact pre-guild V3 account is already current for this upgrade step. */}
        try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(table=>table.Name=="local_entry_accounts"),token);return;}
        catch(InvalidDataException){/* Continue with the exact preceding guild schema. */}
        try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildServicesLocalEntry.Single(table=>table.Name=="local_entry_accounts"),token);return;}
        catch(InvalidDataException){/* Continue with the exact guild-v1 account. */}
        try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildCargoLocalEntry.Single(table=>table.Name=="local_entry_accounts"),token);return;}
        catch(InvalidDataException){/* Continue with the exact pre-guild V3 schema. */}
        current=MySqlSchemaDefinition.PreGuildLocalEntry.Single(table=>table.Name=="local_entry_accounts");
        try{await MySqlSchemaValidator.ValidateTableAsync(db,current,token);return;}
        catch(InvalidDataException){await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.CloudAccountsV2.Single(table=>table.Name=="local_entry_accounts"),token);}
        // PrepareAsync already owns the same advisory lock used by the writer.
        // writer_connection is durable history after a normal lease disposal,
        // so it cannot be used as evidence that an old writer is still online.
        await ExecuteAsync(db,"""
            ALTER TABLE local_entry_accounts
                DROP CHECK local_entry_accounts_chk_1,
                ADD COLUMN mileage int NOT NULL DEFAULT '0' AFTER cera,
                ADD COLUMN mileage_by_cashshop int NOT NULL DEFAULT '0' AFTER mileage,
                ADD COLUMN today_mileage int NOT NULL DEFAULT '0' AFTER mileage_by_cashshop,
                ADD COLUMN summer2021_mask int NOT NULL DEFAULT '0' AFTER today_mileage,
                ADD COLUMN summer2021_chance tinyint unsigned NOT NULL DEFAULT '0' AFTER summer2021_mask,
                ADD COLUMN summer2021_claimed tinyint NOT NULL DEFAULT '0' AFTER summer2021_chance,
                ADD COLUMN backgrounds_json longblob NOT NULL DEFAULT (0x5b5d) AFTER summer2021_claimed,
                ADD COLUMN background_group tinyint unsigned NOT NULL DEFAULT '0' AFTER backgrounds_json,
                ADD COLUMN background_id smallint unsigned NOT NULL DEFAULT '0' AFTER background_group,
                ADD CONSTRAINT local_entry_accounts_chk_13 CHECK ((mileage >= 0)),
                ADD CONSTRAINT local_entry_accounts_chk_14 CHECK ((mileage_by_cashshop >= 0)),
                ADD CONSTRAINT local_entry_accounts_chk_15 CHECK ((today_mileage >= 0)),
                ADD CONSTRAINT local_entry_accounts_chk_16 CHECK ((summer2021_mask between 0 and 131070)),
                ADD CONSTRAINT local_entry_accounts_chk_17 CHECK ((summer2021_chance between 0 and 4)),
                ADD CONSTRAINT local_entry_accounts_chk_18 CHECK ((summer2021_claimed between 0 and 1)),
                ADD CONSTRAINT local_entry_accounts_chk_19 CHECK (json_valid(convert(backgrounds_json using utf8mb4))),
                ADD CONSTRAINT local_entry_accounts_chk_20 CHECK ((background_group between 0 and 1)),
                ADD CONSTRAINT local_entry_accounts_chk_21 CHECK ((background_id between 0 and 32767)),
                ADD CONSTRAINT local_entry_accounts_chk_22 CHECK ((length(backgrounds_json) <= 4096)),
                ADD CONSTRAINT local_entry_accounts_chk_1
            """+" "+MySqlSchemaDefinition.CloudAccountCheck,token);
        await MySqlSchemaValidator.ValidateTableAsync(db,current,token);
    }
}

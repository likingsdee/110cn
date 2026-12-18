namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    // A locator, not an ownership ledger. Historical references are collapsed;
    // the actual business rows remain the authority for duplicate ownership.
    internal static readonly MySqlTableDefinition AssetIdentityLookup = new("local_asset_identity_lookup", """
        CREATE TABLE `local_asset_identity_lookup` (
          `source` tinyint unsigned NOT NULL,
          `row_key` varbinary(64) NOT NULL,
          `kind` tinyint unsigned NOT NULL,
          `token` binary(16) NOT NULL,
          `account` varbinary(16) DEFAULT NULL,
          `reference` bigint DEFAULT NULL,
          PRIMARY KEY (`source`,`row_key`,`kind`,`token`),
          KEY `next_asset_identity_account` (`account`,`kind`,`token`),
          KEY `next_asset_identity_token` (`kind`,`token`,`source`,`row_key`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

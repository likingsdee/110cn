namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static MySqlTableDefinition InventoryAudit {get;} = new("local_inventory_audit", """
        CREATE TABLE `local_inventory_audit` (
          `account` varbinary(16) NOT NULL,
          `character_id` bigint NOT NULL,
          `revision` bigint NOT NULL,
          `action` varbinary(12) NOT NULL,
          `occurred_at` bigint NOT NULL,
          `location` tinyint unsigned NOT NULL,
          `slot` smallint unsigned NOT NULL,
          `before_uid` binary(16) DEFAULT NULL,
          `before_template` int unsigned NOT NULL,
          `before_count` int unsigned NOT NULL,
          `after_uid` binary(16) DEFAULT NULL,
          `after_template` int unsigned NOT NULL,
          `after_count` int unsigned NOT NULL,
          PRIMARY KEY (`character_id`,`revision`,`location`,`slot`),
          KEY `next_inventory_audit_account_time` (`account`,`occurred_at`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

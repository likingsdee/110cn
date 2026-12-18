namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static MySqlTableDefinition Adventure {get;} = new("local_account_adventure", """
        CREATE TABLE `local_account_adventure` (
          `account` varbinary(16) NOT NULL,
          `name_key` varbinary(64) DEFAULT NULL,
          `state_json` mediumblob NOT NULL,
          PRIMARY KEY (`account`),
          UNIQUE KEY `uk_adventure_name` (`name_key`),
          CONSTRAINT `fk_adventure_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
          CONSTRAINT `ck_adventure_state` CHECK ((length(`state_json`) between 2 and 65536))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

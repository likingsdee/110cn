namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static readonly MySqlTableDefinition MailboxRows=new("local_character_mail_rows","""
        CREATE TABLE `local_character_mail_rows` (
          `character_id` bigint NOT NULL,
          `kind` tinyint unsigned NOT NULL,
          `entry_key` varbinary(64) NOT NULL,
          `position` int unsigned NOT NULL,
          `payload` longblob NOT NULL,
          PRIMARY KEY (`character_id`,`kind`,`entry_key`),
          KEY `mail_position` (`character_id`,`kind`,`position`),
          CONSTRAINT `fk_mail_rows_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static readonly MySqlTableDefinition GuildApplications=new("local_guild_applications","""
        CREATE TABLE `local_guild_applications` (
          `character_id` bigint NOT NULL,
          `guild_id` bigint NOT NULL,
          `request_id` binary(16) NOT NULL,
          `message` varchar(160) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
          `created` int unsigned NOT NULL,
          PRIMARY KEY (`character_id`),
          KEY `next_guild_applicants` (`guild_id`,`created`,`character_id`),
          CONSTRAINT `fk_guild_application_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE,
          CONSTRAINT `fk_guild_application_guild` FOREIGN KEY (`guild_id`) REFERENCES `local_guilds` (`id`) ON DELETE CASCADE
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

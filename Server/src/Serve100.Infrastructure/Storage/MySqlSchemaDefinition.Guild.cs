namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> PreGuildLocalEntry=>WeiyangLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> GuildLocalEntry=>GuildDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> GuildDefinitions=new(CreateGuildDefinitions);
    private static IReadOnlyList<MySqlTableDefinition> CreateGuildDefinitions()=>Array.AsReadOnly(
        WeiyangLocalEntry.Select(t=>t.Name!="local_entry_accounts"?t:t with{CreateSql=t.CreateSql
            // MySQL resolves the existing regexp pattern to the converted
            // account's ASCII charset when ALTER installs the guild marker.
            .Replace("_utf8mb4'^cloud:[1-9][0-9]{0,9}$'","_ascii'^cloud:[1-9][0-9]{0,9}$'",StringComparison.Ordinal)
            .Replace("`hotkeys` varbinary(1399) NOT NULL DEFAULT '',","`hotkeys` varbinary(1399) NOT NULL DEFAULT '',\n  `guild_format` tinyint NOT NULL DEFAULT '1',",StringComparison.Ordinal)
            .Replace("CONSTRAINT `local_entry_accounts_chk_3`","CONSTRAINT `local_entry_accounts_chk_23` CHECK ((`guild_format` = 1)),\n  CONSTRAINT `local_entry_accounts_chk_3`",StringComparison.Ordinal)})
        .Concat(GuildTables).ToArray());
    internal static readonly IReadOnlyList<MySqlTableDefinition> GuildTables=Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("local_guild_state","""
            CREATE TABLE `local_guild_state` (
              `singleton` tinyint NOT NULL,
              `high_water` bigint NOT NULL,
              PRIMARY KEY (`singleton`),
              CONSTRAINT `local_guild_state_chk_1` CHECK ((`singleton` = 1)),
              CONSTRAINT `local_guild_state_chk_2` CHECK ((`high_water` between 0 and 4294967294))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_guilds","""
            CREATE TABLE `local_guilds` (
              `id` bigint NOT NULL,
              `name` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `name_key` varbinary(120) NOT NULL,
              `master_id` bigint NOT NULL,
              `mark` bigint NOT NULL,
              `created` bigint NOT NULL,
              PRIMARY KEY (`id`),
              UNIQUE KEY `next_guild_name` (`name_key`),
              UNIQUE KEY `next_guild_master` (`master_id`),
              CONSTRAINT `fk_guild_master` FOREIGN KEY (`master_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_guilds_chk_1` CHECK ((`id` between 1 and 4294967294)),
              CONSTRAINT `local_guilds_chk_2` CHECK ((`mark` between 1 and 15)),
              CONSTRAINT `local_guilds_chk_3` CHECK ((`created` >= 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_guild_members","""
            CREATE TABLE `local_guild_members` (
              `character_id` bigint NOT NULL,
              `guild_id` bigint NOT NULL,
              `grade` bigint NOT NULL,
              PRIMARY KEY (`character_id`),
              KEY `next_guild_members` (`guild_id`),
              CONSTRAINT `fk_guild_member_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `fk_guild_member_guild` FOREIGN KEY (`guild_id`) REFERENCES `local_guilds` (`id`),
              CONSTRAINT `local_guild_members_chk_1` CHECK ((`grade` between 1 and 5))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);
}

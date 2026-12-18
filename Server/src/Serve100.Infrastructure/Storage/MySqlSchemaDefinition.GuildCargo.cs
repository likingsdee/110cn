namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> PreGuildCargoLocalEntry=>GuildLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> GuildCargoLocalEntry=>GuildCargoDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> GuildCargoDefinitions=new(CreateGuildCargoDefinitions);
    private static IReadOnlyList<MySqlTableDefinition> CreateGuildCargoDefinitions()=>Array.AsReadOnly(
        GuildLocalEntry.Select(t=>t.Name!="local_entry_accounts"?t:t with{CreateSql=t.CreateSql
            .Replace("`guild_format` tinyint NOT NULL DEFAULT '1',","`guild_format` tinyint NOT NULL DEFAULT '1',\n  `guild_cargo_format` tinyint NOT NULL DEFAULT '1',",StringComparison.Ordinal)
            .Replace("CONSTRAINT `local_entry_accounts_chk_3`","CONSTRAINT `local_entry_accounts_chk_24` CHECK ((`guild_cargo_format` = 1)),\n  CONSTRAINT `local_entry_accounts_chk_3`",StringComparison.Ordinal)})
            .Concat(GuildCargoTables).ToArray());
    internal static readonly IReadOnlyList<MySqlTableDefinition> GuildCargoTables=Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("local_guild_cargo_state","""
            CREATE TABLE `local_guild_cargo_state` (
              `guild_id` bigint NOT NULL,
              `revision` bigint NOT NULL,
              `capacity` bigint NOT NULL,
              PRIMARY KEY (`guild_id`),
              CONSTRAINT `fk_guild_cargo_state_guild` FOREIGN KEY (`guild_id`) REFERENCES `local_guilds` (`id`),
              CONSTRAINT `local_guild_cargo_state_chk_1` CHECK ((`revision` >= 0)),
              CONSTRAINT `local_guild_cargo_state_chk_2` CHECK ((`capacity` between 1 and 32767))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_guild_cargo_items","""
            CREATE TABLE `local_guild_cargo_items` (
              `uid` binary(16) NOT NULL,
              `guild_id` bigint NOT NULL,
              `slot` bigint NOT NULL,
              `item_json` longblob NOT NULL,
              PRIMARY KEY (`uid`),
              UNIQUE KEY `next_guild_cargo_slot` (`guild_id`,`slot`),
              CONSTRAINT `fk_guild_cargo_item_state` FOREIGN KEY (`guild_id`) REFERENCES `local_guild_cargo_state` (`guild_id`),
              CONSTRAINT `fk_guild_cargo_item_uid` FOREIGN KEY (`uid`) REFERENCES `local_asset_uid_registry` (`uid`),
              CONSTRAINT `local_guild_cargo_items_chk_1` CHECK ((`slot` between 0 and 32766)),
              CONSTRAINT `local_guild_cargo_items_chk_2` CHECK ((length(`item_json`) <= 131072)),
              CONSTRAINT `local_guild_cargo_items_chk_3` CHECK (json_valid(convert(`item_json` using utf8mb4)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);
}

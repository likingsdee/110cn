namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> PreGuildServicesLocalEntry=>GuildCargoLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> GuildServicesLocalEntry=>GuildServicesDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> GuildServicesDefinitions=new(CreateGuildServicesDefinitions);
    private static IReadOnlyList<MySqlTableDefinition> CreateGuildServicesDefinitions()=>Array.AsReadOnly(
        GuildCargoLocalEntry.Select(t=>t.Name!="local_entry_accounts"?t:t with{CreateSql=t.CreateSql
            .Replace("`guild_cargo_format` tinyint NOT NULL DEFAULT '1',","`guild_cargo_format` tinyint NOT NULL DEFAULT '1',\n  `guild_services_format` tinyint NOT NULL DEFAULT '1',",StringComparison.Ordinal)
            .Replace("CONSTRAINT `local_entry_accounts_chk_3`","CONSTRAINT `local_entry_accounts_chk_25` CHECK ((`guild_services_format` = 1)),\n  CONSTRAINT `local_entry_accounts_chk_3`",StringComparison.Ordinal)})
            .Concat(GuildServicesTables).ToArray());
    internal static readonly IReadOnlyList<MySqlTableDefinition> GuildServicesTables=Array.AsReadOnly<MySqlTableDefinition>(
    [new("local_guild_services","""
        CREATE TABLE `local_guild_services` (
          `guild_id` bigint NOT NULL,
          `revision` bigint NOT NULL,
          `notice` varchar(256) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
          `memos_json` longblob NOT NULL,
          PRIMARY KEY (`guild_id`),
          CONSTRAINT `fk_guild_services_guild` FOREIGN KEY (`guild_id`) REFERENCES `local_guilds` (`id`),
          CONSTRAINT `local_guild_services_chk_1` CHECK ((`revision` >= 0)),
          CONSTRAINT `local_guild_services_chk_2` CHECK ((length(`memos_json`) <= 16384)),
          CONSTRAINT `local_guild_services_chk_3` CHECK (json_valid(convert(`memos_json` using utf8mb4)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """)]);
}

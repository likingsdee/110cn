namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> PreGuildProgressLocalEntry=>GuildServicesLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> GuildProgressLocalEntry=>GuildProgressDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> GuildProgressDefinitions=new(CreateGuildProgressDefinitions);
    internal const string GuildGuardianGemCheck="""
        ((`location` <> 38)
        or ((`slot` between 0
        and 55)
        and (`count` = 1)
        and (0 <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 1)
        and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.WornSlotIsNative') = cast(_utf8mb4'true' as json))
        and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.WornSlot') = 32)),false)))
        or ((`slot` between 56
        and 111)
        and (`count` between 1
        and 1000)
        and (0 <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 2)
        and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.GuardianGem') = cast(_utf8mb4'true' as json))
        and (json_type(json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit')) = _utf8mb4'INTEGER')
        and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit') between 1
        and 1000)
        and (`count` <= json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit'))),false))))
        """;
    private static MySqlTableDefinition GuildGuardianGemInventory(MySqlTableDefinition table)
    {
        const string start="CONSTRAINT `local_item_assets_chk_15` CHECK (",end="CONSTRAINT `local_item_assets_chk_2`";
        int first=table.CreateSql.IndexOf(start,StringComparison.Ordinal);
        if(first<0)throw new InvalidOperationException("Published medal inventory constraint is absent");
        int last=table.CreateSql.IndexOf(end,first,StringComparison.Ordinal);
        if(last<=first)throw new InvalidOperationException("Published medal inventory constraint is incomplete");
        return table with{CreateSql=table.CreateSql[..first]+start+GuildGuardianGemCheck+"),\n  "+table.CreateSql[last..]};
    }
    private static IReadOnlyList<MySqlTableDefinition> CreateGuildProgressDefinitions()=>Array.AsReadOnly(
        GuildServicesLocalEntry.Select(t=>t.Name=="local_guild_services"?t with{CreateSql=t.CreateSql.Replace("16384","131072",StringComparison.Ordinal)}
            :t.Name=="local_item_assets"?GuildGuardianGemInventory(t)
            :t.Name!="local_entry_accounts"?t:t with{CreateSql=t.CreateSql
            .Replace("`guild_services_format` tinyint NOT NULL DEFAULT '1',","`guild_services_format` tinyint NOT NULL DEFAULT '1',\n  `guild_progress_format` tinyint NOT NULL DEFAULT '1',",StringComparison.Ordinal)
            .Replace("CONSTRAINT `local_entry_accounts_chk_3`","CONSTRAINT `local_entry_accounts_chk_26` CHECK ((`guild_progress_format` = 1)),\n  CONSTRAINT `local_entry_accounts_chk_3`",StringComparison.Ordinal)})
            .Concat(GuildProgressTables).ToArray());
    internal static readonly IReadOnlyList<MySqlTableDefinition> GuildProgressTables=Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("local_guild_progress","""
            CREATE TABLE `local_guild_progress` (
              `guild_id` bigint NOT NULL,
              `revision` bigint NOT NULL,
              `state_json` longblob NOT NULL,
              PRIMARY KEY (`guild_id`),
              CONSTRAINT `fk_guild_progress_guild` FOREIGN KEY (`guild_id`) REFERENCES `local_guilds` (`id`),
              CONSTRAINT `local_guild_progress_chk_1` CHECK ((`revision` >= 0)),
              CONSTRAINT `local_guild_progress_chk_2` CHECK ((length(`state_json`) <= 262144)),
              CONSTRAINT `local_guild_progress_chk_3` CHECK (json_valid(convert(`state_json` using utf8mb4)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_guild_progress_receipts","""
            CREATE TABLE `local_guild_progress_receipts` (
              `guild_id` bigint NOT NULL,
              `source_key` varbinary(192) NOT NULL,
              `character_id` bigint NOT NULL,
              `created` bigint NOT NULL,
              `input_json` longblob NOT NULL,
              `result_json` longblob NOT NULL,
              PRIMARY KEY (`guild_id`,`source_key`),
              CONSTRAINT `local_guild_progress_receipts_chk_1` CHECK ((length(`source_key`) > 0)),
              CONSTRAINT `local_guild_progress_receipts_chk_2` CHECK ((`character_id` between 1 and 65535)),
              CONSTRAINT `local_guild_progress_receipts_chk_3` CHECK ((`created` > 0)),
              CONSTRAINT `local_guild_progress_receipts_chk_4` CHECK ((length(`input_json`) <= 262144)),
              CONSTRAINT `local_guild_progress_receipts_chk_5` CHECK ((length(`result_json`) <= 262144)),
              CONSTRAINT `local_guild_progress_receipts_chk_6` CHECK (json_valid(convert(`input_json` using utf8mb4))),
              CONSTRAINT `local_guild_progress_receipts_chk_7` CHECK (json_valid(convert(`result_json` using utf8mb4)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);
}

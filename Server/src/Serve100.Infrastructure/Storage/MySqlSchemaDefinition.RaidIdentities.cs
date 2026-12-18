namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static readonly MySqlTableDefinition RaidCharacterIdentities = new("local_raid_character_identities", """
        CREATE TABLE `local_raid_character_identities` (
          `character_id` bigint NOT NULL,
          `account` varbinary(16) NOT NULL,
          PRIMARY KEY (`character_id`),
          KEY `fk_raid_character_identity_account` (`account`),
          CONSTRAINT `fk_raid_character_identity_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
          CONSTRAINT `ck_raid_character_identity_range` CHECK ((`character_id` between 1 and 65535))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);

    internal static string? RaidCharacterConstraint(string table) => table switch
    {
        "local_raid_attempts" => "local_raid_attempts_ibfk_1",
        "local_raid_phase_reward_credits" => "local_raid_phase_reward_credits_ibfk_2",
        "local_raid_reward_entitlements" => "local_raid_reward_entitlements_ibfk_2",
        "local_raid_shared_currency_credits" => "local_raid_shared_currency_credits_ibfk_2",
        "local_raid_bidding_credits" => "local_raid_bidding_credits_ibfk_2",
        _ => null
    };

    internal static string CurrentRaidCharacterConstraint(string legacyConstraint) => legacyConstraint + "_identity";

    internal static MySqlTableDefinition RaidTableWithIdentity(MySqlTableDefinition table)
        => RaidCharacterConstraint(table.Name) is not { } constraint ? table : table with
        {
            CreateSql = table.CreateSql.Replace(constraint, CurrentRaidCharacterConstraint(constraint), StringComparison.Ordinal)
                .Replace("REFERENCES `local_entry_characters` (`id`)",
                    "REFERENCES `local_raid_character_identities` (`character_id`)", StringComparison.Ordinal)
        };

    internal static MySqlTableDefinition[] BeforeRaidCharacterIdentities(IEnumerable<MySqlTableDefinition> definitions)
        => definitions.Where(table => table.Name != RaidCharacterIdentities.Name)
            .Select(table => RaidTables.FirstOrDefault(legacy => legacy.Name == table.Name) ?? table).ToArray();
}

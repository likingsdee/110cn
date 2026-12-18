namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> PreRaidLocalEntry=>GuildProgressLocalEntry;
    private static IReadOnlyList<MySqlTableDefinition> RaidLocalEntry=>RaidDefinitions.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> RaidDefinitions=new(()=>Array.AsReadOnly(
        GuildProgressLocalEntry.Append(RaidCharacterIdentities).Concat(RaidTables!.Select(RaidTableWithIdentity)).ToArray()));
    internal static readonly IReadOnlyList<MySqlTableDefinition> RaidTables=Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("local_raid_attempts", """
            CREATE TABLE `local_raid_attempts` (
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `character_id` bigint NOT NULL,
              `account` varbinary(16) NOT NULL,
              `raid_type` bigint NOT NULL,
              `source_identity` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `admission_manifest` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `admission_receipt` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `runtime_lease` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `retry_policy_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `retry_grant_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin,
              `policy_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `admitted_day_start` bigint NOT NULL,
              `admitted_week_start` bigint NOT NULL,
              `day_start` bigint NOT NULL,
              `week_start` bigint NOT NULL,
              `state` bigint NOT NULL,
              `credited` bigint NOT NULL,
              `close_manifest` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin,
              PRIMARY KEY (`raid_id`,`character_id`),
              KEY `local_raid_attempt_quota` (`character_id`,`raid_type`,`week_start`,`day_start`,`state`,`credited`),
              KEY `local_raid_active_runtime` (`state`,`runtime_lease`,`raid_id`),
              KEY `local_raid_account_day` (`account`,`raid_type`,`admitted_day_start`,`character_id`),
              CONSTRAINT `local_raid_attempts_ibfk_1` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_raid_attempts_ibfk_2` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_raid_attempts_chk_1` CHECK (((length(`raid_id`) = 32) and regexp_like(`raid_id`,_utf8mb4'^[0-9a-fA-F]{32}$',_utf8mb4'c'))),
              CONSTRAINT `local_raid_attempts_chk_10` CHECK ((`state` between 0 and 2)),
              CONSTRAINT `local_raid_attempts_chk_11` CHECK ((`credited` in (0,1))),
              CONSTRAINT `local_raid_attempts_chk_12` CHECK ((`admitted_week_start` <= `admitted_day_start`)),
              CONSTRAINT `local_raid_attempts_chk_13` CHECK ((`week_start` <= `day_start`)),
              CONSTRAINT `local_raid_attempts_chk_2` CHECK ((`raid_type` in (3,6,7))),
              CONSTRAINT `local_raid_attempts_chk_3` CHECK ((length(`source_identity`) = 64)),
              CONSTRAINT `local_raid_attempts_chk_4` CHECK ((length(`admission_manifest`) = 64)),
              CONSTRAINT `local_raid_attempts_chk_5` CHECK (json_valid(`admission_receipt`)),
              CONSTRAINT `local_raid_attempts_chk_6` CHECK (((length(`runtime_lease`) = 32) and regexp_like(`runtime_lease`,_utf8mb4'^[0-9a-fA-F]{32}$',_utf8mb4'c'))),
              CONSTRAINT `local_raid_attempts_chk_7` CHECK (json_valid(`retry_policy_json`)),
              CONSTRAINT `local_raid_attempts_chk_8` CHECK (((`retry_grant_json` is null) or json_valid(`retry_grant_json`))),
              CONSTRAINT `local_raid_attempts_chk_9` CHECK (json_valid(`policy_json`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_phase_reward_credits", """
            CREATE TABLE `local_raid_phase_reward_credits` (
              `character_id` bigint NOT NULL,
              `raid_type` bigint NOT NULL,
              `stage_index` bigint NOT NULL,
              `day_start` bigint NOT NULL,
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`character_id`,`raid_type`,`stage_index`,`day_start`),
              KEY `local_raid_fk_attempt` (`raid_id`,`character_id`),
              CONSTRAINT `local_raid_phase_reward_credits_ibfk_1` FOREIGN KEY (`raid_id`, `character_id`) REFERENCES `local_raid_attempts` (`raid_id`, `character_id`),
              CONSTRAINT `local_raid_phase_reward_credits_ibfk_2` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_raid_phase_reward_credits_chk_1` CHECK ((`raid_type` in (3,6,7))),
              CONSTRAINT `local_raid_phase_reward_credits_chk_2` CHECK ((`stage_index` between 0 and 15))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_completions", """
            CREATE TABLE `local_raid_completions` (
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `stage_index` bigint NOT NULL,
              `manifest` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`raid_id`,`stage_index`),
              CONSTRAINT `local_raid_completions_chk_1` CHECK ((`stage_index` between 0 and 15)),
              CONSTRAINT `local_raid_completions_chk_2` CHECK (json_valid(`manifest`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_reward_entitlements", """
            CREATE TABLE `local_raid_reward_entitlements` (
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `character_id` bigint NOT NULL,
              `account` varbinary(16) NOT NULL,
              `pending` bigint NOT NULL,
              `entitlement_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`raid_id`,`character_id`),
              KEY `character_id` (`character_id`),
              KEY `local_raid_reward_pending` (`account`,`character_id`,`pending`,`raid_id`),
              CONSTRAINT `local_raid_reward_entitlements_ibfk_1` FOREIGN KEY (`raid_id`, `character_id`) REFERENCES `local_raid_attempts` (`raid_id`, `character_id`),
              CONSTRAINT `local_raid_reward_entitlements_ibfk_2` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_raid_reward_entitlements_ibfk_3` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_raid_reward_entitlements_chk_1` CHECK ((`pending` in (0,1))),
              CONSTRAINT `local_raid_reward_entitlements_chk_2` CHECK (json_valid(`entitlement_json`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_shared_currency_credits", """
            CREATE TABLE `local_raid_shared_currency_credits` (
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `stage_index` bigint NOT NULL,
              `character_id` bigint NOT NULL,
              `account` varbinary(16) NOT NULL,
              `item_id` bigint NOT NULL,
              `week_start` bigint NOT NULL,
              `requested` bigint NOT NULL,
              `granted` bigint NOT NULL,
              `policy_identity` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `clip_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`raid_id`,`stage_index`,`character_id`,`item_id`),
              KEY `character_id` (`character_id`),
              KEY `account` (`account`),
              KEY `local_raid_currency_account_week` (`item_id`,`week_start`,`account`),
              KEY `local_raid_currency_character_week` (`item_id`,`week_start`,`character_id`),
              KEY `local_raid_fk_attempt` (`raid_id`,`character_id`),
              CONSTRAINT `local_raid_shared_currency_credits_ibfk_1` FOREIGN KEY (`raid_id`, `character_id`) REFERENCES `local_raid_attempts` (`raid_id`, `character_id`),
              CONSTRAINT `local_raid_shared_currency_credits_ibfk_2` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_raid_shared_currency_credits_ibfk_3` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_raid_shared_currency_credits_chk_1` CHECK ((`stage_index` between 0 and 15)),
              CONSTRAINT `local_raid_shared_currency_credits_chk_2` CHECK ((`item_id` = 10308807)),
              CONSTRAINT `local_raid_shared_currency_credits_chk_3` CHECK ((`requested` > 0)),
              CONSTRAINT `local_raid_shared_currency_credits_chk_4` CHECK ((length(`policy_identity`) = 64)),
              CONSTRAINT `local_raid_shared_currency_credits_chk_5` CHECK (json_valid(`clip_json`)),
              CONSTRAINT `local_raid_shared_currency_credits_chk_6` CHECK ((`granted` between 0 and `requested`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_bidding_auctions", """
            CREATE TABLE `local_raid_bidding_auctions` (
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `revision` bigint NOT NULL,
              `phase` bigint NOT NULL,
              `creation_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `auction_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`raid_id`),
              KEY `local_raid_bidding_active` (`phase`,`raid_id`),
              CONSTRAINT `local_raid_bidding_auctions_chk_1` CHECK (((length(`raid_id`) = 32) and regexp_like(`raid_id`,_utf8mb4'^[0-9a-fA-F]{32}$',_utf8mb4'c'))),
              CONSTRAINT `local_raid_bidding_auctions_chk_2` CHECK ((`revision` >= 0)),
              CONSTRAINT `local_raid_bidding_auctions_chk_3` CHECK ((`phase` between 0 and 3)),
              CONSTRAINT `local_raid_bidding_auctions_chk_4` CHECK (json_valid(`creation_json`)),
              CONSTRAINT `local_raid_bidding_auctions_chk_5` CHECK (json_valid(`auction_json`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_raid_bidding_credits", """
            CREATE TABLE `local_raid_bidding_credits` (
              `credit_key` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `raid_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `character_id` bigint NOT NULL,
              `account` varbinary(16) NOT NULL,
              `kind` bigint NOT NULL,
              `gold` bigint NOT NULL,
              `claimed` bigint NOT NULL,
              `credit_json` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              PRIMARY KEY (`credit_key`),
              KEY `local_raid_bidding_credit_raid` (`raid_id`),
              KEY `local_raid_bidding_credit_pending` (`account`,`character_id`,`claimed`,`credit_key`),
              KEY `character_id` (`character_id`),
              CONSTRAINT `local_raid_bidding_credits_ibfk_1` FOREIGN KEY (`raid_id`) REFERENCES `local_raid_bidding_auctions` (`raid_id`),
              CONSTRAINT `local_raid_bidding_credits_ibfk_2` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_raid_bidding_credits_ibfk_3` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_raid_bidding_credits_chk_1` CHECK ((`kind` between 0 and 2)),
              CONSTRAINT `local_raid_bidding_credits_chk_2` CHECK ((`gold` >= 0)),
              CONSTRAINT `local_raid_bidding_credits_chk_3` CHECK ((`claimed` in (0,1))),
              CONSTRAINT `local_raid_bidding_credits_chk_4` CHECK (json_valid(`credit_json`))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);
}

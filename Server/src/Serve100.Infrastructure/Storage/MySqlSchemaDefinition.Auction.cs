namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static readonly MySqlTableDefinition AuctionActiveIndex=new("local_auction_active_index","""
        CREATE TABLE `local_auction_active_index` (
          `listing_id` bigint NOT NULL,
          `character_id` bigint NOT NULL,
          `subtype` tinyint unsigned NOT NULL,
          `item_id` int unsigned NOT NULL,
          `unit_price` bigint NOT NULL,
          `expires_at` bigint NOT NULL,
          `reinforcement` tinyint unsigned NOT NULL,
          `forge` tinyint unsigned NOT NULL,
          `option0` tinyint unsigned NOT NULL,
          `option1` tinyint unsigned NOT NULL,
          `option2` tinyint unsigned NOT NULL,
          `payload` longblob NOT NULL,
          PRIMARY KEY (`listing_id`),
          KEY `auction_active_owner` (`character_id`),
          KEY `auction_active_price` (`subtype`,`unit_price`,`listing_id`,`item_id`,`expires_at`,`reinforcement`,`forge`,`option0`,`option1`,`option2`),
          KEY `auction_active_template` (`subtype`,`item_id`,`unit_price`,`listing_id`,`expires_at`,`reinforcement`,`forge`,`option0`,`option1`,`option2`),
          CONSTRAINT `fk_auction_active_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE,
          CONSTRAINT `ck_auction_active_payload` CHECK (json_valid(convert(`payload` using utf8mb4)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    internal static readonly MySqlTableDefinition AuctionSaleIndex=new("local_auction_sale_index","""
        CREATE TABLE `local_auction_sale_index` (
          `listing_id` bigint NOT NULL,
          `revision` bigint NOT NULL,
          `character_id` bigint NOT NULL,
          `subtype` tinyint unsigned NOT NULL,
          `item_id` int unsigned NOT NULL,
          `reinforcement` tinyint unsigned NOT NULL,
          `amplification` tinyint unsigned NOT NULL,
          `forge` tinyint unsigned NOT NULL,
          `occurred_at` bigint NOT NULL,
          `payload` longblob NOT NULL,
          PRIMARY KEY (`listing_id`,`revision`),
          KEY `auction_sale_owner` (`character_id`),
          KEY `auction_sale_price` (`subtype`,`item_id`,`reinforcement`,`amplification`,`forge`,`occurred_at` DESC,`listing_id` DESC,`revision` DESC),
          CONSTRAINT `fk_auction_sale_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE,
          CONSTRAINT `ck_auction_sale_payload` CHECK (json_valid(convert(`payload` using utf8mb4)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    internal static MySqlTableDefinition[] AuctionIndexTables=>[AuctionActiveIndex,AuctionSaleIndex];
}

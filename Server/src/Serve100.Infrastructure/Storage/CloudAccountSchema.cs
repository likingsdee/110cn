namespace Serve100.Infrastructure.Storage;

internal static class CloudAccountSchema
{
    internal const string Module = "cloud-auth";
    internal const string Manifest = "foundation,local-entry,cloud-auth";
    internal const string TableName = "accounts";
    internal const string Comment = "s9a1-cloud-auth/v1";
    internal const string CreateSql = """
        CREATE TABLE `accounts` (
          `account_mid` int unsigned NOT NULL AUTO_INCREMENT,
          `account` varbinary(32) NOT NULL,
          `password_salt` binary(32) NOT NULL,
          `password_hash` binary(32) NOT NULL,
          `iterations` int NOT NULL,
          `created_utc` datetime(6) NOT NULL,
          PRIMARY KEY (`account_mid`),
          UNIQUE KEY `uq_accounts_account` (`account`),
          CONSTRAINT `ck_accounts_account` CHECK (regexp_like(convert(`account` using ascii),_utf8mb4'^[a-z0-9_]{3,32}$',_utf8mb4'c')),
          CONSTRAINT `ck_accounts_iterations` CHECK ((`iterations` = 600000))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin COMMENT='s9a1-cloud-auth/v1'
        """;
}

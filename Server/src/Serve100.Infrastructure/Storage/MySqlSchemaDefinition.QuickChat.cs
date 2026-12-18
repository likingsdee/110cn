namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static MySqlTableDefinition QuickChat {get;} = new("local_account_quick_chat", """
        CREATE TABLE `local_account_quick_chat` (
          `account` varbinary(16) NOT NULL,
          `block0` varbinary(300) NOT NULL,
          `block1` varbinary(300) NOT NULL,
          PRIMARY KEY (`account`),
          CONSTRAINT `fk_quick_chat_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
          CONSTRAINT `ck_quick_chat_first` CHECK ((length(`block0`) in (0,300))),
          CONSTRAINT `ck_quick_chat_second` CHECK ((length(`block1`) in (0,300)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}

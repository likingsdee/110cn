# M01 SQLite v35 源结构及 MySQL 映射

基线 `67842208`。从该提交导出 `Server/src` 和 `Server/Directory.Build.props`，用原 `Microsoft.Data.Sqlite 10.0.9` 及 `SQLitePCLRaw.bundle_e_sqlite3 2.1.13` 依赖在空的内存库重放发布链。SQLite `3.53.3` 返回 `integrity_check=ok`，`foreign_key_check` 无行。合成库包含全部四个可选模块，用于盘点；正常启动仅创建启用的模块。未打开任何玩家库。

复现时建一个引用基线 Infrastructure 的 `net10.0` 小型控制台项目，将 `AssemblyName` 设为 `Serve100.Tests` 以使用既有内部测试可见性。以下是入口和查询。对 `sqlite_schema` 的每个普通表执行 `PRAGMA table_xinfo('<表名>')`、`PRAGMA foreign_key_list('<表名>')`、`PRAGMA index_list('<表名>')`，再对每个索引执行 `PRAGMA index_xinfo('<索引名>')`。表 SQL 保留 PRAGMA 不展开的 CHECK、AUTOINCREMENT 和表级约束。

```csharp
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

using var db = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
db.Open();
foreach (var module in new[] { NextSchemaModule.Foundation, NextSchemaModule.Counter,
    NextSchemaModule.Adjustment, NextSchemaModule.LocalEntry })
    await SqliteSchemaMigrations.InitializeAsync(db, module, default);

using var query = db.CreateCommand();
query.CommandText = "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
using var rows = query.ExecuteReader();
while (rows.Read())
    Console.WriteLine(string.Join("\t", rows.GetString(0), rows.GetString(1), rows.GetString(2),
        rows.IsDBNull(3) ? "" : rows.GetString(3)));
```

`next_schema_metadata` 为 `serve100-next/1`，`PRAGMA user_version=1`。`foundation=1`、`counter=1`、`adjustment=1`、`local-entry=35`。最终有 19 个管理表、134 列、4 个显式部分唯一索引、7 个触发器和 1 个视图。`sqlite_sequence` 是额外的 SQLite 内部表。源元数据和 `sqlite_sequence` 作为导入证据，目标初始化使用独立的 MySQL 版本和迁移状态。

同一合成库的边界探针确认了 ASCII 名键折叠、非 ASCII 和尾空格区别、SQLite UNIQUE 的 NULL 行、64 位边界和 65536 字节 detail。删除唯一角色 ID 65535 后，角色表为空而 sqlite_sequence 仍为 65535。账号仓库部分唯一键拒绝第二条同格记录；临时位置 255 的 NULL 角色不占账号格。

## 通用字段合同

- SQLite INTEGER 保存有符号 64 位整数。以下以 MySQL 有符号 BIGINT 记录精确值，逐列保留 CHECK 的下限和上限。`4294967295`、`4294967296`、`253402300799` 和 `9223372036854775807` 均可表示。计数示例的 `value`、`delta`、`last_delta`、`total_applied`、`last_value` 保持有符号，且现有 Game 边界继续要求计数器 ID 可转 `uint`，请求和修订为 `long`，`last_delta`/请求增量可转 `int`。账号 `cera` 的源列仅检查非负，玩法钱包另限制 `Int32.MaxValue`，导入须报告超出运行可接受范围的行。读值和算术必须经过同等显式检查。
- 下表 `NOT NULL`、默认值和列间约束延续源业务语义。SQLite rowid 表的非 INTEGER 主键即使没有显式 `NOT NULL` 也能接受 SQL NULL。MySQL 主键强制非空，导入应报告这些源异常并停下。SQLite 的非 STRICT affinity 也可能留下 REAL、TEXT 或 BLOB 混用。对原存储类别和严格编码做预检，输出表、字段和键，避免隐式强制转换。
- `LocalEntryRules.ValidName` 接受 2～30 个非控制、非空白且非 U+FFFD 的 Unicode 标量。`NameKey` 仅将 ASCII A～Z 转小写，保留其余码点和原 UTF-8。源索引使用 BINARY 排序，MySQL 全长度 VARBINARY 比较保留大小写、重音、规范等价串及尾空格区别。对名称、旧名、操作 ID、资源哈希和 UID 核对可逆编码；校验非法键时保留源文件。不要以固定长度 BINARY 的补零或字符串排序规则替代。账号只接受 `local`。实际名字字段用 utf8mb4，并保留 `CHAR_LENGTH(name)` 的 2..30 约束。[MySQL 二进制比较](https://dev.mysql.com/doc/refman/8.4/en/charset-binary-collations.html)
- Foundation 的非空通用键在源 `IStateStore` 无长度上限。若采用散列索引，锁散列桶并比较完整字节，哈希相同的不同键仍需可保存。已知业务键不能证明所有存量键都有同一上限。复制任一原值前验证目标可表示，发现超长或未知编码则明确阻止激活。
- `*_json` 的权威存储为原 UTF-8 字节。导入从 SQLite TEXT 取精确 UTF-8 字节（先核对 `PRAGMA encoding`，非 UTF-8 库用无损转码），保留顺序、空白、转义、未知字段、重复属性及精确整数，不经 MySQL JSON 列或重新序列化。MySQL 校验可用 UTF-8 视图上的 JSON_VALID，但应用/导入仍执行原有语义检查，特别是类型、缺字段、日期与精确比较。`stats_json` 在源没有 SQL JSON CHECK，正式冷读仍要求能按当前 DTO 解析。`raw119` 保存恰好 119 字节，`detail` 上限为 65536 字节，需要 MEDIUMBLOB 或更宽。`game_options` 长度为 0 或 372，`hotkeys` 长度小于 1400。零字节长度和 SQL NULL 分别处理。[MySQL JSON 存储](https://dev.mysql.com/doc/refman/8.4/en/json.html)
- 业务外键保持下表列出的关联。最终源外键均为即时 NO ACTION，延迟只出现在 SQLite 重建阶段。`selected_id`、更名保留 `character_id`、命运回执 `buyer_character_id` 和计数回执 `counter_id` 没有外键。旧角色引用作为历史值，不补 FK 或级联清理。退场、登出及新 epoch 的变化仍由既有 Game 合同决定。
- 本表给出源结构与目标等价值类型。MySQL 的实际 DDL 可以采用足够宽的较小整数类型或复合等效约束，但必须用 8.4 候选验证全范围、精确字节、失败原子性和约束可执行性。SQL CHECK 的 UNKNOWN 可通过，要求必填 JSON 字段的谓词应显式将缺失变为 false。命运回执等复杂 SQLite JSON 规则须按当前边界语义验证。[MySQL CHECK](https://dev.mysql.com/doc/refman/8.4/en/create-table-check-constraints.html)

## 键、回执与分配器

| 源对象 | 目标要求 |
| --- | --- |
| `next_weapon_account_cargo`、`next_item_account_cargo` | 各表内 `(account,slot) WHERE location=12`，并在同一事务保护两表之间的账号金库格唯一。 |
| `next_item_fate_collection`、`next_item_common_inventory` | `(account,slot)` 分别约束 `location=44` 和 `45`。源表 `UNIQUE(character_id,location,slot)` 跳过 `character_id IS NULL`。可将部分键表达为 `CASE WHEN location IN (12,44,45) THEN slot ELSE NULL END` 生成列与 `UNIQUE(account,location,生成列)`。MySQL UNIQUE 接受多行 NULL，临时格和其他角色位置不占账号格。跨表可用共用位置登记，键包含账号、位置、格。 |
| `instance_id` | 三个关系资产表各自有整键唯一。源 `Guid.ParseExact(...,"N")` 也接受大小写不同的同一 GUID，跨表及同表应用身份按 GUID 值判断。目标可保留原 ASCII 32 字节以供逐字段对账，同时用规范 GUID 键约束三表和各角色邮件等 `Gameplay.ReservedAssets()`。约束同一事务覆盖邮件、角色间转移和原身份再落位；原始大小写不能被改写成新的历史值。 |
| 临时 `location=255` | 按 `SaveAssetRows` 暂存换格，在原事务内完成角色位置、账号位置和 UID 对账。任何提交图像中不得存在 255，失败、取消或弃置要同时回滚 stage 与后续写入。 |
| `sqlite_sequence` | 合成库 `local_entry_characters=0`，有效源高水位必须至少为当前 MAX(id)。导入记录原 `seq` 和当前 MAX 两值。发现缺失、重复、低于现存最大或越界的标记明确报告。目标在同一写事务锁分配器，分配下一合法 ID，1..65535，已删最大值仍保留，耗尽不能回绕。 |
| `local_asset_sequences('pet_serial')` | 合成库 `next=1`。源 `MAX(next,最大在用序号+1)` 分配，`4294967296` 表示耗尽。目标保留原下一值，即使最高宠物已经删除，同时按原在用序号复核；用整数算术和同一写事务更新。 |
| `local_character_receipts` 与两个触发器 | `next_character_receipts_insert` 随角色创建插入回执行；v32+ `local_entry_characters.receipts_json` 是历史占位，`next_legacy_receipts_update` 拒绝修改到不同值。目标保证角色与回执行同事务创建，保留回执原字节。校验旧占位异常时报告来源，不能覆盖权威历史。 |
| 命运兑换两个触发器 | `next_fate_exchange_no_update` 与 `next_fate_exchange_no_delete` 拒绝改写和删除。保留三份 JSON、一次购买复合键、账号 revision 唯一、回执键唯一、授权买家历史和授予 UID。应用验证缺字段、异常类型、日期、商品规则与已提交资产；数据库权限或保护触发器必须保留不可变性。 |
| `local_equipped_weapons` 与三个触发器 | 九列主武器只读投影，过滤 `location=3 AND slot=12`，副武器 `24` 不出现在视图。原 INSERT 合成旧格式 core，UPDATE 保留 core/detail、同步 typed quality/durability 且模板/hash 变化时清除资格，DELETE 只移除主武器。MySQL 视图仅供需要的只读消费，维护写走正式资产存储和事务。 |
| 附加 SQLite 对象 | SQLite 已注册库允许部分辅助索引、视图和故障触发器，受保护对象有严格结构检查。离线导入以已发布目录加显式允许项检查实际源；任何无法解释的表、索引、触发器、视图、外键 owner 或未知版本停止并记录，不能复制为未经评估的 MySQL 代码。 |

[MySQL 唯一索引和 NULL](https://dev.mysql.com/doc/refman/8.4/en/create-index.html) · [SQLite 自增序列](https://sqlite.org/autoinc.html)

锁序固定为实例世代栅栏、账号、按 ID 升序的角色、按固定键顺序的分配器/UID/位置登记、资产行。所有 writer 共用此顺序，包括 GM、跨角色邮件、无账号语义的示例模块（用其模块栅栏和计数器行）和维护写入。读取聚合使用一致快照。COMMIT 不明确时保留异常并退休 owner，以持久记录判断结果。运行连接的 `UseAffectedRows=false` 用于普通 UPDATE 匹配行，MySQL upsert 的插入/更新/无变化返回值不同，带旧值的 CAS 单独写 UPDATE 或在锁内区分 INSERT。不得将所有 `ExecuteNonQuery()==1` 沿用到 upsert。

## 逐字段目录

以下声明取自上述合成库，空白已整理。SQLite 专用 CHECK 和默认表达式在 MySQL 中转译，保留边界。表级唯一键、CHECK 和外键与单列信息一起使用。

### foundation_state

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `key` | `TEXT PRIMARY KEY CHECK(length(key)>0)` | LONGBLOB，按散列桶锁及全字节比较 |
| `value` | `TEXT NOT NULL` | LONGTEXT utf8mb4 |

### local_account_battle_pass

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT PRIMARY KEY REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `state_json` | `TEXT NOT NULL CHECK(json_valid(state_json))` | LONGBLOB |

### local_account_character_services

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `slot` | `INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 7)` | BIGINT（有符号） |
| `expires_at` | `INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 4294967295)` | BIGINT（有符号） |

表级约束

```sql
PRIMARY KEY(account,slot)
```

### local_account_premium

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `premium_type` | `INTEGER NOT NULL CHECK(premium_type IN (22,27,84,97))` | BIGINT（有符号） |
| `expires_at` | `INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 253402300799)` | BIGINT（有符号） |

表级约束

```sql
PRIMARY KEY(account,premium_type)
```

### local_asset_sequences

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `name` | `TEXT PRIMARY KEY CHECK(name='pet_serial')` | VARBINARY(16) |
| `next` | `INTEGER NOT NULL CHECK(next BETWEEN 1 AND 4294967296)` | BIGINT（有符号） |

### local_cash_purchases

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `restriction_id` | `INTEGER NOT NULL CHECK(restriction_id BETWEEN 1 AND 4294967295)` | BIGINT（有符号） |
| `period_start` | `INTEGER NOT NULL CHECK(period_start>=0)` | BIGINT（有符号） |
| `count` | `INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295)` | BIGINT（有符号） |

表级约束

```sql
PRIMARY KEY(account,restriction_id,period_start)
```

### local_character_receipts

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `character_id` | `INTEGER PRIMARY KEY REFERENCES local_entry_characters(id)` | BIGINT（有符号） |
| `receipts_json` | `TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(receipts_json))` | LONGBLOB |

### local_entry_accounts

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT PRIMARY KEY CHECK(account='local')` | VARBINARY(16) |
| `owner` | `TEXT NULL` | VARBINARY(32) |
| `epoch` | `INTEGER NOT NULL DEFAULT 0 CHECK(epoch>=0)` | BIGINT（有符号） |
| `phase` | `INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 5)` | BIGINT（有符号） |
| `selected_id` | `INTEGER NULL` | BIGINT（有符号） |
| `cera` | `INTEGER NOT NULL DEFAULT 0 CHECK(cera>=0)` | BIGINT（有符号） |
| `asset_revision` | `INTEGER NOT NULL DEFAULT 0 CHECK(asset_revision>=0)` | BIGINT（有符号） |
| `cargo_capacity` | `INTEGER NOT NULL DEFAULT 0 CHECK(cargo_capacity BETWEEN 0 AND 256)` | BIGINT（有符号） |
| `game_options` | `BLOB NOT NULL DEFAULT X'' CHECK(length(game_options) IN (0,372))` | VARBINARY(372) |
| `treasure_gauge` | `INTEGER NOT NULL DEFAULT 0 CHECK(treasure_gauge BETWEEN 0 AND 2147483647)` | BIGINT（有符号） |
| `oculus_guide_bindings_json` | `TEXT NOT NULL DEFAULT '[]' CHECK(json_valid(oculus_guide_bindings_json))` | LONGBLOB |
| `unique_avatar_gauge` | `INTEGER NOT NULL DEFAULT 0 CHECK(unique_avatar_gauge BETWEEN 0 AND 1000)` | BIGINT（有符号） |
| `character_slot_expansion` | `INTEGER NOT NULL DEFAULT 0 CHECK(character_slot_expansion BETWEEN 0 AND 68)` | BIGINT（有符号） |
| `cargo_gold` | `INTEGER NOT NULL DEFAULT 0 CHECK(typeof(cargo_gold)='integer' AND cargo_gold BETWEEN 0 AND 2147483647)` | BIGINT（有符号） |
| `hotkeys` | `BLOB NOT NULL DEFAULT X'' CHECK(typeof(hotkeys)='blob' AND length(hotkeys)<1400)` | VARBINARY(1399) |

### local_entry_characters

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `id` | `INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 65535)` | BIGINT，显式事务分配 |
| `account` | `TEXT NOT NULL REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `storage_slot` | `INTEGER NOT NULL CHECK(storage_slot BETWEEN 0 AND 99)` | BIGINT（有符号） |
| `name` | `TEXT NOT NULL CHECK(length(name) BETWEEN 2 AND 30)` | VARCHAR(30) utf8mb4 |
| `name_key` | `TEXT NOT NULL` | VARBINARY(120) |
| `job` | `INTEGER NOT NULL CHECK(job BETWEEN 0 AND 15)` | BIGINT（有符号） |
| `level` | `INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255)` | BIGINT（有符号） |
| `created` | `INTEGER NOT NULL CHECK(created BETWEEN 0 AND 4294967295)` | BIGINT（有符号） |
| `revision` | `INTEGER NOT NULL CHECK(revision>=0)` | BIGINT（有符号） |
| `stats_json` | `TEXT NOT NULL` | LONGBLOB |
| `resource_hash` | `TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*')` | VARBINARY(64) |
| `town` | `INTEGER NOT NULL CHECK(town BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `area` | `INTEGER NOT NULL CHECK(area BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `x` | `INTEGER NOT NULL CHECK(x BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `y` | `INTEGER NOT NULL CHECK(y BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `direction` | `INTEGER NOT NULL CHECK(direction BETWEEN 0 AND 7)` | BIGINT（有符号） |
| `state` | `INTEGER NOT NULL CHECK(state BETWEEN 0 AND 255)` | BIGINT（有符号） |
| `wire_tail` | `INTEGER NOT NULL CHECK(wire_tail BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `return_town` | `INTEGER NULL CHECK(return_town BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `return_area` | `INTEGER NULL CHECK(return_area BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `return_x` | `INTEGER NULL CHECK(return_x BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `return_y` | `INTEGER NULL CHECK(return_y BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `return_direction` | `INTEGER NULL CHECK(return_direction BETWEEN 0 AND 7)` | BIGINT（有符号） |
| `gold` | `INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295)` | BIGINT（有符号） |
| `coin` | `INTEGER NOT NULL DEFAULT 0 CHECK(coin BETWEEN 0 AND 4294967295)` | BIGINT（有符号） |
| `personal_capacity` | `INTEGER NOT NULL DEFAULT 152 CHECK(personal_capacity BETWEEN 0 AND 152)` | BIGINT（有符号） |
| `gameplay_json` | `TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(gameplay_json))` | LONGBLOB |
| `receipts_json` | `TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(receipts_json))` | LONGBLOB |
| `bag_expansion` | `INTEGER NOT NULL DEFAULT 24 CHECK(bag_expansion IN (0,8,16,24))` | BIGINT（有符号） |
| `personal_capacity_100` | `INTEGER NOT NULL DEFAULT 152 CHECK(personal_capacity_100 BETWEEN 0 AND 264)` | BIGINT（有符号） |

表级约束

```sql
UNIQUE(account,storage_slot),
UNIQUE(account,name_key)
```

### local_fate_exchange_purchases

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `event_id` | `INTEGER NOT NULL CHECK(typeof(event_id)='integer' AND event_id=4171)` | BIGINT（有符号） |
| `product_id` | `INTEGER NOT NULL CHECK(typeof(product_id)='integer')` | BIGINT（有符号） |
| `period` | `INTEGER NOT NULL CHECK(typeof(period)='integer' AND ((product_id IN (490023504,490023509,490023514,490023515) AND period=0) OR (product_id=490023506 AND period=1) OR (product_id IN (490023507,490023510) AND period=2)))` | BIGINT（有符号） |
| `period_key` | `TEXT NOT NULL（完整 CHECK 见下）` | VARBINARY(8) |
| `purchased` | `INTEGER NOT NULL CHECK(typeof(purchased)='integer' AND purchased=1)` | BIGINT（有符号） |
| `buyer_character_id` | `INTEGER NOT NULL CHECK(typeof(buyer_character_id)='integer' AND buyer_character_id BETWEEN 1 AND 65535)` | BIGINT（有符号） |
| `account_revision` | `INTEGER NOT NULL CHECK(typeof(account_revision)='integer' AND account_revision>0)` | BIGINT（有符号） |
| `character_revision` | `INTEGER NOT NULL CHECK(typeof(character_revision)='integer' AND character_revision>0)` | BIGINT（有符号） |
| `receipt_key` | `TEXT NOT NULL CHECK(typeof(receipt_key)='text' AND length(receipt_key) BETWEEN 1 AND 256 AND receipt_key='fate-exchange:4171:'\|\|product_id\|\|':'\|\|period\|\|':'\|\|period_key)` | VARBINARY(256) |
| `receipt_input_json` | `TEXT NOT NULL（完整 CHECK 见下）` | LONGBLOB |
| `receipt_result_json` | `TEXT NOT NULL（完整 CHECK 见下）` | LONGBLOB |
| `receipt_grants_json` | `TEXT NOT NULL（完整 CHECK 见下）` | LONGBLOB |

表级约束

```sql
PRIMARY KEY(account,event_id,product_id,period,period_key),
UNIQUE(account,account_revision),
UNIQUE(account,receipt_key)
```

列的完整条件

```sql
period_key TEXT NOT NULL CHECK(typeof(period_key)='text' AND
        ((period=0 AND period_key='') OR (period IN (1,2) AND length(period_key)=8
            AND period_key NOT GLOB '*[^0-9]*' AND period_key BETWEEN '00010101' AND '99991231'
            AND COALESCE(strftime('%Y%m%d',substr(period_key,1,4)||'-'||substr(period_key,5,2)||'-'||substr(period_key,7,2),'+0 days')=period_key,0)))),
receipt_input_json TEXT NOT NULL CHECK(typeof(receipt_input_json)='text' AND length(receipt_input_json) BETWEEN 1 AND 65536
        AND json_valid(receipt_input_json) AND json_type(receipt_input_json)='object'
        AND COALESCE(json_type(receipt_input_json,'$.Offer.Product')='object' AND json_type(receipt_input_json,'$.Offer.Material')='object'
            AND json_extract(receipt_input_json,'$.Offer.Product.TemplateId')=product_id
            AND json_extract(receipt_input_json,'$.Offer.Product.Kind')=2
            AND json_extract(receipt_input_json,'$.Offer.Product.FirstBagSlot')=65 AND json_extract(receipt_input_json,'$.Offer.Product.LastBagSlot')=120
            AND json_extract(receipt_input_json,'$.Offer.Material.TemplateId')=490023498
            AND json_extract(receipt_input_json,'$.Offer.Material.Kind')=2 AND json_extract(receipt_input_json,'$.Offer.Material.AccountCommonInventory')=1
            AND json_type(receipt_input_json,'$.Offer.Period')='integer' AND json_extract(receipt_input_json,'$.Offer.Period')=period
            AND json_type(receipt_input_json,'$.Offer.Cost')='integer' AND json_extract(receipt_input_json,'$.Offer.Cost')=
                CASE product_id WHEN 490023504 THEN 300 WHEN 490023506 THEN 15 WHEN 490023507 THEN 60
                    WHEN 490023509 THEN 200 WHEN 490023510 THEN 20 WHEN 490023514 THEN 200 WHEN 490023515 THEN 30 END
            AND json_extract(receipt_input_json,'$.Offer.SourceExpiration')='2030-11-11 06:00:00'
            AND json_type(receipt_input_json,'$.PeriodKey')='text' AND json_extract(receipt_input_json,'$.PeriodKey')=period_key
            AND json_type(receipt_input_json,'$.PlannedAt')='integer'
            AND json_type(receipt_input_json,'$.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.ResourceHash'))=64
            AND json_extract(receipt_input_json,'$.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
            AND json_type(receipt_input_json,'$.Offer.Product.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.Offer.Product.ResourceHash'))=64
            AND json_extract(receipt_input_json,'$.Offer.Product.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
            AND json_type(receipt_input_json,'$.Offer.Material.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.Offer.Material.ResourceHash'))=64
            AND json_extract(receipt_input_json,'$.Offer.Material.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
            AND json_type(receipt_input_json,'$.Request')='object' AND json_type(receipt_input_json,'$.Shop')='object'
            AND json_type(receipt_input_json,'$.Request.Template')='integer' AND json_extract(receipt_input_json,'$.Request.Template')=product_id
            AND json_type(receipt_input_json,'$.Request.Count')='integer' AND json_extract(receipt_input_json,'$.Request.Count')=1
            AND json_extract(receipt_input_json,'$.Request.Npc')=json_extract(receipt_input_json,'$.Shop.Npc')
            AND json_extract(receipt_input_json,'$.Request.Shop')=json_extract(receipt_input_json,'$.Shop.Shop')
            AND ((json_extract(receipt_input_json,'$.Shop.Npc')=400001285 AND json_extract(receipt_input_json,'$.Shop.Shop')=400000197
                    AND json_extract(receipt_input_json,'$.Shop.Town')=38 AND json_extract(receipt_input_json,'$.Shop.Area')=1)
                OR (json_extract(receipt_input_json,'$.Shop.Npc')=400001286 AND json_extract(receipt_input_json,'$.Shop.Shop')=400000199
                    AND json_extract(receipt_input_json,'$.Shop.Town')=135 AND json_extract(receipt_input_json,'$.Shop.Area')=0)),0)),
receipt_result_json TEXT NOT NULL CHECK(typeof(receipt_result_json)='text' AND length(receipt_result_json) BETWEEN 1 AND 65536
        AND json_valid(receipt_result_json) AND json_type(receipt_result_json)='object'
        AND COALESCE(json_extract(receipt_result_json,'$.Template')=json_extract(receipt_input_json,'$.Offer.Product')
            AND json_extract(receipt_result_json,'$.Material')=json_extract(receipt_input_json,'$.Offer.Material')
            AND json_type(receipt_result_json,'$.Count')='integer' AND json_extract(receipt_result_json,'$.Count')=1
            AND json_type(receipt_result_json,'$.Cost')='integer' AND json_extract(receipt_result_json,'$.Cost')=json_extract(receipt_input_json,'$.Offer.Cost'),0)),
receipt_grants_json TEXT NOT NULL CHECK(typeof(receipt_grants_json)='text' AND length(receipt_grants_json) BETWEEN 1 AND 65536
        AND json_valid(receipt_grants_json) AND json_type(receipt_grants_json)='array' AND json_array_length(receipt_grants_json)=1
        AND COALESCE(json_type(receipt_grants_json,'$[0]')='object'
            AND json_type(receipt_grants_json,'$[0].InstanceId')='text'
            AND length(json_extract(receipt_grants_json,'$[0].InstanceId'))=36
            AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),9,1)='-' AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),14,1)='-'
            AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),19,1)='-' AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),24,1)='-'
            AND length(replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-',''))=32
            AND replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-','') NOT GLOB '*[^0-9a-fA-F]*'
            AND replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-','')<>'00000000000000000000000000000000'
            AND json_type(receipt_grants_json,'$[0].TemplateId')='integer' AND json_extract(receipt_grants_json,'$[0].TemplateId')=product_id
            AND json_type(receipt_grants_json,'$[0].Location')='integer' AND json_extract(receipt_grants_json,'$[0].Location')=0
            AND json_type(receipt_grants_json,'$[0].Slot')='integer' AND (json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 3 AND 8 OR json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 65 AND 120)
            AND json_type(receipt_grants_json,'$[0].Granted')='integer' AND json_extract(receipt_grants_json,'$[0].Granted')=1,0))
```

### local_item_assets

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `character_id` | `INTEGER NULL REFERENCES local_entry_characters(id)` | BIGINT（有符号） |
| `instance_id` | `TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*' AND instance_id<>'00000000000000000000000000000000')` | VARBINARY(32) |
| `template_json` | `TEXT NOT NULL CHECK(json_valid(template_json))` | LONGBLOB |
| `count` | `INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295)` | BIGINT（有符号） |
| `location` | `INTEGER NOT NULL CHECK(location IN (0,2,3,7,12,38,44,45,255))` | BIGINT（有符号） |
| `slot` | `INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `attributes_json` | `TEXT NOT NULL CHECK(json_valid(attributes_json))` | LONGBLOB |
| `raw119` | `BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119)` | VARBINARY(119) |
| `detail` | `BLOB NOT NULL CHECK(typeof(detail)='blob' AND length(detail)<=65536)` | MEDIUMBLOB |

表级约束

```sql
CHECK((location IN (12,44,45) AND character_id IS NULL)
        OR (location NOT IN (12,44,45,255) AND character_id IS NOT NULL) OR location=255),
CHECK(location<>44 OR (slot BETWEEN 0 AND 23 AND count=1
        AND COALESCE(json_extract(template_json,'$.FateCollection'),0)=1
        AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2)),
CHECK(COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=0 OR
        (COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=1
        AND json_type(template_json,'$.AccountCommonInventory')='true'
        AND COALESCE(json_extract(template_json,'$.FateCollection'),0)=0
        AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2
        AND json_type(template_json,'$.StackLimit')='integer'
        AND json_extract(template_json,'$.StackLimit') BETWEEN 1 AND 4294967295
        AND location IN (45,255) AND typeof(count)='integer' AND count BETWEEN 1 AND 2147483647
        AND count<=COALESCE(json_extract(template_json,'$.StackLimit'),0))),
CHECK(location<>45 OR (typeof(slot)='integer' AND slot BETWEEN 0 AND 49
        AND COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=1)),
UNIQUE(character_id,location,slot),
CHECK(location<>7 OR (slot BETWEEN 216 AND 271 AND COALESCE(json_type(template_json,'$.PetConsumable'),'null')='true' AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2)),
CHECK(location<>38 OR (slot BETWEEN 0 AND 55 AND count=1 AND COALESCE(json_extract(template_json,'$.Kind'),-1)=1 AND COALESCE(json_type(template_json,'$.WornSlotIsNative'),'null')='true' AND COALESCE(json_extract(template_json,'$.WornSlot'),-1)=32))
```

### local_name_reservations

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `name_key` | `TEXT PRIMARY KEY` | VARBINARY(120) |
| `character_id` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `expires_at` | `INTEGER NOT NULL CHECK(expires_at>0)` | BIGINT（有符号） |

### local_shared_material_assets

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `instance_id` | `TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*' AND instance_id<>'00000000000000000000000000000000')` | VARBINARY(32) |
| `template_json` | `TEXT NOT NULL CHECK(json_valid(template_json))` | LONGBLOB |
| `count` | `INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295)` | BIGINT（有符号） |
| `slot` | `INTEGER NOT NULL CHECK(slot BETWEEN 363 AND 374)` | BIGINT（有符号） |
| `attributes_json` | `TEXT NOT NULL CHECK(json_valid(attributes_json))` | LONGBLOB |
| `raw119` | `BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119)` | VARBINARY(119) |
| `detail` | `BLOB NOT NULL CHECK(typeof(detail)='blob' AND length(detail)<=65536)` | MEDIUMBLOB |

表级约束

```sql
PRIMARY KEY(account,slot),
CHECK(COALESCE(json_extract(template_json,'$.TemplateId'),0)=CASE slot
        WHEN 363 THEN 3033 WHEN 364 THEN 3034 WHEN 365 THEN 3035
        WHEN 366 THEN 3036 WHEN 367 THEN 3037 WHEN 368 THEN 3262
        WHEN 369 THEN 10100115 WHEN 370 THEN 10100116 WHEN 371 THEN 10099773
        WHEN 372 THEN 10099774 WHEN 373 THEN 10099775 WHEN 374 THEN 10158124 END)
```

### local_weapon_assets

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `account` | `TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account)` | VARBINARY(16) |
| `character_id` | `INTEGER NULL REFERENCES local_entry_characters(id)` | BIGINT（有符号） |
| `instance_id` | `TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*' AND instance_id<>'00000000000000000000000000000000')` | VARBINARY(32) |
| `template_id` | `INTEGER NOT NULL CHECK(template_id BETWEEN 1 AND 4294967294)` | BIGINT（有符号） |
| `quality_seed` | `INTEGER NOT NULL CHECK(quality_seed BETWEEN 1 AND 999999998)` | BIGINT（有符号） |
| `durability` | `INTEGER NOT NULL CHECK(durability>=0 AND durability<=maximum_durability)` | BIGINT（有符号） |
| `maximum_durability` | `INTEGER NOT NULL CHECK(maximum_durability BETWEEN 0 AND 65535)` | BIGINT（有符号） |
| `minimum_level` | `INTEGER NOT NULL CHECK(minimum_level BETWEEN 1 AND 255)` | BIGINT（有符号） |
| `usable_jobs` | `INTEGER NOT NULL CHECK(usable_jobs BETWEEN 1 AND 65535)` | BIGINT（有符号） |
| `resource_hash` | `TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*')` | VARBINARY(64) |
| `location` | `INTEGER NOT NULL CHECK(location IN (0,2,3,12,255))` | BIGINT（有符号） |
| `slot` | `INTEGER NOT NULL CHECK((location=0 AND slot BETWEEN 3 AND 64) OR (location=3 AND slot IN (12,24)) OR (location=2 AND slot BETWEEN 0 AND 263) OR (location=12 AND slot BETWEEN 0 AND 255) OR (location=255 AND slot BETWEEN 0 AND 65535))` | BIGINT（有符号） |
| `raw119` | `BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119)` | VARBINARY(119) |
| `attributes_json` | `TEXT NOT NULL DEFAULT 'null' CHECK(json_valid(attributes_json))` | LONGBLOB |
| `detail` | `BLOB NOT NULL DEFAULT X'' CHECK(typeof(detail)='blob' AND length(detail)<=65536)` | MEDIUMBLOB |
| `weapon_qualification_json` | `TEXT NOT NULL DEFAULT 'null' CHECK(json_valid(weapon_qualification_json))` | LONGBLOB |

表级约束

```sql
CHECK((location=12 AND character_id IS NULL) OR (location NOT IN (12,255) AND character_id IS NOT NULL) OR location=255),
UNIQUE(character_id,location,slot)
```

### next_schema_metadata

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `baseline` | `TEXT PRIMARY KEY` | VARBINARY(64)，目标自有值 |
| `version` | `INTEGER NOT NULL CHECK(version>=1)` | BIGINT，目标自有值 |

### next_schema_modules

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `module` | `TEXT PRIMARY KEY` | VARBINARY(64)，目标自有值 |
| `version` | `INTEGER NOT NULL CHECK(version>=1)` | BIGINT，目标自有值 |

### test_adjustment_state

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `counter_id` | `INTEGER PRIMARY KEY REFERENCES test_counter_state(id)` | BIGINT（有符号） |
| `total_applied` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `operations` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `last_value` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `last_revision` | `INTEGER NOT NULL` | BIGINT（有符号） |

### test_counter_commits

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `counter_id` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `revision` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `request_id` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `delta` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `value` | `INTEGER NOT NULL` | BIGINT（有符号） |

表级约束

```sql
PRIMARY KEY(counter_id,revision)
```

### test_counter_state

| 字段 | SQLite 声明（去掉字段名） | MySQL 目标表示 |
| --- | --- | --- |
| `id` | `INTEGER PRIMARY KEY` | BIGINT（有符号） |
| `value` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `revision` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `last_request` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `last_delta` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `epoch` | `INTEGER NOT NULL` | BIGINT（有符号） |
| `owner` | `TEXT NOT NULL` | VARBINARY(32) |

# M01 SQLite 调用方、SQL 与测试迁移清单

源码基线 `67842208`。列出的目标测试仍须在对应步骤实施和运行。字段、索引、触发器及源结构复现见 [SQLite 源结构](SQLiteSourceContract.md)。

## 存储入口与调用方

| Game 接口或 Host 入口 | 旧实现或调用路径 | 目标测试归属 |
| --- | --- | --- |
| `IStateStore` | `SqliteStateStore.cs`，Foundation 的初始化、批写与单键读 | M02/M03 模块独立初始化、批写原子性、非空全键、失效后冷读 |
| `ICounterStore` | `SqliteStateStore.Counter.cs`，打开租约、增量及永久提交凭据 | M03 epoch、精确有符号值、重复请求、回执和回滚 |
| `IAdjustmentStore` | `SqliteStateStore.Adjustment.cs`，需要 Counter，复用计数事务 | M03 共同提交、跨行失败、断线与过时 owner |
| `ILocalEntryStore` | `SqliteStateStore.LocalEntry.cs`，初始化、登录/退出租约、角色创建、选角与位置、进城准备写 | M03 账号和角色栅栏、名称/槽位/分配器、真实 TCP 冷读 |
| `ILocalAssetsStore` | `SqliteStateStore.LocalAssets.cs`、`Abaddon`、`AssetRows`、`Carrying`、`SpecialAssets`、`GameplayJson`、`ReceiptJson`、`CharacterServices`、`Premium`、`FateExchange`、`BattlePass`、`BattlePassProgress`、`LocalCommunicator`、`LocalTeleport` 等同前缀 partial | M04 聚合保存、资产身份、钱包、玩法/回执原字节、跨模块原子性、计划复验及永久回执 |
| `ILocalPlayerMailStore` | `SqliteStateStore.PlayerMail.cs`，使用资产事务读取收件者及修改双方状态 | M04/M05 原 UID 保留、两角色升序锁、寄送/领取/过期/重放及数据库重开 |
| `ILocalCharacterRenameStore` | `SqliteStateStore.CharacterRename.cs`，旧名保留及改名准备写 | M03/M04 旧名保留期限、ASCII 名键、并发争用与账号租约 |
| `ReadOwnedItemTemplateIdsAsync` | `SqliteStateStore.AssetTemplates.cs`，`Program.cs` 在预热资产资源时调用 | M05 普通/特殊/保留资产模板都进入预热，存储接口化 |
| `BindWeaponTemplates`、`BindBattlePassDefinition` | `SqliteStateStore.cs`、`WeaponTemplates`、`BattlePassProgress`，`Program.cs` 绑定预热目录和战令定义 | M05 绑定时序及恢复解析与已有 Host 路径一致 |
| Host/GM 离线接口 | `Program.cs`、`GmWebStore.cs`、`GmClientIndexCommand.cs`、`GmWebCommand.cs`、`EffectiveConfiguration.cs`、`InputPreflight.cs`、`ReleaseDatabaseCommand.cs`、`ReleaseDatabaseSeed.cs` | M05/M07 取消 Host 直连和 .db 文件身份，目录使用共享只读接口，重测 GM/API、READY、发布首次 CERA |
| 运行、备份、发布和配置边界 | `Tool/Build-LocalCandidate.ps1`、`Tool/Local-Run.ps1`、`Tool/Publish-Original.ps1`、`ClientTools/LauncherUI/LauncherStartup.cs`、`wwwroot/mock-bridge.js`、`Tool/Check-PublicSource.py`、`Tool/Test-GmWeb.py`、`Tool/Test-TestEntry.ps1`、`Server/Tool/Test-Source.ps1`、`.forgejo/workflows` | M05/M07/M09 配置使用逻辑库、故障明确、备份/恢复独立验证、运行和发布依赖无 SQLite |

原 `Storage` 有 22 个 `SqliteStateStore*.cs`、21 个 `SqliteSchemaMigrations*.cs`，另有 `SqliteWindowsLoader.cs`、`ReleaseDatabaseSeed.cs`、`LocalGmMailOutbox.cs`。历史迁移和 Windows 路径加载器由离线导入工具拥有。GM 文件意图队列继续由原 owner 管理，按迁移身份和永久回执对账。

## 运行 SQL 方言盘点

| 源位置 | 翻译和验收 |
| --- | --- |
| `SqliteStateStore.cs`、`Counter.cs` | `ON CONFLICT … excluded` 基础状态和计数租约 upsert。分别验证插入、已有相同值、更新、批回滚；保持 epoch 只推进一次。 |
| `Adjustment.cs`、`LocalAssets.cs`、`Premium.cs` | adjustment、商城计数和战令快照 upsert。写入原事务，验证行数语义、写前状态和回执。 |
| `CharacterRename.cs`、`CharacterServices.cs`、`Premium.cs` | 保留名、八槽服务和契约的条件冲突更新。以锁内分支或真实条件 UPDATE 实现，保留 `WHERE expires_at=$before` 等条件。 |
| `LocalAssets.cs` | `MAX(next,$minimum) … RETURNING next-1` 改为加锁读取后更新，SQLite 双参数标量 `MAX` 的含义是取较大者。边界测试 `uint.MaxValue` 和耗尽标记。 |
| `LocalEntry.cs`、`LocalAssets.cs`、`Counter.cs`、`Adjustment.cs` | WAL/PRAGMA、SQLite 即时写事务和 SqliteException 分类换成 MySQL 一致读快照、锁顺序、可判定未提交及未知 COMMIT 分开处理。 |
| `ReceiptJson.cs`、`GameplayJson.cs` | `PRAGMA mmap_size`、SQLite 增量 BLOB 和按 rowid 原位改写换成原事务内的完整字节读写或有界后缀操作；回读精确字节，缓存只复用解析。超过原 32 MiB 预算也保留历史。 |
| `SqliteSchemaMigrations*.cs`、`ReleaseDatabaseSeed.cs` | `sqlite_schema`、各类 `PRAGMA`、`sqlite_sequence`、`typeof`、`GLOB`、SQLite JSON 标量、日期、字符串拼接、`RAISE`、视图触发器和临时延迟 FK 留在旧档工作副本。MySQL DDL 失败在迁移步骤恢复，旧链 DDL 原子回滚继续独立测试。 |
| `AssetRows.cs`、`SpecialAssets.cs` | 跨表 UID、账号仓库共享位置、邮件保留和暂存 255 需要在锁定同一事务中检查。SQL UNION 或事后扫描用于复核。 |

二进制键和 JSON/BLOB 参数绑定显式字节与类型。检查 `key` 等标识符、表名大小写、strict SQL 模式、子查询别名、整数返回类型和条件更新匹配行数。

## 已知例外和独有覆盖

文件位于 `Server/tests/Serve100.Tests`。混合文件按用例切分。MySQL 测试使用隔离真实 schema；历史测试只在独立转换测试入口用 SQLite。

| 旧套件或方法 | 目标和仍需覆盖的条件 |
| --- | --- |
| `DatabaseMigrationTests.NewModules` | M02 MySQL 按需建模块、模块依赖、重复初始化。离线夹具保留旧模块版本和初始化顺序。 |
| `HistoricalUpgrade`、`WeaponAssetsUpgrade`、`GameplayAssetsUpgrade`、`SpecialAllocatorUpgrade`、`BagCapacityUpgrade`、`CashPurchaseLimitsUpgrade`、`GameOptionsUpgrade`、`HotkeysUpgrade` | M06 原历史链 v1/2/3/4/5/6/8/9/34 分别升至 35，核对身份、返回点、未初始化 Gameplay、完整资产/选项/热键及回执、旧高水位、重开、重复初始化。 |
| `VersionRejection`、`StructureRejection` | M06 旧版本、列、CHECK/唯一键或模块标记失配拒绝且源一致。M02 独立测试 MySQL 未知/过高版本和缺表/字段/约束。 |
| `ChainRollback`、`CancellationAndGaps`、`WeaponAssetsRollback`、`GameplayAssetsRollback` | M06 失败、取消、版本缺口、外部 owner、故障重试和旧 DDL 原子性。M02 隐式提交的 DDL 步骤中断并重入、错误结构拒绝激活。 |
| `RegisteredExtensions`、`EmptyLocalSeed` | M06 保留受支持的辅助对象及既有租约和余额，导入明确记录或拒绝未知对象。M03 空初始化建立账号，已有结构或记录失配时拒绝。 |
| `AvatarCapacityMigrationTests`、`CashWeeklyCalendarMigrationTests`、`ItemQuickSlotMigrationTests`、`MedalDropTests.Migration`、`PersonalCargoMigrationTests`、`RevivalMigrationTests*`、`ZeroDurabilityMigrationTests` | M06 旧格式兼容、精确槽和 UID、受保护辅助对象、取消/失败和可重入。迁移结果经 M04 冷读；独立玩法/资源用例仍按原分组。 |
| `LocalCharacterSlotTests.Migration`、`LocalCrystalPremiumTests.Migration*`、`OffhandWeaponTests`、`OculusGuideBindingTests`、`PetBagTests`、`PetConsumableTests`、`SharedMaterialStorageTests`、`FateStorageTests.Upgrade/Rollback`、`FateExchangeStorageTests.Upgrade/MigrationFailures` | M06 主线及已发布分支、旧列/槽/容器、行和高水位、已删除历史角色、外部 owner、完整故障回滚。购买、约束、落位、跨角色、过期和冷读进入 M03/M04，字节与纯规则无库。 |
| `LocalWeaponTests.Migration` | M06 老穿戴到真实资产和 core 位置；事务发奖故障单独归 M04。`Wire` 无库，`Constraints/Tcp` 归 M04。 |
| `GameplayAssetsTests.ReceiptMigration` | M06 旧紧凑 JSON 到独立回执行逐字节、空占位、保护触发器及全链故障保留。 |
| `GameplayAssetsTests.ReceiptJson`、`GameplayJson`、`GameplayMemo` | M04 精确字节、同长度外部变更、缓存超限、未知字段、重复/丢失响应、提交失败。SQLite 原位优化断言换为对应的正确性验证和独立性能记录。 |
| `FateExchangeStorageTests.Purchases/WriteFailures/PreparedRollback`、`Level100ProgressionTests.Restore/Rollback`、`CommitDiagnosticTests`、`PublicationTests`、`SharedBoundaryTests` | M03/M04 原子回滚、持久重开、不明提交、旧 owner、触发器篡改、JSON U64 事实。以 MySQL 连接断开或注入 COMMIT 结果覆盖 SQLite 特有 deferred-COMMIT 故障对应的业务状态。 |
| `ReleaseDatabaseSeedTests.Fresh/Refused` | 旧 SQLite 发布建库器及两个调用用例退役。`MySqlReleaseInitializationTests` 六项覆盖首次 1,000,000 CERA、空角色、精确标记、已有或迁入库拒绝、已消费余额保持、维护权竞争、取消及晚期失败整笔回滚。离线 `SourceSnapshotSealTests.RejectsUnsafeInputAsync` 保留已有文件和 WAL/SHM/journal 侧车不覆盖。原 `Command` 继续在无库 basic 检查旧建库命令及互斥参数拒绝、目录未创建。 |
| `SqlitePathBoundaryTests.Matrix` | M06 在转换器的 `SourceSnapshotSealTests` 覆盖 Windows 源路径 251–260 字符的 journal/WAL、未提交行隔离和一致备份。M05/M09 通过 MySQL Host 启停、TCP 事务和发布候选测试覆盖正式入口。 |
| `ArchitectureTests` | 无数据库。继续检查五项目、禁止 Game 直接引用 SQL、MySqlConnector 引用边界及发布输出依赖。 |
| `GmWebTests`、`LocalGmHostTests*`、`LocalGmCeraTests*`、`PlayerMailTests`、`CommerceIntegrationTests.PlayerMail` | M04/M05 实际数据库，覆盖跨角色 UID、重复邮件、过期与取回、在线/离线意图、回执对账、不明结果、角色目录不可用时的 UI 状态。 |
| `LifecycleTests`、`BatTests`、`Tool/Test-GmWeb.py`、`Tool/Test-TestEntry.ps1` | M05/M09 真实启动路径、READY 前初始化、实例隔离、停止/失败/重开、测试环境缺失失败。纯参数、路径、脱敏用例无数据库。 |
| `BatTests.RootEntries/UnsafeCounterConfiguration/LongNativeSqlite` | 根 TEST/MANAGE 参数、STOP 别名及五种配置拒绝保留为无凭据 basic。根 START/MANAGE Stop、带空格路径、长 Host/PVF 路径及真实 Counter 重启迁入 `MySqlBatStartStop`。冷读核对 40→37、revision/request/delta/epoch、有序回执、两个独立库世代和写锁释放。旧原生 SQLite DLL、文件及侧车覆盖由离线转换器路径矩阵承担。 |
| `Tool/Test-GmWeb.py` 的 HTTP 合同 | 合并到真实 Host 的 `MySqlGmIdentityTests`。覆盖网页启动、逻辑来源、角色列表、旧路由、同源、令牌、输入拒绝和不可用状态。 |
| `LifecycleTests.Sqlite` | `MySqlFoundationTests` 覆盖冷读、批写故障整笔回滚、空键拒绝及取消。独立物理连接用 `FOR UPDATE NOWAIT` 核对持久字节并证明行锁已释放。 |
| `LocalEntryTests` 及其 partial | 九项无库协议、布局及合成资源留在 basic/portable。33 项真实 TCP 和持久化进入 full 的 `LocalEntryMySql`，保留热键 1/1399 字节、372 字节选项、角色容量、接管、拒绝零写入、回滚和新租约重启。真实 MySQL SIGNAL 覆盖准备失败，真实已准备事务的明确提交前故障覆盖原延迟外键业务回滚。十六职业的实际 PVF 分支创建和重连继续属于原 full 资源组。 |
| `LocalCharacterRenameTests` | 原四项发放、改名、owner 和处理器保存进入 `LocalCharacterRenameMySql`。Wire 保持无库，Actual 保持原 full 资源边界。补充的 `MySqlLocalEntryIdentityTests` 独立检查保留名回滚、UTF-8/二进制键、删除最高 ID 后递增与耗尽，以及实际竞争连接的账号行锁屏障和失败释放。 |
| `LocalGameplayRulesTests` 及其 partial | 原 basic 48 项拆为 22 项无库和 `LocalGameplayRulesMySql` 的 26 项真实 MySQL。三项实际 PVF 继续在原 full 组，其中智慧商品任务使用 MySQL。所有 1,127 处 Check 和 38 处 SkillError 保留。NPC 的准备 SQL 故障与明确提交前故障分别验证，冷读 JSON/BLOB 原字节、任务药水快捷栏精确位置、奖励、回执及 owner 均保持独立检查。 |
| `AssetsTests` | 八项规则、协议及假 store 发布检查留在无库组。五项存储/TCP 进入 `AssetsMySql`，保留确定 UID、全部 119 字节、数据库触发器篡改后的回滚和新租约世代重启。初始资产同时登记真实全局 UID 索引并由正常 store 冷读。 |
| `LocalPremiumTests` | 两项无库期限/协议与通知投影继续 basic/portable。四项真实权益事务进入 `LocalPremiumMySql`，保留消费、续期、过期穿戴、旧 owner、混合购物车和伪造计划拒绝。原有霸王契约普通装备穿戴漏用等级规则在 SQLite 基线复现，修复复用 `LocalPremiumRules.AllowsLevel`，另核对显式禁用契约时仍拒绝。 |
| `LocalSkillMasterTests.Storage` | 唯一持久化用例迁入 `LocalSkillMasterMySql`，其余三项规则/合成资源保持无库，Actual 保持原 full 资源入口。真实 MySQL 验证权益插入 SQL 故障、丢弃准备、续期、原字节、独立技能页的 SP/TP 退款、伪造计划和重连。 |
| `LocalSkillStyleIntegrationTests` | 四项处理器与存储用例全部迁入 full 的 `LocalSkillStyleMySql`。独立 MySQL SIGNAL 和真实已准备事务的明确提交前故障均回滚事务内标记、双技能页、钱包和回执，保留准备/提交/释放计数、会话状态及完整原生帧。关联纯规则由既有 `LocalSkillStyleStateTests` 覆盖，basic 的数据库用例筛选明确报空匹配。 |
| `LocalSkillStylePurchaseTests` | 两项目录/预算/满背包纯规划保持无库，满背包使用原等价明确输入。两项购买事务与一项真实处理器保存进入 `LocalSkillStylePurchaseMySql`，验证完整支付、混合权益、回滚、原技能页、普通和时装 UID、重放及冷读。Actual 资源方法保留原 full 边界。 |
| `BattlePassTests` | 六项购买、领取、通知及最高等级奖励用例进入 `BattlePassMySql`。Wire 与已购买商城代码向量保持无库，Actual 保留 full 资源入口。真实 SQL 故障、完整奖励与原 UID、重复及冷读检查保留。旧容量向量补齐原普通背包外的六个快捷栏，保持仅一份奖励可容纳的明确输入。 |
| `InventoryExpansionTests` | 服务资源规则保持无库。扩容顺序、重复、SQL 回滚、余额不足及原生 TCP64 通知进入 `InventoryExpansionMySql`，保留冷 owner 读回。 |
| `RewardCarryingTests` | 两项任务奖励承重测试改用隔离 MySQL，仅在 full 入口注册。保留升级后的合法承重、超限拒绝及存档回读。 |
| `LocalEntryHostTests` | full 的实际资源、带空格路径 BAT 启停、原生 TCP 和冷重启用例改用同一隔离 MySQL 库。新角色走选角阶段的原生 C143 完成/跳过开场后进普通城镇。保留六轮普通进城、未知任务拒绝和完整数据库前后对照。 |
| `LocalGmSpecialTests` | 三项装扮、宠物、神器发放、回执回滚和拒绝覆盖改用隔离 MySQL。保留同意图重试、冷读身份、穿戴位和宠物序号。 |
| `LocalTeleportTests` | 资源和原生/旧版协议向量无库。药剂消耗、位置变化、SQL 回滚、冷却、重放和旧 owner 拒绝进入 `LocalTeleportMySql`。 |
| `PersonalCargoMigrationTests`、`AvatarCapacityMigrationTests`、`PetBagTests.Migration` | 五项旧结构用例归入离线转换器，保留 DDL 回滚、取消、兼容对象、旧槽位、身份及未知字段。原宠物协议留在无库入口，新角色的默认装扮扩容在 `MySqlLocalEntryTests` 创建和冷读时核对。 |
| `LocalGmHostTests` | 真实监听 readiness 留在无库入口，八项合成 CLI/管道/TCP 进入 `LocalGmHostMySql`，四项实际 PVF 进入 `LocalGmHostActualMySql`。保留目标逻辑库、原 OperationId、邮件 UID、失败零写入及冷重连。 |
| `LocalAncientHeroLuckyBoxTests`、`LocalAncientHeroLuckyBoxStorageTests` | 十连和冻结证明用例保持无库。限制、回滚、取消、奖励、重放、账号能量和切角冷读在隔离 MySQL 上运行。 |
| `GameplayFullFlowTests`（含 Tournament partial） | 25 项迁入既有 `GameplayFullFlowMySql`，共 28 项。保留实 TCP、故障、冷读与原生向量，实际 Episode 继续经 `DplQuestTicketTests` 的 full 入口验证。 |
| `CommerceIntegrationTests`、`SpecialAssetsIntegrationTests` 及调用方 | 109 项合成数据库回归分入 32 个 full MySQL 组。三个实际资源事务及一个只读资源用例保留原 full 入口。保留 36 项无库规则、60 个真实 SQL 故障、完整 UID/序号、重放、断线、同库冷恢复和角色切换；同文件中其余六个旧故障点各归原用例，继续迁移。 |
| `LocalCharacterSlotTests` | 购买、扣款回滚、重放、旧 owner 与容量 100 的实际建角进入 `LocalCharacterSlotMySql`。N66/N2 向量无库，v28 结构、子表、视图、触发器与发号高水位归离线。 |
| `DatabaseMigrationTests` | 原 17 个 SQLite 历史结构用例及冻结 DDL 归离线入口。三个暂留的普通测试调用共同的历史种子，旧结构测试组从普通选择器移除。 |
| `AssetCarryingTests`、`WestCoastSaleTests` | 五项商人出售、承载限制、拾取翻牌、旧超限资产及位置栅栏进入隔离 MySQL。场景和容量规则仍为无库，西海岸实际资源入口保留。 |
| `FateExchangeGameTests`、`FateExchangeTcpTests`、`FateRewardBoxGameTests`、`FateRewardBoxTcpTests`、`FateStoryCloseTests`、`FateRulesTests` | 31 项交易、收取、选择、原生 TCP、剧情结束和回执故障进入独立 MySQL 组。原九项兑换存储回归和规则用例保留，两项 v13 历史结构和冷重登迁至离线。 |
| `CommonInventoryTests`、`FateBoxTests`、`FateIntroductionTests`、`FateStorageTests` | 12 项持久化进入 full 专用 MySQL 组。保留真实账号行锁、取消后原计划重试、四种原生约束拒绝、领取溢出、提交不明和原 UID。五项纯规则保留，四项历史背包、收藏及迁移回滚移至离线。 |
| `EquipmentAssetsTests` | 五项 MySQL 事务和原生 TCP 保留精确槽位、UID、119 字节核心、宠物序号、归城及故障冷读。三个纯用例留在 basic/portable，槽 32 勋章的夹具走原生容器 38。 |
| `QuestCinematicTests`、`QuestTicketTransactionTests` | 七项 MySQL 用例保留动画回调和任务票的真实 SQL 回滚、未知提交、拒绝、重放及新 owner。3158 独立资源和协议向量继续无库验证。 |
| `MainlineQuestionTests` | 两项 MySQL 用例保留全部五个选项分支、原生回执故障、冷读和录制器路由，两项纯向量继续无库验证。 |
| `DungeonDropIntegrationTests`、`DungeonDropTests` | 36 项改用隔离 MySQL，保留掉落 UID、SQL 故障、冷重连、原生 TCP、临期和特殊资产。两个纯用例继续无库验证。 |
| `DplQuestTicketTests`、`QuestTicketResourceTests`、`MainlineCinematicTests` | 三项持久化改用隔离 MySQL，保留匹配 PVF 的 6413 普通接取与 4 张完成券、副本电影事务、SQL 故障、资格和冷读。原纯规则和只读资源入口独立。 |
| `MainlineCommunicatorTests`、`QuestCallbackReplayTests` | 八项 MySQL 用例保留普通会面、传送、过去任务、回调无写与原生 TCP。位置字段由实际 UPDATE 赋值记录和独立持久读回核对，保留拒绝、重放与故障恢复。 |
| `DungeonCombatTests`、`DungeonPassiveCombatTests`、`MainlineApcTests` | 25 项 MySQL 用例保留 3 个触发器、跨房间、授权同伴、宽对象身份、无奖励来源及冷读。七个纯用例留在无凭据入口。 |
| `QuestDungeonCompletionTests`、`MainlineQuestDropTests` | 21 项任务结算和九项主线掉落合成事务、两项匹配 PVF 结算进入 MySQL。保留原生 C31/C143、触发器、所有权、回执、原 UID、冷读及提交结果不明。只读 PVF 和语法用例留在原入口。 |
| `GameplayAssetsTests.GameplayJson`、`GameplayMemo`、`ReceiptJson` | 六项玩法和回执 JSON 迁入 MySQL，保留大字段、原始历史、同长度外部改写、SQL 回滚、原生观察和冷读取证。 |
| 装扮合成、能力变更、克隆、打孔、染色、徽章与分解 | 原持久化及 TCP 进入各 full 专用 MySQL 组，保留扣减、UID 和核心字节、故障、重放、提交不明与冷读。纯规划用同规则物化独立快照，实际徽章合成独立要求匹配 PVF 和 MySQL。 |
| 宠物喂养、成长、改名、宠物消耗和光环 | 16 项合成事务和一项实际 PVF 宠物幻化进入 MySQL，保留喂养期限、序号、N102、回滚、C507/C857、原 UID 和新 owner。schema17 旧种子和七种结构分支留在离线。 |
| 洞察之眼入场、引导与队伍 | 33 项普通业务迁入 MySQL，覆盖原生 ACK、角色与队伍资格、账本、已知撤销与提交结果不明、冷读及回放。两项历史结构进入离线。 |
| 修理、丢弃、赛丽亚、仓库阶段及扩容券 | 12 项原持久化与处理器迁入 MySQL，保留精确槽位、数量、钱包、UID、SQL 故障、原生回包和冷读。规则与匹配 PVF 资源独立验证。 |
| 恢复药剂、状态药剂、HP/MP 服务、复活及玩法货仓 | 15 项持久化与 TCP 进入 MySQL，保留原生字节、定时、回执、回滚、续租和所有者栅栏。货仓纯规划继续无库验证，药剂匹配 PVF 独立校验。 |
| 城镇移动及回城、洞察首领与商店、共享材料 | 60 项业务与事务进入 MySQL。城镇 v1 部分元组和共享材料 v8 历史结构移至离线。继续验证进城 Mode1、命名锁续租、角色与资产字节、SQL 故障及冷读。 |
| 袖珍罐、品质盒、带钥匙随机盒、APC 药剂、技能材料、疲劳道具 | 25 项在线测试进入 MySQL。纯封包和规则留在无凭据套件，实际 PVF 独立加载。保留 C27/C81/C1122/C507、槽位和 UID、冷读及故障回滚。 |
| 洞察布局、撤退、修理、仪式及结算，晶体偏好、战令社交/战斗，武器 | 51 项在线测试进入 MySQL。武器历史 v1 用例进入离线。保留受控 SQL 故障、真实预写撤销、提交不明、原始回包、槽 12 字节、角色隔离及冷重登。 |
| `ItemQuickSlotMigrationTests`、`ZeroDurabilityMigrationTests`、副手和晶契约历史 | 八项独有的结构用例归离线。原 schema26 同时由独立组及 `LocalGmGameTests` 转发，离线执行一次。副手两项、晶契约购买和 GM 限时来源进入隔离 MySQL，零耐久纯解析和实际晶契约入口保留。 |
| `CashAccountCargoTests`、`CashAvatarCapacityTests`、`CashCargoTests` | 四项开仓及扩容 SQL 故障、回滚、跨角与极限容量迁入各自既有 MySQL 组，原四项 TCP 同组复验，三项资源规则继续无库。 |
| `FateHostTests` | 全部 15 项原生 TCP 进入 `FateHostMySql`，保留准确拒绝、回放、故障和重连。 |
| `LocalDungeonSettlementTests`、Abaddon、Ruby、Storm Lane 调用组 | 49 项直接和 23 项调用方合成事务进入 MySQL，原八项纯规则和九项实际资源入口保留。59 处 SQL 故障与原触发表、时机和条件一致。原未注册的历史路线单独核对。 |
| `AccountCargoGoldTests`、`CashGoldPurchaseTests` | 三项账户金库与混合扣款事务进入已有 MySQL 组，原两项 TCP 复验。额度和资源向量保持无库，金库 v30 结构使用精确历史版本归离线。 |
| `MySqlAssetConcurrencyTests` | 补充真实 1205 锁等待与 1213 死锁，并以独立观察连接确认业务连接等待收件角色 2。发送/接收两侧 revision 冲突各由另一物理事务引入。逐表原字节、双方余额、UID、邮件和回执冷读、行锁释放及已知回滚后的原冻结意图重试均独立检查。 |
| 游戏交易、任务、副本及真实 TCP 测试 | M04/M09 用真实 MySQL，保留中途 SQL 故障、预备放弃、过时 epoch/revision、断线重连、消费拒绝不扣款、原冻结随机结果、不重复奖励及全量冷读。 |
| 纯规则/协议/资源测试 | 按实际调用链。无 Store、SQL、Host 数据库写入或冷读的用例保持无库。真实 PVF/回放用例继续沿原资源边界。 |

## 可重现的文件级扫描

在基线工作树的仓库根运行。第一条输出是下文路径清单的入口，第二条补查通过其他 helper、Host 和配置传递的依赖。以 `Program.cs` 注册的组为入口，根据上表切分同一文件中的场景。

```powershell
git grep -l -I -E 'Sqlite|SQLite|sqlite_schema|sqlite_sequence|HistoricalLocalDatabase' 67842208 -- 'Server/tests/Serve100.Tests/*.cs'
git grep -l -I -i -E '([.]db[^a-z]|runtime[/\\]data|Sqlite|StoppedDataBackup|DatabasePath)' 67842208 -- 'Server/tests/*' 'Server/Tool/*' 'Tool/*' 'ClientTools/*' '.forgejo/*'
```

源码文本直接命中的 257 个测试文件。显式例外按上表迁移，其余有数据库调用的用例进入真实 MySQL。

~~~text
AbsoluteAvatarTests.cs
AccountCargoGoldTests.cs
ArchitectureTests.cs
AssetCarryingTests.cs
AssetsTests.cs
AvatarCapacityMigrationTests.cs
AvatarCloneMoveTests.cs
AvatarCompoundTests.cs
AvatarDyeTests.cs
BatTests.cs
BattlePassCombatProofTests.cs
BattlePassMissionStorageTests.cs
BattlePassTests.cs
BuffRegistrationTests.cs
BuiltInPotionTests.cs
CargoStageGiftTests.cs
CashAccountCargoTests.cs
CashActionSourceTests.cs
CashAvatarCapacityTests.cs
CashAvatarPeriodTests.cs
CashAvatarTradeTests.cs
CashCargoTests.cs
CashCommunityMaterialTests.cs
CashCouponPurchaseTests.cs
CashFatigueProtocolTests.cs
CashFatiguePurchaseTests.cs
CashFreeWeeklyPurchaseTests.cs
CashGoldPurchaseTests.cs
CashMonthlyPurchaseIntegrationTests.cs
CashMonthlyPurchaseTests.cs
CashNameTagIntegrationTests.cs
CashOrdinaryPurchaseTests.cs
CashOwlPurchaseTests.cs
CashPetCapsulePurchaseTests.cs
CashPetPurchaseIntegrationTests.cs
CashWeeklyCalendarMigrationTests.cs
CommerceIntegrationTests.AuraGifts.cs
CommerceIntegrationTests.AvatarBox.cs
CommerceIntegrationTests.CashAvatar.cs
CommerceIntegrationTests.CashCart.cs
CommerceIntegrationTests.CashGifts.cs
CommerceIntegrationTests.CashPackageUse.cs
CommerceIntegrationTests.CashProducts.cs
CommerceIntegrationTests.EquipmentCraft.cs
CommerceIntegrationTests.EquipmentRepair.cs
CommerceIntegrationTests.ExperienceItems.cs
CommerceIntegrationTests.GiftBoxUsageTests.cs
CommerceIntegrationTests.GiftBoxes.cs
CommerceIntegrationTests.GiftLifetimes.cs
CommerceIntegrationTests.GiftRestrictions.cs
CommerceIntegrationTests.GiftWeeklyCalendar.cs
CommerceIntegrationTests.GoldExpansion.cs
CommerceIntegrationTests.InventoryDiscard.cs
CommerceIntegrationTests.ItemQuickSlots.cs
CommerceIntegrationTests.LegacyGiftSource.cs
CommerceIntegrationTests.LevelTickets.cs
CommerceIntegrationTests.MagicSeal.cs
CommerceIntegrationTests.PlayerMail.cs
CommerceIntegrationTests.Potions.cs
CommerceIntegrationTests.RandomGiftBoxes.cs
CommerceIntegrationTests.SharedCubeSale.cs
CommerceIntegrationTests.SortOrders.cs
CommerceIntegrationTests.SupportGifts.cs
CommerceIntegrationTests.cs
CommitDiagnosticTests.cs
CommonInventoryTests.cs
ContainerCouponTests.cs
CounterTests.cs
DatabaseMigrationTests.cs
DuelTrainingPersistenceTests.cs
DungeonCombatTests.EnemyOnlyRoom.cs
DungeonCombatTests.cs
DungeonCommerceTests.cs
DungeonDropIntegrationTests.Burst.cs
DungeonDropIntegrationTests.cs
DungeonDropTests.Artifacts.cs
DungeonDropTests.Timed.cs
DungeonDropTests.cs
DungeonLuckTests.cs
DungeonPassiveCombatTests.Quest3627.cs
DungeonPassiveCombatTests.Quest5947.cs
DungeonPassiveCombatTests.Quest5964.cs
DungeonPassiveCombatTests.Standalone.cs
DungeonPassiveCombatTests.cs
EmblemCompoundTests.cs
EmblemPurchaseTests.cs
EquipmentAssetsTests.cs
EquipmentCraftTests.cs
EquipmentRepairTests.cs
ExperienceBookTests.cs
ExperienceItemProtocolTests.cs
ExperienceItemTests.cs
FateBoxTests.cs
FateExchangeGameTests.cs
FateExchangeStorageTests.cs
FateExchangeTcpTests.cs
FateHostTests.cs
FateIntroductionTests.cs
FateRewardBoxGameTests.cs
FateRewardBoxTcpTests.cs
FateRulesTests.cs
FateStorageTests.cs
FateStoryCloseTests.cs
FatigueItemProtocolTests.cs
FatigueItemTests.cs
FrostGateTests.cs
GameplayAssetsTests.GameplayJson.cs
GameplayAssetsTests.GameplayMemo.cs
GameplayAssetsTests.ReceiptJson.cs
GameplayAssetsTests.ReceiptMigration.cs
GameplayAssetsTests.cs
GameplayFullFlowTests.BuffRegistration.cs
GameplayFullFlowTests.DuelDialogue.cs
GameplayFullFlowTests.DuelQuests.cs
GameplayFullFlowTests.DuelSkills.cs
GameplayFullFlowTests.DungeonSkillSlots.cs
GameplayFullFlowTests.EpisodeLogin.cs
GameplayFullFlowTests.NewCharacterRevivalCoins.cs
GameplayFullFlowTests.SkillAuto.cs
GameplayFullFlowTests.SkillCommands.cs
GameplayFullFlowTests.SkillLocks.cs
GameplayFullFlowTests.TpSkills.cs
GameplayFullFlowTests.cs
GmWebTests.cs
GranForestTests.LevelFeedback.cs
GranForestTests.cs
InventoryDiscardTests.cs
InventoryExpansionTests.cs
ItemQuickSlotMigrationTests.cs
ItemQuickSlotsTests.cs
Level100CapsuleTests.cs
Level100ProgressionTests.cs
Level100RewardBoundaryTests.cs
LevelTicketTests.cs
LifecycleTests.cs
LocalAncientHeroLuckyBoxStorageTests.cs
LocalCharacterSlotTests.cs
LocalCrystalContractHostTests.cs
LocalCrystalContractTests.cs
LocalCrystalPremiumTests.MigrationCompatibility.cs
LocalCrystalPremiumTests.cs
LocalDungeonSelectionReturnTests.cs
LocalDungeonSettlementTests.Cinematic.cs
LocalDungeonSettlementTests.Equipment.cs
LocalDungeonSettlementTests.Experience.cs
LocalDungeonSettlementTests.FakeBoss.cs
LocalDungeonSettlementTests.FriendlyMonster.cs
LocalDungeonSettlementTests.GhentCredits.cs
LocalDungeonSettlementTests.GhentPremium.cs
LocalDungeonSettlementTests.GhentSpecial.cs
LocalDungeonSettlementTests.GhentUnowned.cs
LocalDungeonSettlementTests.MemoryResources.cs
LocalDungeonSettlementTests.MemorySpecial.cs
LocalDungeonSettlementTests.NamedRank.cs
LocalDungeonSettlementTests.Noire.cs
LocalDungeonSettlementTests.Return.cs
LocalDungeonSettlementTests.Ruby.cs
LocalDungeonSettlementTests.RubyClaimViews.cs
LocalDungeonSettlementTests.RubyCompound.cs
LocalDungeonSettlementTests.RubyExtensions.cs
LocalDungeonSettlementTests.StormLane.cs
LocalDungeonSettlementTests.StormLaneHidden.cs
LocalDungeonSettlementTests.Unattributed.cs
LocalDungeonSettlementTests.WisdomStory.cs
LocalDungeonSettlementTests.cs
LocalEntryHostTests.cs
LocalEntryTests.Duel.cs
LocalEntryTests.Hotkeys.cs
LocalEntryTests.cs
LocalGameplayRulesTests.Awakening.cs
LocalGameplayRulesTests.ClassChange.cs
LocalGameplayRulesTests.ClassReplacementTransaction.cs
LocalGameplayRulesTests.ClassTicket.cs
LocalGameplayRulesTests.NpcRange.cs
LocalGameplayRulesTests.QueenHandIn.cs
LocalGameplayRulesTests.QuestMaterials.cs
LocalGameplayRulesTests.SkillLocks.cs
LocalGameplayRulesTests.SnowParent.cs
LocalGameplayRulesTests.TimedQuestRewards.cs
LocalGameplayRulesTests.cs
LocalGmCeraTests.Wisdom.cs
LocalGmCeraTests.cs
LocalGmGameTests.cs
LocalGmHostTests.MailMatrix.cs
LocalGmHostTests.cs
LocalGmSpecialTests.cs
LocalPremiumTests.cs
LocalSkillMasterTests.cs
LocalSkillStyleIntegrationTests.cs
LocalTeleportTests.cs
LocalWeaponTests.cs
MainlineQuestDropTests.cs
MainlineQuestionTests.cs
MedalDropTests.Migration.cs
NativeApcPotionTests.Combat.cs
NativeStatPotionTests.cs
OculusBossDropTests.cs
OculusBossEquipmentTests.cs
OculusCoinTests.cs
OculusCommerceTests.cs
OculusEntryLedgerTests.cs
OculusEntryTests.cs
OculusGuideBindingTests.cs
OculusPartyTests.cs
OculusRepairTests.cs
OculusRetreatTests.cs
OculusRitualTcpTests.cs
OculusRitualTests.cs
OculusSettlementTests.cs
OffhandWeaponTests.cs
PersonalCargoMigrationTests.cs
PetBagTests.cs
PetCareTests.cs
PetConsumableTests.cs
PetRenameTests.cs
PlayerMailTests.cs
PotionTests.cs
Program.cs
PublicationTests.cs
QuestCallbackReplayTests.Past.cs
QuestCallbackReplayTests.cs
QuestCinematicTests.cs
QuestDungeonCompletionTests.Hunt.cs
QuestDungeonCompletionTests.Mixed.cs
QuestDungeonCompletionTests.cs
QuestTicketProtocolTests.cs
QuestTicketTransactionTests.cs
ReleaseDatabaseSeedTests.cs
RevivalMigrationTests.CountdownCoin.cs
RevivalMigrationTests.cs
RewardCarryingTests.cs
ScriptTerminalTransactionTests.cs
SeriaExchangeTests.cs
SharedBoundaryTests.cs
SharedMaterialRulesTests.cs
SharedMaterialSourcesTests.Quests.cs
SharedMaterialSourcesTests.cs
SharedMaterialStorageTests.cs
SkillMaterialConsumptionTests.cs
SkyQuestDungeonTests.cs
SpecialAssetsIntegrationTests.Sort.cs
SpecialAssetsIntegrationTests.cs
SqlitePathBoundaryTests.cs
StatusRecoveryPotionTests.cs
TestSelection.cs
ThirdAwakeningFlowTests.cs
TournamentGameplayTests.cs
TournamentIntegrationTests.cs
TownTransitionTests.Catalog.cs
TownTransitionTests.Range.cs
TownTransitionTests.cs
TutorialTests.cs
WeaponQualificationTests.cs
WestCoastSaleTests.cs
WisdomTests.EntryTcp.cs
WisdomTests.Transactions.cs
ZeroDurabilityMigrationTests.cs
~~~

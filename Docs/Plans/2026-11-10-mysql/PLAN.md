# S9A1：MySQL 替换 SQLite 与历史日志问题修复计划

日期：2026-11-10。源码基线：`78397928`（包含远端 `c7e78433`）。状态为实施中，逐项验收见 [任务清单](tasks.json) 和 [实施记录](NOTES.md)。

## 1. 目标与本轮边界

最终服务端、GM 网页、登录器、正常测试与发布包只使用 MySQL，不保留 SQLite 运行选项、双写或故障回退。现有账号、角色、完整资产、任务、回执、租约历史及身份分配高水位必须保留。SQLite 仅允许存在于独立的一次性旧档转换工具及封存备份中，不随正式运行包交付。

本文件保留最初的任务范围和验收合同。用户随后授权按计划实施，代码、工具及隔离演练按任务验证后本地提交。实际切换前须有经过验证的候选、目标实例身份、备份恢复证据和明确停服窗口。

用户已确认本机已有 MySQL，并选择新增本机独立 MySQL 8.4 正式实例。只读核验的现有实例为 8.0.12，早于 CHECK 约束执行支持。开发演练使用独立 MySQL 8.4.13 及受限测试账号。新正式实例正在配置，M01 须通过明确的连接配置核对服务器身份和权限。参考实现采用 MySQL 8.4 LTS，其他版本按实际功能与驱动兼容性验收。

## 2. 方案选择

| 方案 | 结果与代价 | 结论 |
| --- | --- | --- |
| 原地批量替换 SQLite 类型和 SQL | 无法保留现有事务、DDL 回滚及资产身份语义 | 不采用 |
| 长期双数据库、双写并逐步切流 | 引入两份资产事实、补偿和回执对账，偏离弃用目标 | 不采用 |
| 在开发候选中逐层移植，离线完整导入，一次切换至 MySQL | 可逐模块验证，正式环境始终只有一个写入真相；需要停服窗口 | 采用 |

开发中可用旧版 SQLite 作为对照和旧档导入夹具；最终发布与正常业务测试不依赖它。采用 MySqlConnector 与显式 SQL/事务，保持现有五项目和 Game 接口，不同时引入 ORM 或重设计整个业务模型。MySqlConnector 的具体兼容版本在 M01 固定并记录包锁定结果。

## 3. 已核对的代码范围

存储目录共 46 个文件，其中 `SqliteStateStore*.cs` 22 个、`SqliteSchemaMigrations*.cs` 21 个。初扫源码、工具与测试共 263 个文件引用 SQLite 类型；这不是最终修改文件数，M01 生成完整分类清单。现有 local-entry 结构最新为 v35，不能把这个版本号直接当成 MySQL 结构版本。

| 范围 | 现有入口（仓库根相对路径） | 迁移要求 |
| --- | --- | --- |
| 存储核心 | `Server/src/Serve100.Infrastructure/Storage/SqliteStateStore*.cs` | 新 `MySqlStateStore`，覆盖七个 Game 接口及全部存量模板预热方法 |
| 结构管理 | `Server/src/Serve100.Infrastructure/Storage/SqliteSchemaMigrations*.cs` | 新 MySQL 基线、版本、结构校验和可恢复升级；旧链仅留导入工具 |
| 业务接口与提交 | `Server/src/Serve100.Game/GameSession.cs`、`LocalAssets.cs`、`LocalEntry.cs`、`LocalCommerce.cs` | 保持 owner、epoch、revision、prepared effect、提交后单次发布合同 |
| Host 装配 | `Server/src/Serve100.Host/Program.cs`、`EffectiveConfiguration.cs`、`InputPreflight.cs` | 主库与测试模块库配置；移除具体 SQLite 类型分支，但保留资产模板预热、武器模板及战令定义绑定 |
| GM 与角色目录 | `Server/src/Serve100.Host/GmWebStore.cs`、`GmWebCommand.cs`、`GmClientIndexCommand.cs` | 角色查询移入 Infrastructure 的共享只读接口；保留原发奖命令通路 |
| 登录器 | `ClientTools/LauncherUI/Program.cs`、`LauncherForm.Resources.cs`、`wwwroot/panels.js`、`LauncherStartup.cs` | 删除数据库文件路径/大小假设，显示脱敏逻辑库身份和连接状态 |
| 离线 GM | `Server/src/Serve100.Infrastructure/Storage/LocalGmMailOutbox.cs`、`Server/src/Serve100.Host/LocalGmOperatorService.Outbox.cs` | 保留文件意图队列，迁移时冻结并关联目标库身份、原 OperationId 与永久回执 |
| 发布/备份/启动 | `Tool/Build-LocalCandidate.ps1`、`Local-Run.ps1`、`Publish-Original.ps1`、`Release/Start-Game.ps1`、`Server/src/Serve100.Infrastructure/Storage/ReleaseDatabaseSeed.cs` | 不再打包初始 .db；区分程序回滚和数据恢复，增加可验证 MySQL 备份流程 |
| 测试与 CI | `Server/tests/Serve100.Tests`、`Server/Tool/Test-Source.ps1`、`.forgejo/workflows/windows-basic.yml`、`portable.yml` | 数据库用例用独立真实 MySQL schema；纯规则/协议用例保持无库 |

七个接口：`IStateStore`、`ICounterStore`、`IAdjustmentStore`、`ILocalEntryStore`、`ILocalAssetsStore`、`ILocalPlayerMailStore`、`ILocalCharacterRenameStore`。Game 不引用 MySQL 驱动；连接、SQL、结构和事务留在 Infrastructure。当前玩家邮件是同账号跨角色，本次不扩展跨账号玩法。

## 4. 不可放宽的迁移合同

### 4.1 数据与结构

- 所有业务表使用 InnoDB；维护 MySQL 独立基线、模块版本及 `Preparing/Validated/Active/Failed` 迁移状态。运行端只能接受已核验的结构，未知/过高版本及残缺库拒绝启动，不能当空库补建。
- 初次转换仅写本任务新建的隔离目标 schema。MySQL DDL 会隐式提交，不能宣称多条 DDL 加数据转换可一起回滚。每一步登记输入摘要、步骤版本和结果，完成全量核验后才标记可激活。后续结构升级也必须支持停服、步骤核验和中断恢复；运行账号无 DDL 权限。[MySQL 原子 DDL](https://dev.mysql.com/doc/refman/8.4/en/atomic-ddl.html)
- 账号名键、角色名键、操作 ID 和回执键保持原字节比较规则；名称仍由现有 `NameKey` 仅折叠 ASCII。优先使用有界 VARBINARY；显示文本用 utf8mb4。不要用默认不区分大小写/重音的排序规则代替现有合同，也不要用前缀唯一索引冒充完整键唯一。[排序规则差异](https://dev.mysql.com/doc/refman/8.4/en/charset-binary-collations.html)
- Gameplay/receipt 的权威 JSON 存为原 UTF-8 字节 LONGBLOB，由应用按既有合同解析；保留未知字段、精确大整数和原始回执。首版不改成 MySQL JSON 列、不拆成另一套事件模型。Core119、detail、选项和快捷键也逐字节保留。[MySQL JSON 规范化](https://dev.mysql.com/doc/refman/8.4/en/json.html)
- ID、金币、数量、epoch、revision 逐字段登记有符号性和上限，不经浮点或宽松字符串转换。角色 ID 的 1..65535 边界与旧 AUTOINCREMENT 高水位用同事务有界分配器实现，保留已删除最大 ID 的高水位；不能仅取当前 MAX(id)。宠物序号等独立分配器同样保留。
- SQLite 的部分唯一索引、INSTEAD OF 触发器、延迟外键、ON CONFLICT、RETURNING、增量 BLOB 和 PRAGMA 都要逐项替换。普通/特殊资产跨表 UID、邮件保留 UID、账号仓库及临时 location=255 的约束必须在同一事务成立，临时位置不允许提交。兼容视图不再允许依靠 SQLite 触发器直接改资产，维护工具走正式存储合同。

### 4.2 并发、失败与性能

- 不用 MySQL 默认隔离级别代替业务设计。只读聚合采用一致快照；所有写入路径按统一顺序锁账号栅栏行、角色行（多角色按 ID）、全局分配器/UID 登记和资产行，再核验 owner/epoch/角色 revision/账号 AssetRevision。需要全局身份保护时采用唯一登记或专用锁行，不能仅扫描后插入。具体键与索引在 M01 的字段表中冻结。
- 资产、钱包、任务、邮件及永久操作回执仍使用一条外层连接/事务。准备结束前不发送成功，不另开内层事务等待自身；确定 COMMIT 后才发布内存状态和协议通知。
- 固定连接池上限、连接/命令/锁等待截止及取消策略；初始值由独立负载测试确定并记录。固定 `UseAffectedRows=false`，逐处检查 `ExecuteNonQuery()==1` 的匹配行/CAS语义，禁止通用 INSERT IGNORE 吞掉约束冲突。[连接器选项](https://mysqlconnector.net/connection-options/)
- 死锁与锁超时分开处理：锁超时不能当整笔已回滚；显式回滚并核实连接状态。只有确定未提交的操作才能用原 OperationId、原随机结果和冻结输入有界重试。COMMIT 结果不明仍退休 owner、保留原异常，通过实际库/永久回执恢复，不因断线直接重发奖励。[InnoDB 错误处理](https://dev.mysql.com/doc/refman/8.4/en/innodb-error-handling.html)
- 单游戏实例拥有同一业务库；启动与维护共享数据库级排他身份。专用非池化锁连接配合持久维护状态和栅栏世代；每条正式写事务在同一连接锁定并复验世代行，新世代接管与旧事务串行。丢失锁连接后停止接收新业务；旧事务必须先确定提交/回滚/不明状态，已接管后的旧世代不得再提交。不靠 PID 文本或单机文件锁保护远端数据库。
- 测量登录、进城、跨角色邮件、大回执下击杀/拾取的 p50/p95/p99、分配、连接池等待与锁持有时间。对照同资源同数据的旧版，不预设换 MySQL 就会更快，也不以本轮迁移为由重写无关资源缓存。

### 4.3 配置与工具

- 使用 `Storage:Provider=MySql` 和连接配置引用，明确区分 MySQL Database（逻辑 schema）与备份目录。旧 `Storage:Database=runtime/data/*.db` 在新运行端明确报迁移提示，不静默创建新库或退回 SQLite。
- 本机已有实例只创建明确指定的新业务 schema、隔离测试 schema和最小权限用户，不接管其他库或自动升级 MySQL。连接秘密使用本机受限配置或凭据机制，不提交 Git、不出现在 CLI 参数、网页、日志和发布包。
- 运行、迁移/DDL、备份凭据分离；测试凭据仅允许管理专用测试前缀的 schema，拒绝生产连接身份。需要远程连接时再校验证书、TLS与远端权限，本次不扩展公网运行能力。
- GM sourceIdentity 改用稳定逻辑库 ID、资源身份和迁移来源映射，不包含密码/DSN。旧冻结请求不能直接盲重试到新库；按原 ID 和迁入回执先对账，已提交的只能回读，未提交的才恢复处理。`Queued` 不等于已发放，库不可用不得显示 `Delivered`。
- Release 不打包 next-local.db 或业务凭据；仅在明确全新空库执行一次性初始化，保留原初始账号100万CERA策略及幂等标记，不对迁入库重复补发。安装器区分“已有 MySQL 但不可连”“尚未初始化”“真实空角色”。

## 5. 旧存档导入、切换与恢复

1. M01 确认目标实例版本、server UUID、实际端口、逻辑库名、字符集、时区和权限；只读清单记录源库结构版本及运行归属。禁止自动扫描到一个库就导入。
2. 演练先在独立副本完成。正式窗口取得维护权，停止已核对身份的游戏端、Host、GM写入和后台投递，确认进程/连接退出并阻止自动重启。
3. 用 SQLite Backup API 或已验证的一致快照取得源备份，检查 integrity/foreign keys并记录哈希。WAL 库不能只复制主文件。同时冻结 GM outbox、网页冻结意图、配置身份和切换回执；备份不进入 Git。
4. 只在源备份的工作副本上运行已发布旧版本升级链至 v35。原库只读封存；未知分支结构、额外业务 owner 或无法解释的对象停止导入并列明，不跳过丢弃。
5. 导入到全新隔离 MySQL schema，按键保存原 ID/UID、完整资产/回执/JSON/BLOB、序列高水位和未初始化状态。每批绑定源摘要和迁移 ID；中断后核对已导入键/摘要恢复，不追加重复行。
6. 全量对账：各表按主键比较行数和逐字段/原字节摘要、外键关系、唯一键、UID保留、序列、钱包、任务、邮件和回执；再经正式 MySQL 存储接口冷读。只比总金币/行数不合格。记录所有预期变换，除目标结构元数据外不推断历史或补奖。
7. 用测试副本演练 MySQL 一致备份与独立恢复。冻结 schema 变更后可采用受限凭据的 `mysqldump --single-transaction --hex-blob` 并按需要保留触发器等对象；真实恢复后再次全量核验，不能只看备份文件存在。[mysqldump 一致备份限制](https://dev.mysql.com/doc/refman/8.4/en/mysqldump.html)
8. 正式目标导入并对账通过后，在开放任何业务写入前另取一次正式MySQL一致基线备份，登记实例/schema/迁移ID/摘要；若承诺增量恢复，记录并验证GTID或binlog起点。切换配置，核验版本/资源，事务性记录激活世代及 `WriteAdmissionOpened` 后才开放Host、GM和后台队列；按现有接管流程使旧owner失效但不重置epoch。不能同时恢复旧SQLite实例。
9. **能够证明从未开放业务写入，且没有在途或不明事务时**允许取消切换并用匹配旧程序恢复封存源；**持久激活点建立、开放过写入或激活结果不明后**一律以MySQL为唯一事实，即使日志尚未看到首笔业务成功，也不自动恢复旧库。恢复使用MySQL已验证的备份/可用binlog链。不能把旧 .db 覆盖回来声称无损；反向迁移不属于首版，如需要另立验证范围。无已验证增量恢复链时明确只能恢复到一致备份点，不宣称零丢失。
10. 玩家侧验收登录/选角、进城、装备/背包/仓库、任务/副本、购买、邮件领取、重登保持。MySQL 不可用时明确失败且不触碰 SQLite。确认新版本稳定后只清理本任务无用候选，封存源和恢复材料保留。

## 6. 把历史日志问题纳入同一交付计划

证据来自 2026-11-03 保留日志；没有本实例 11-04～11-09 的新运行证据。日志中的拒绝不能直接当数据损坏，换数据库不自动修复业务资格问题。所有修复先固定复现、再在 MySQL 候选上复验；仅记录未复现不算已修。

| 编号/优先级 | 问题与证据 | 计划与验收 | 阶段 |
| --- | --- | --- | --- |
| F01 / P1 | 12:51 诊断监视器身份识别失败阻断启动；stderr 另有 stdout 文件占用。`Tool/Local-Run.ps1:74–91`、`Server/runtime/local-server.stderr.log` | 分别定位进程可见性/退出/身份不符与日志写入者；保留身份和单写者约束。覆盖延迟可见、提前退出、占用、正常启停、DB连接失败；不得删除锁或吞错 | MySQL配置与启动接线阶段，切换前通过 |
| F02 / P1 | 新角色任务3145在开始进城前接取被拒1次；旧 gm-server.stdout.log:2149/2162/2168 | 固定 C31→C143 时序，查客户端重发/服务端重投影；必要时在正式TownReady后补一次接取机会，禁止绕过所有场景资格。验证可进入 dungeon3 任务迷宫，断线/重放不重复奖励 | 核心MySQL事务完成后，切换前通过 |
| F03 / P2 | NPC购买4次目录/规则拒绝；日志:7638/7646/9038/9101，缺SKU | 增加脱敏 NPC/shop/item/job/拒绝阶段和关联ID；复现具体商品后修对应目录/规则。MySQL验证失败不扣钱不造物，成功仅一次且重登一致；未拿到SKU不写成已修 | 交易与GM联调阶段 |
| F04 / P2 | 75/0剧情区域任务6061～6066条件缺口；97/0传送与商人条件不一致；NPC多售卖区块等覆盖告警 | 逐个核对PVF和原生条件，不把全部启动告警强行放行。先验证剧情入口，再确认有实际商人的场景与多区块目录；有效/无效资格都测试，领取和交易用MySQL同事务 | 与迁移核心可并行，已证实主线阻断切换前处理，其余按独立提交交付 |
| F05 / P3 | 普通迷宫45/0、517/0起点缺失，233/0地图17244缺失；附魔槽25三拒、开箱三拒尚未定性 | 资源问题核对匹配PVF/起点，不修改客户端资源。附魔区分锁定/过期/损坏/不支持/变更，开箱记录合法槽/数量；重放后若为正常拒绝以证据关闭，确为误拒才修 | 主迁移通过后收尾，不当成MySQL缺陷 |
| R01 / 回归 | 旧GM邮件绑定/期限/UID已修 | 保留本地cf2d186b、a384a0a8语义；在线和离线邮件、丢响应重试、领取后重放及跨角色冷读在MySQL重测；不重复补发 | M04/M05/M09必验 |
| R02 / 回归 | 旧启动4～7.4分钟，主线已有缓存优化 | 冷/暖启动分别测资源准备、DB连接、迁移校验和READY；记录版本和资源身份，不承诺未经测量的提速 | M09 |
| R03 / 保留 | 本地智慧引导必出1史诗、独立50%额外神话 | 原冻结随机、双装备SQL回滚/拾取/重放、真实PVF边界全部迁到MySQL验证，保留旧回执解释 | M04/M09必验 |

F01、F02 即使最终证明是环境/客户端重发问题，也要给出复现步骤、明确原因与验收记录。F03～F05 的未知项是必须完成的取证任务，不凭推断大改规则。

## 7. 实施任务与依赖

机器可读清单见 [tasks.json](tasks.json)，所有任务初始为未开始。每项按最小可审阅提交交付；不要求推送或开PR。

| 任务 | 交付内容 | 依赖 |
| --- | --- | --- |
| M01 | 已有MySQL实例确认、逐表/字段/SQL/调用方清单、版本与数据比较合同 | 无 |
| M02 | 驱动、连接工厂、MySQL结构状态机、维护锁、真实数据库测试夹具 | M01 |
| M03 | foundation/counter/adjustment、账号角色/名称/租约/进城存储 | M02 |
| M04 | 全资产/钱包/序列/回执/玩家邮件及各业务子域事务 | M03 |
| M05 | Host、GM、登录器、启动、发布/配置接线 | M04 |
| M06 | 离线旧档转换、全量对账、备份恢复工具和演练 | M04 |
| F01 | 启动阻断分别复现和修复 | M05 |
| F02 | 首次任务3145顺序问题复现和修复 | M04 |
| F03 | 具体商品拒绝定位和修复 | M04 |
| F04 | 剧情区域/商人条件覆盖核验与修复 | M04 |
| G01 | 切换必经流程的资源/业务缺口分类，冻结阻断修复清单 | M04 |
| M07 | 正式项目/测试/发布包清除SQLite依赖；旧导入工具隔离 | M05、M06 |
| M08 | MySQL全存储、故障、导入完整性、关联玩法回归 | M07、F01、F02、F03 |
| M09 | 候选发布、同输入性能/恢复演练和切换门槛核验 | M08、G01及G01确认的阻断修复 |
| M10 | 实际停服备份、迁入、激活、用户验收与恢复资料交付 | M09 |
| F05 | 资源缺口与附魔/礼包待取证项收尾 | M08 |

G01必须在M09之前完成F04/F05涉及场景的阻断判定；每项有复现/资源依据、必经流程影响和明确结论，未判定不得过门槛。已证实阻断的修复加入M09实际依赖并重新验证DAG，未完成则禁止切换；其余F04/F05修复可独立于迁移尾段继续，不能遗漏后悄悄标全项目完成。全项目完成要求F04/F05均有修复或有证据的正常拒绝/输入缺失结论。缺失资源必须明确列出，不伪造兼容完成。

开发可并行划分为存储核心、Host/GM外围、迁移工具、业务问题复现；公共schema/锁顺序/事务注册由一位负责人协调。依赖接口冻结后再并行，不让多个任务争占迁移版本。

## 8. 验证入口与通过条件

以下均为实施期命令约定，本轮未执行数据库测试。现有TEST入口保留，新测试类在实现任务中注册；不能将当前SQLite测试通过当成MySQL通过。

```powershell
# M02新增：只接收专用测试配置，创建随机前缀schema并验证实例/权限。
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Test-MySqlEnvironment.ps1 -ConfigPath $env:S9A1_MYSQL_TEST_CONFIG

# 所有数据库用例须明确使用上述隔离MySQL实例；缺少实例应报错。
.\Tool\Commands\TEST.bat --group MySqlSchemaTests,MySqlTransactionTests,MySqlMigrationTests
.\Tool\Commands\TEST.bat --group storage,assets,mail,quests,entry
.\Tool\Commands\TEST.bat --group LocalGmGameTests,LocalGmHostTests,WisdomTests
.\Tool\Commands\TEST.bat --suite full --group WisdomTests,LocalGmHostTests
node .\Tool\Test-GmWebUi.cjs
node .\Tool\Test-LauncherUIFrontend.cjs

# M06新增：只使用受限配置文件，不在命令行给密码。
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Migrate-SqliteToMySql.ps1 -Mode Plan -ConfigPath $env:S9A1_MYSQL_MIGRATION_CONFIG
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Migrate-SqliteToMySql.ps1 -Mode Import -ConfigPath $env:S9A1_MYSQL_MIGRATION_CONFIG
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Migrate-SqliteToMySql.ps1 -Mode Verify -ConfigPath $env:S9A1_MYSQL_MIGRATION_CONFIG
```

计划新增文件归属：`Storage/MySqlConnectionFactory.cs`、`MySqlSchemaMigrations.cs`、`MySqlSchemaValidator.cs`、`MySqlStateStore*.cs`；Game新增最小只读目录/存量模板接口以移除Host具体类型下转；测试新增 `MySqlTestDatabase.cs`、上述三个测试类；离线转换代码与旧SQLite链放 `Tool/LegacySqliteImport/`，主五项目不得引用它。`Migrate-SqliteToMySql.ps1`负责规划、导入和核验编排，`Backup-MySql.ps1`负责一致备份和恢复验证；正式目标激活由M10独立执行，Import/Verify不自动切换。

通过条件：

- Release零警告零错误；迁移后的所有数据库合同用真实MySQL验证，缺环境不假通过。现有各SQLite用例建立映射表，保留独有失败覆盖；仅SQLite历史结构用例移到离线导入工具。
- 两连接同账号/角色/UID竞争、旧owner、CAS失配、死锁、超时、取消、COMMIT前断线、已提交但无响应、通知失败均核对冷读事实；不能只看返回码。
- 导入对账零未解释差异；覆盖空库、v35、有已删最高ID、超32MiB回执、大整数、Unicode键、BLOB、旧版工作副本升级、失败中断和重复导入；未知结构拒绝且源哈希不变。
- GM意图与永久回执联查，不重复发放；普通与额外神话奖励规则不变；F01/F02通过或有明确非缺陷证据，F03能定位并闭合已复现商品问题。
- 所有正式NuGet依赖图、deps文件和发布产物无 `Microsoft.Data.Sqlite`、`SQLitePCLRaw`、`e_sqlite3`；没有SQLite连接或默认 .db 回退路径。旧导入工具及历史文档按精确目录列为例外，不能整仓机械删词。
- 实际切换前给出目标身份、候选提交/BuildId、验证报告、全量对账报告、备份恢复报告及回退边界。客户端行为由用户验收；自动测试不代替游戏画面。

## 9. 文档更新与不纳入事项

更新 `Docs/Modules/Storage.md`、`Docs/OfflineMaintenance.md`、`Docs/ConcurrencyAndLatency.md`、`Docs/Testing.md`、`Docs/Setup.md`、`Docs/Distribution.md`、`Docs/Modules/Gm.md`、`ClientTools/LauncherUI/README.md`，将SQLite特有整链DDL/路径/文件备份合同限定到旧导入工具。纯计划本轮不改这些运行合同，防止把尚未实现能力写成已交付。

不纳入：清空存档重开、自动升级现有MySQL、多人公网联机、分库分表、Redis缓存、长期双写、SQL数据库全面业务重构、修改DNF客户端或PVF、把正常资格拒绝改成通用成功。必要的登录器数据库配置/GM目录调整属于本次存储替换的配套范围，不改变游戏协议。

## 10. 依据

- 仓库：根/Server AGENTS、CONTRIBUTING、[存储](../../Modules/Storage.md)、[离线维护](../../OfflineMaintenance.md)、[并发](../../ConcurrencyAndLatency.md)、[测试](../../Testing.md)、[抓包](../../Capture.md)。
- 源码：`SqliteStateStore.LocalEntry/LocalAssets/PlayerMail/SpecialAssets/ReceiptJson.cs`、`SqliteSchemaMigrations.cs`、`GameSession.cs`、`Program.cs`、GM与发布入口；具体映射见第3节和tasks.json。
- 日志证据：原任务目录 `gm-server.stdout.log` 的任务3145、C21购买记录；`Server/runtime/local-server.stderr.log`；`Server/runtime/diagnostics/sessions`；`Server/runtime/logs/frames.jsonl*`。未复制原始玩家日志进Git。
- 外部技术依据：上文MySQL/MySqlConnector官方链接；版本选择依据 [MySQL LTS版本模型](https://dev.mysql.com/doc/refman/8.4/en/mysql-releases.html)。外部文档仅支持数据库语义，不证明本项目迁移或游戏行为已验收。

# SQLite 封存副本规划

`dotnet run` 示例从仓库的 `Server` 目录运行，以使用其中的 .NET SDK 版本约定。PowerShell 包装器示例从仓库根目录运行。请传入经过一致备份流程封存的 SQLite 文件，以及封存时另行记录的 SHA-256。

每个工具进程在打开首个 SQLite 连接前创建独立暂存目录。Windows 目录只给当前用户 SID 授权，并持有不允许删除共享的空文件句柄，防止目录在执行期间被移走。Unix 目录权限为 `0700`。命名暂存库和 SQLite 原生临时文件都使用该目录。可用 `S9A1_IMPORT_SCRATCH_ROOT` 指定现有绝对父目录。Windows 默认在当前用户的 LocalApplicationData 下建立暂存，Unix 默认在系统临时目录下建立暂存。父目录须受信任且路径中无重解析点，校验失败时工具停止。正常退出会清理临时文件，强制终止可能留下受保护目录。

使用 `seal` 或 `upgrade` 时，输出父目录必须已存在、路径中无重解析点，并且禁止其他普通用户在其中写入或替换内容。工具在父目录下建立同卷的私有子目录，将临时 SQLite 文件及日志留在其中。检查通过后，工具以原有权限发布新文件。Windows 文件仅授权当前用户，Unix 文件权限为 `0600`。已有输出和残留边车文件会使操作停止。

## 生成封存副本

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- seal --source $sqlitePath --snapshot $newSealedCopy
```

源和目标都使用绝对路径，目标须为现有目录中的新文件。工具通过只读连接和 SQLite Backup API 读取一致快照，包含已提交的 WAL 数据。SQLite 读取 WAL 时可能使用源目录中的 WAL 和共享内存边车。输出采用 DELETE 日志模式，完整性和外键检查通过后才发布单文件副本。[SQLite WAL 文档](https://sqlite.org/wal.html#read_only_databases)

保存输出报告中的 `SnapshotPath`、`SourceSha256` 和 `SourceBytes`。摘要对应封存副本的实际字节，可直接交给 `plan` 或 `upgrade`。

## 校验当前结构

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- plan --snapshot $sealedCopy --sha256 $sealedSha256
dotnet run --project ../Tool/LegacySqliteImport/tests/Serve100.LegacySqliteImport.Tests.csproj
```

`plan` 验证文件摘要、SQLite 结构版本、完整性、外键及字段存储类型。结果包含每张业务表的行数和按主键排序的类型化摘要，以及启用角色模块时的角色 ID 高水位、宠物序号和资产身份统计。SQLite 武器和物品表按唯一的 `instance_id` 排序。摘要使用精确 UTF-8 文本或原始 BLOB 字节，保留 JSON 空白、重复属性和大整数。

此入口接受当前发布结构，包含启用的 `local-entry` v35。历史结构先用 `upgrade` 生成工作副本。

## 历史结构工作副本

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- upgrade --snapshot $sealedCopy --sha256 $sealedSha256 --work-copy $newWorkCopy
```

工作副本路径必须是绝对路径，并指向现有目录中的新文件名。工具全程只读持有封存文件，复制后校验字节摘要，再严格核对历史目录和模块版本。发布迁移链在私有暂存副本上运行。只有当前版本 `Plan` 通过且源 SHA-256 复核一致，才发布工作副本。未知版本、目录漂移和残留 SQLite 边车文件会使操作停止。

输出包含原始封存 SHA-256、原始模块版本和工作副本的 `Plan`。后续 `plan` 或隔离导入使用 `WorkCopyPath` 和 `Plan.SourceSha256`，同时保留原始封存和本次报告。

## Foundation 隔离演练

将预先准备好的随机 `s9a1_test_<32 位十六进制 ID>` 目标配置放在源码目录外。配置包含 `database`、`serverUuid`、`databaseId` 和 `connectionString`，账号的权限限于测试前缀。导入工具核对目标实例和逻辑库身份，再读取并锁定准备状态。

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- import-foundation --snapshot $sealedCopy --sha256 $sealedSha256 --target-config $testTargetConfig
dotnet run --project ../Tool/LegacySqliteImport/tests/Serve100.LegacySqliteImport.Tests.csproj -- --mysql
```

第二个命令使用 `S9A1_MYSQL_TEST_CONFIG` 指向隔离测试配置，并为每个用例创建随机临时库。Foundation 演练单批最多 4096 行、16 MiB。

## Foundation 分批续跑

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- import-foundation-batches --snapshot $sealedCopy --sha256 $sealedSha256 --target-config $testTargetConfig
```

此命令只接受预先准备的隔离 Foundation 库。若输入是 `upgrade` 生成的工作副本，传入该副本的路径及摘要，并以 `--original-sha256` 附上升级报告中的原始封存摘要。该参数绑定到迁移身份，导入时校验的是工作副本的字节。

源行先写入本机临时 SQLite 文件，依照目标主键顺序读取。常规批次最多 1024 行、16 MiB，超过常规预算的行单独提交，单行上限 48 MiB。工具预检目标的 MySQL 包大小。临时文件在正常结束或捕获错误时清理，进程被强制终止时可能留下临时文件。

每批在同一事务提交数据和账本。中断后用相同参数重跑，工具先核对目标中已提交的连续账本、每批行内容和表行数。全量复核后才提交 `Validated`，写入门禁保持关闭。此入口使用独立账本格式，请为它准备新的隔离目标。

## 全表映射演练

准备一个模块清单与封存副本相同的随机测试库，再运行以下命令。

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- import-snapshot --snapshot $sealedCopy --sha256 $sealedSha256 --target-config $testTargetConfig
```

此演练接受含计数器或角色模块的当前发布结构，单批最多 4096 源行、64 MiB。它保留各表的数值、NULL、文本和 BLOB，生成账号槽位投影、角色 ID 高水位及 UID 和位置登记。UID 登记包括仍在使用的实例，以及能从永久回执识别的历史分配。

受支持的 SQLite v35 角色源没有团本事实。映射到当前 MySQL 时，五张 `local_raid_*` 账本以明确的空表映射纳入全表哈希、批次账本、行数及恢复对账，不豁免新业务表。目标须为当前已准备的空库；已有团本记录会拒绝导入或回放。此兼容不扩展到 SQLite v37、未知团本表或旧团本玩家事实，也不改写已完成旧映射的迁移身份。可用测试入口的 `--mysql --case raid` 定向验证此边界。

单批 Foundation 和全表导入命令都从已准备的空库开始。在同一事务写入来源账本、核对逐行字节并提交 `Validated` 状态。同一来源再次执行时只核验已提交的账本和目标数据。业务写入门禁保持关闭。

## 全表分批续跑

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- import-snapshot-batches --snapshot $sealedCopy --sha256 $sealedSha256 --target-config $testTargetConfig
```

此模式接受当前发布的模块组合。临时 SQLite 文件保存按目标主键排序的类型化行、UID 和位置事实。工具按外键依赖顺序导入，保留现有全表映射的账号槽位、分配高水位和历史 UID。用同一份封存文件和相同参数重跑，已提交的批次会逐行复核。

此模式的源行和转换后行均限制为 48 MiB。常规批次最多 1024 行、16 MiB，较大的单行独占一个批次。工作副本的 SHA-256 传给 `--sha256`，另用 `--original-sha256` 绑定原始封存摘要。请为此模式准备新的隔离目标。最终全表对账通过后提交 `Validated`，写入门禁保持关闭。

## 来源复现与只读对账

输入为旧档升级副本时，成对提供原始封存路径和已审阅的摘要。导入会在受保护的工作目录重新执行发布过的升级链，核对生成副本的完整 SHA-256 后才接触目标。

```powershell
./Tool/Migrate-SqliteToMySql.ps1 -Mode ImportSnapshotBatches -Snapshot $normalizedCopy -Sha256 $normalizedSha -OriginalSnapshot $originalSeal -OriginalSha256 $originalSha -TargetConfig $testTargetConfig
./Tool/Migrate-SqliteToMySql.ps1 -Mode VerifySnapshotBatches -Snapshot $normalizedCopy -Sha256 $normalizedSha -OriginalSnapshot $originalSeal -OriginalSha256 $originalSha -TargetConfig $testTargetConfig
```

当前版封存直接导入时可省略原始路径和摘要。只读入口要求目标已经进入 `Validated` 且写入许可从未打开。在维护锁和只读事务下逐批核对账本、完整行数据和每表行数。回执绑定目标实例和 schema、逻辑库 ID、两份来源摘要、迁移 ID 以及有序批次摘要。它记录核对时的实际状态，切换前仍需绑定经审阅的备份、独立恢复和候选。

## 审阅目标与精确授权

显式目标使用独立的 `S9A1-ReviewedBatchTarget/v1` JSON 文件，并从已审阅记录取得该文件的 SHA-256。文件只接受下列字段。

| 字段 | 值 |
| --- | --- |
| `Format` | `S9A1-ReviewedBatchTarget/v1` |
| `ServerUuid`、`Port`、`Database`、`DatabaseId` | 已准备目标的实际实例 UUID、端口、schema 和逻辑库 ID |
| `Modules` | 与目标和封存源一致的正式顺序模块清单 |
| `OriginalSha256`、`NormalizedSha256` | 两份已审阅封存摘要，当前版直接导入时相同 |
| `User`、`ConnectionVariable` | 审阅过的 MySQL 用户和保存连接串的本机环境变量名 |

导入账号直接持有目标 schema 的 `SELECT`、`INSERT`、`UPDATE`。有角色模块时还需 `TRIGGER`，用于核对 Fate 约束。权限限定到唯一的字面 schema，依据服务器的 `partial_revokes` 核对下划线转义。全局额外权限、角色授权及其他 schema 授权均拒绝。普通 Host 的运行连接单独配置。

```powershell
./Tool/Migrate-SqliteToMySql.ps1 -Mode ImportReviewedBatches -Snapshot $normalizedCopy -TargetReview $targetReview -ReviewSha256 $reviewedSha -OriginalSnapshot $originalSeal
./Tool/Migrate-SqliteToMySql.ps1 -Mode VerifyReviewedBatches -Snapshot $normalizedCopy -TargetReview $targetReview -ReviewSha256 $reviewedSha -OriginalSnapshot $originalSeal
```

两份摘要不同时须提供原始路径并复现升级。目标从已准备的闭门库开始，成功后进入 `Validated`，写入许可留待独立切换流程开启。

## 独立恢复库逐行核验

```powershell
.\Tool\Migrate-SqliteToMySql.ps1 -Mode VerifyRestoredBatches -Snapshot $normalizedCopy -OriginalSnapshot $originalSeal -TargetReview $restoredTargetReview -ReviewSha256 $restoredTargetReviewSha -BackupDirectory $backupDirectory -BackupManifestSha256 $reviewedBackupManifestSha -RestoreProof $standaloneProof -RestoreProofSha256 $reviewedStandaloneProofSha
```

用独立恢复回执中的随机测试 schema 准备目标审阅文件。两份 SQLite 摘要相同时可省略 `-OriginalSnapshot`。核验连接只允许该 schema 的 `SELECT`，角色模块另需 `TRIGGER` 以读取 Fate 约束元数据。工具锁定实际恢复库，在只读事务内用原 MySQL 目标身份重算迁移 ID，核对账本和全部映射行。回执 `RestoredRowsVerified` 同时记录原目标、恢复库、SQLite 摘要及备份证据摘要。此模式使用独立恢复回执提供的历史重导出摘要。

## 独立恢复库同锁重导出

```powershell
.\Tool\Migrate-SqliteToMySql.ps1 -Mode VerifyRestoredSnapshot -Snapshot $normalizedCopy -OriginalSnapshot $originalSeal -TargetReview $restoredTargetReview -ReviewSha256 $restoredTargetReviewSha -BackupDirectory $backupDirectory -BackupManifestSha256 $reviewedBackupManifestSha -RestoreProof $standaloneProof -RestoreProofSha256 $reviewedStandaloneProofSha -MySqlBin $mysqlBin -CredentialsFile $verificationCredentials
```

同锁核验使用 Windows MySQL 8.4 的 `mysqldump.exe`。凭据文件由当前 Windows 用户独占，`[client]` 段仅包含审阅文件中的同一 `user` 和一项 `password`。导出连接在自己的会话中核对实例、端口、schema、账号、关闭状态和维护锁持有者。

工具持有维护锁和现有表的 InnoDB 共享范围锁，先核对账本及映射行，再按 `mysqldump-primary-key/v1` 重新导出。在保护目录内核对原始字节数和 SHA-256 后清理临时导出。全部匹配时输出 `RestoredSnapshotVerified`，其中 `Rows` 为逐行回执。激活及写入许可由独立流程处理。

## 校验发布候选

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- verify-cutover-candidate --candidate $releaseDirectory --manifest-sha256 $reviewedReleaseManifestSha
```

使用尚未运行的自包含发布目录和另行记录的清单摘要。工具核对目录文件集合、每个文件的长度和摘要、MySQL 依赖与配置模板，并拒绝私有输入、SQLite 组件和重解析路径。回执绑定提交、源码摘要、BuildId、Host 可执行文件与程序集及 PVF。正常运行的目录可以另配本机连接和诊断数据，候选校验使用审阅时的干净目录。

## 审阅后激活迁入库

在停服和停止 GM 投递后，由操作员审阅切换材料并另行记录审批文件的 SHA-256。审批文件的 `Format` 为 `S9A1-CutoverApproval/v1`，其中路径均为绝对路径。

| 字段 | 指向的审阅材料 |
| --- | --- |
| `TargetReviewPath`、`TargetReviewSha256` | 正式目标的审阅文件及摘要 |
| `NormalizedSnapshotPath`、可选 `OriginalSnapshotPath` | 审阅文件中对应的 SQLite 封存文件。摘要不同时须提供原始路径 |
| `BackupDirectory`、`BackupManifestSha256` | 激活前的确定性全量备份及清单摘要 |
| `StandaloneRestoreProofPath`、`StandaloneRestoreProofSha256` | 独立恢复的回执及摘要 |
| `RestoredSnapshotProofPath`、`RestoredSnapshotProofSha256`、`RestoredTargetReviewSha256` | 同锁恢复核验回执、其摘要及恢复测试库审阅文件的摘要 |
| `CandidateDirectory`、`CandidateManifestSha256` | 已审阅的干净 Windows 自包含候选目录及清单摘要 |

```powershell
dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -- activate-reviewed-import --approval $approvalFile --approval-sha256 $reviewedApprovalSha
```

入口在同一维护锁和可串行化事务下核对封存映射与实时目标数据，确认恢复和候选证据绑定该目标后才开放写入门禁。激活回执中的 `Storage.ActivationMarkerSha256` 与世代 1 一同交给首次 Host 启动。已安装且配置好连接的发布目录可使用 `start-server.bat --expected-storage <逻辑库ID> 1 --expected-activation <激活标记SHA256>`。首次写入前的原样重试返回相同标记，开始写入后的恢复依据实际 MySQL 状态执行。

## 离线签发旧 GM 意图对账证明

冻结旧入口时保留单条请求的原始 JSON、当时的 PVF 副本及模板资源摘要。为每条意图准备独立审阅文件，并从外部审阅记录取得该文件及切换审批文件的 SHA-256。旧档、原请求、历史路径、密钥和生成的证明存放在受控目录。

| 冻结审阅字段 | 取值 |
| --- | --- |
| `Format` | `S9A1-LegacyGmFreezeReview/v1` |
| `Kind`、`OperationId` | `1` 为网页请求，`2` 为邮件 outbox。保留原操作 ID |
| `OriginalSha256`、`FrozenJsonSha256` | 原 SQLite 封存及该条原始 JSON 的摘要 |
| `TemplateId`、`TemplateResourceHash` | 冻结时核验的模板 ID 及资源摘要。网页请求原始 JSON 只含模板 ID，资源摘要由审阅文件记录 |
| `SourcePvfPath`、`SourcePvfSha256` | 明确指定封存的旧 PVF 绝对路径和摘要 |
| `LegacyWebRoot`、`LegacySqlitePath`、`LegacyWebSourceIdentity` | 网页请求冻结时使用的原始有效路径字符串与来源摘要。邮件 outbox 的三个字段均为 `null` |

```powershell
dotnet $converter sign-reviewed-legacy-gm --approval $approvalFile --approval-sha256 $reviewedApprovalSha --freeze-review $freezeReview --freeze-review-sha256 $reviewedFreezeSha --frozen $frozenJson --key-env S9A1_GM_RECONCILIATION_KEY
```

`$converter` 指向已构建的 `Serve100.LegacySqliteImport.dll`。密钥变量保存同 Host 对账命令使用的 32 字节十六进制密钥。工具核验审批、恢复、候选及 PVF 字节，从原封存复现升级，并用映射后的角色与回执判定历史 `Ready` 或 `Absent`。签发使用文件和私有暂存，输出单独的 v2 证明 JSON。Host 对账仍需原请求文件。激活后查不到回执返回 `Unavailable`，切换前的 `Absent` 不提供投递许可。

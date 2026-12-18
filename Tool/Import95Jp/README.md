# 95JP → 110CN 隔离试导

将封存的 `95jp-sealed-save/v1` JSON gzip 快照转换为当前 MySQL 存储。仅支持部分存档：账号分别生成临时密码，保留角色身份、钱包和通过两版 PVF 核对的普通物品、技能及永久任务完成记录。基础属性按目标资源重建，角色放入默认城镇，快捷键不迁移。

首轮未映射的物品逐件登记在 `HeldItems`；技能和任务另存清单。首轮不激活公会、邮件和特殊物品。下述补导入口可在原试导库中增量补入已核对的兼容资产。**本工具不代表完整版本转换，不可用于覆盖现有玩家库。**

## 迁移剧情与地图入口

正式 `plan` 除原有同 ID、同路径的永久完成记录外，还恢复资源改目录的旧剧情：源封存必须实际完成同 ID、同名的史诗任务，旧路径位于 `n_quest/Quest_Renewal/Epic_Quest/`，110 路径位于 `Contents/2022/New_Scenario_Renewal/Season_1` 至 `Season_8`。仅从这些锚点向前追溯110明确的单组前置，不向后推断完成，也不按等级或 `accepted_story_level` 全开地图。目标节点须为95级以内的角色史诗，匹配角色等级、职业、转职及目标/排除分支；问答、觉醒、账号剧情、其他支线与多组可选前置不扩展。

已有试导角色使用独立的 `story-*` 离线补回入口，仅合并 `Quests.Cleared`，不发任务奖励，不重算属性或钱包。已有非零答案、未知 JSON、正在执行的任务及迁移后新增进度保留；同一 ID 不会同时被新增为执行中和已完成。收件角色须出现在原始导入计划，且账号、槽位、名称和职业身份一致；纯110新角色不修改，角色改名、换槽或旧 ID 重用时拒绝并交由另案审阅。

```text
Serve100.Import95Jp story-evidence <95pvf> <110pvf> <110profile> <sealed-source.gz> <new-evidence.json>
Serve100.Import95Jp story-snapshot <private-profile> <new-snapshot.json>
Serve100.Import95Jp story-plan <snapshot.json> <original-import-plan.json> <sealed-source.gz> <reviewed-evidence.json> <110pvf> <110profile> <new-plan.json>
Serve100.Import95Jp story-apply <private-profile> <plan.json> <reviewed-plan-sha256> <original-import-plan.json> <sealed-source.gz> <reviewed-evidence.json> <110pvf> <110profile> <new-audit-directory> <stopped-service-units-csv>
Serve100.Import95Jp story-verify <private-profile> <plan.json>
Serve100.Import95Jp story-test <95pvf> <110pvf> <110profile> <sealed-source.gz> <original-import-plan.json> <new-private-output-directory>
Serve100.Import95Jp story-db-test <restricted-test-profile> <story-test-output/story-plan-fixture.json> <new-result.json>
```

本地两份 PVF 生成的 evidence 包含原始/目标脚本路径、摘要及同名锚点。审阅并记录 evidence 的 SHA256 后，可把该精确文件随工具交给离线维护；远端不需要95 PVF。`story-plan/apply` 按封存源、原始导入计划及当前110资源重新核对锚点、职业与前置，计划同时绑定 evidence、两份 PVF 和源档摘要。所有私有 evidence、快照、计划与回放结果均不得提交 Git。

`story-snapshot` 以一致事务只读，包含实际 `95jp-import:<operation>` 的计划摘要及 `95jp-source:<operation>` 嵌入封存源摘要。计划必须与最初持久导入收据逐字匹配；后续锁字节校正版不能替代原始计划。旧收据未记录 ServerUuid 时仍须通过连接工厂核对实际服务器，并匹配逻辑库 ID、库名、原计划与源档。`apply` 要求明确的 Linux 服务停止证明、零其他连接、官方 write lease、完整备份和持久 intent，在同一事务做完整行 CAS、revision 增量及永久收据，随后独立连接精确回读。COMMIT 结果不明时停止，不补偿或重复执行；`verify` 与精确收据重放核对新增事实，并允许其后无关的合法进度存在。

`story-test` 使用两份真实 PVF 和只读封存输入，核对恢复、职业分支、活跃冲突、日常拒绝、重复合并、未知字段、纯110对照，并输出具体城镇/副本入口修前修后及受益角色清单。`story-db-test` 仅接受权限限制在 `s9a1_test_` 的测试凭据，创建并回收独立库，验证完整行冲突、SQL回滚、丢失 COMMIT 响应后冷读收据、纯110与后续进度保留。自动验证不代表客户端地图 UI 已验收。

## 兼容资产补导

`assets-convert` 只处理原 `deployed-plan.json` 的 held UID，并核对同目录 `source.json.gz` 摘要。已首次导入的物品即使后来被消耗，也不会再次发放。普通装备、装扮、宠物、宠物装备、护石、符文分别转换完整目标实例；不兼容的附魔、徽章或旧版扩展单独列入 `Adjustments`，不因此丢弃兼容本体。模板优先按唯一资源路径匹配；同 ID 的目录迁移还须同时核对文件名、名称、类型、职业与稀有度。源资源缺失、已过期和无法确认当前归属的实例仍保留在源档，不凭历史领取记录重发。

保留支持的强化、增幅、锻造、附魔、徽章孔与徽章、装扮颜色/外观、宠物等级/经验/饱食度、护石孔色和符文数量。超出目标范围的旧品质种子作确定性归一化并记录；旧版宠物计时余量和不兼容效果不直接解释成目标计时。符文及超过目标叠加上限的堆叠拆为稳定的子 UID。装扮容量按目标档位换算，必要时在目标上限内扩展以容纳原有资产。

`assets-snapshot` 使用一致只读事务取得当前目标快照；`assets-plan` 保留已存在的 UID、物品、邮件及所有未知 gameplay JSON，只追加新实例。穿戴位置被占或资格不符时改放对应背包；普通物品可转入个人仓库、扩展仓库或迁移邮件。邮件也满时，剩余分件明确留在 held 清单，不覆盖既有物品或截断数量冒充全部成功。共享容器使用账号 owner、位置登记和账号 revision。

```text
Serve100.Import95Jp assets-convert <original-plan-directory> <95-pvf> <110-pvf> <110-profile> <new-candidates.json>
Serve100.Import95Jp assets-snapshot <private-database-profile> <new-snapshot.json>
Serve100.Import95Jp assets-plan <snapshot.json> <candidates.json> <new-plan.json>
Serve100.Import95Jp assets-validate <plan.json>
Serve100.Import95Jp assets-apply <private-database-profile> <plan.json> <reviewed-sha256> <new-audit-directory>
Serve100.Import95Jp assets-verify <private-database-profile> <plan.json>
Serve100.Import95Jp assets-coldread <private-database-profile> <plan.json>
```

正式 apply 前按离线维护合同停止实际目标服务并重新取得快照。官方 write lease 覆盖完整备份、落盘 intent、单次事务、完整行 CAS、UID/宠物序列、角色与账号 revision、`95jp-assets:<operation>` 完整计划收据及提交后独立连接回读。重复同计划先核对收据与完整持久状态，不能再次插入；重新生成计划也检查永久 UID 登记。`assets-verify` 用于恢复在线前的精确核查，后续合法游玩改变快照时应结合收据审计，不能覆盖新进度。`assets-coldread` 走正式登录/选角/资产读取入口，会改变 owner/epoch，仅用于已停止的实例或隔离演练。

`assets-validate` 验证完整玩法保留、110 原生物品行与分类包构造，以及重复 UID 和无关钱包变更的拒绝。`assets-fail-sql` 的参数与 apply 相同，但只允许 `_entry_rehearsal` 隔离 schema，在第 100 条真实插入后触发 SQL 错误，用于验证整批回滚；不得用于运行库。转换清单、源档、快照、计划、备份和审计均为私有材料，不提交 Git。

## 输入与执行

从仓库根使用 .NET 10 构建 `Tool/Import95Jp/Serve100.Import95Jp.csproj`。运行入口如下，尖括号为操作人提供的私有路径：

```text
Serve100.Import95Jp self-test
Serve100.Import95Jp plan <sealed-json.gz> <95-Script.pvf> <110-Script.pvf> <110-profile.json> <new-private-plan-directory>
Serve100.Import95Jp initialize <private-database-profile.json>
Serve100.Import95Jp apply <private-database-profile.json> <plan-directory> <new-private-audit-directory>
Serve100.Import95Jp verify <private-database-profile.json> <plan-directory>
```

源快照由经过审阅的外部导出步骤从一致备份产生，不包含旧账号密码。根对象包含 `format`、`sourceSha256` 和 `tables`；表字段/类型以 `Program.cs` 实际读取为准。本工具不负责在线导出 PostgreSQL。

数据库 profile 包含 `ConnectionString`、`Database`、`ServerUuid` 和 `DatabaseId`。只接受预先创建的 `dnf110_import95_` 前缀隔离 schema；初始化以官方 schema/首次 writer 流程写入真实逻辑库 ID。连接和 schema 必须一致，凭据不放入命令行或 Git。

`apply` 持有官方排他维护 lease，拒绝已有账号、角色或资产的库，备份并落盘 intent 后以单次事务插入完整计划、源快照和迁移收据。提交后逐字段回读，并通过正式存储入口依次加载全部角色及资产。冷读会更新候选库 owner/epoch 等运行状态，`verify` 也属于离线维护，不是在线只读诊断。

备份步骤面向当前 Linux 部署：Docker 容器 `dnf110-mysql`，容器内客户端凭据文件 `/run/secrets/mysql-client.cnf`。其他环境必须先适配备份步骤。调用人负责按[离线维护合同](../../Docs/OfflineMaintenance.md)确认目标服务停止、库身份与备份归属；规划、凭据和审计目录须限制操作系统访问权限。

临时密码仅保存于计划目录的 `temporary-passwords.json`。每次重新生成计划都会换密码，交付密码必须对应最终应用的计划。保留完整源备份、未映射清单和旧测试库；是否切换服务由部署步骤单独处理。本工具不停止、切换或修改源服。

## 失败与恢复

失败后先看数据库事实，不能用缺少 `result.json` 推断未提交，也不能重新生成计划重放。以同一计划、逻辑库 ID、intent 与库内 `95jp-import:<operation>` 收据核查，必要时离线执行 `verify`。`result.json` 的 `Committed` 和行回读不代替最后的 `ColdReadPassed`；源快照持久保存于 `95jp-source:<operation>`。

## 110CN 已付款技能栏券精确修复

`skill-style-*` 仅用于已冻结购买证据覆盖的三名测试角色，不能当作通用发券、退款或存档编辑工具。它要求 Linux 上明确指定的已安装 systemd 服务全部停止、目标 schema 没有其他连接，并取得正式 MySQL write lease；运行中服务、库身份、资源、原始行或完整来源 UID 不符均拒绝。

```text
Serve100.Import95Jp skill-style-plan <private-profile> <110-pvf> <110-profile> <reviewed-evidence.json> <stopped-unit.service,other-unit.service> <new-private-plan-directory>
Serve100.Import95Jp skill-style-apply <private-profile> <plan.json> <reviewed-plan-sha256> <110-pvf> <110-profile> <reviewed-evidence.json> <new-private-audit-directory>
Serve100.Import95Jp skill-style-readback <private-profile> <plan.json> <reviewed-plan-sha256> <new-private-report.json>
```

规划使用正式只读角色和资产读取，不登录、不修改游戏状态，冻结完整原始角色/账号/物品行、业务快照、已核821实例和稳定 operation。取得 lease 会按原存储合同登记 writer generation。购买证据文件必须匹配工具内登记的 SHA-256，不能以物品编号或一条客户端成功通知推定支付。

执行先复验全部输入、完整快照和服务/连接状态，再生成一致整库备份与持久 intent。之后逐角色建立正式 owner，调用 `LocalSkillStyles.PlanLegacyRedemption` 和原 `PrepareSkillStyleCartAsync`：各消费一张821并开通第二技能页，点券、金币及额外重复券保持原值。每名角色使用由总 operation 派生的稳定子 operation，永久 `skill-style:legacy821:<source UID>` 收据、消费与开通同一次事务保存。每次提交后通过新连接核对完整资产、收据和原始 JSON；原始 JSON 仅允许增加 SkillStyles，其他未知字段也须保留。

一名角色提交失败或提交结果不明会立即停止，不自动处理下一名、不进行补偿写入，也不自动重试。总操作允许出现已提交的前缀；保留同一个 plan、backup、intent 和逐角色 attempt/result，使用 `skill-style-readback` 区分已提交、尚未提交及冲突。读回不执行业务修复；报告不完整返回非零。演练应恢复到独立 schema，使用该 schema 的精确 profile 重新生成并审阅计划；正式库计划不能跨逻辑库身份复用。私有 profile、计划、备份、购买日志和玩家明细不提交 Git。

仅当独立恢复库的 schema 名严格以 `_skill_style_rehearsal` 结尾时，可将规划的服务单位参数写为 `@isolated-rehearsal`，在原服务继续在线时验证副本。该哨兵不声称原服务已停止，也不豁免副本的实例/逻辑库身份、无其他连接、正式 lease、完整前态和证据检查。正式库不得使用该哨兵；空单位或不存在的 systemd 单位同样不能放行。连接检查先清理本工具自己已归还的空闲连接池，再排除自己的 dedicated lease holder，不结束外部连接。

技能栏维护命令的私有 profile 可选 `MaintenanceContainer` 与 `MaintenanceClientFile`。缺省为 `dnf110-mysql`、`/run/secrets/mysql-client.cnf`，并要求显式连接端口3306；独立演练只接受 `dnf110-entry-tests`、`/run/secrets/client.cnf`，并要求端口3307。其他容器、文件或交叉组合拒绝。连接计数与备份均使用该配对，root客户端先核对 `@@server_uuid` 等于 profile 的 ServerUuid；不能把备份或连接检查误指向原实例。技能栏工具复用正式110商城准备与服务校验，不构造维护专用的常量报价；资源准备与相关集成测试应按实际可用内存串行执行。

私有 profile 的可选 `ResourceCacheDirectory` 可指向 Host 已验证资源缓存的私有副本。工具将本轮实际 PVF SHA-256 及 `stableSource:true` 传给正式资源 provider，按相同 PVF、解码 profile 和 `sk.dat` 身份选择索引及字符串池缓存，缓存不能替代输入证明。维护时只使用私有副本；不要把正在运行的 Host 缓存目录直接作为工具的可写缓存。低内存环境优先复制匹配身份目录下的 `index.v1.bin` 和 `strw.v1.bin`，避免重复冷解压；不需要复制整个资源缓存或修改服务端 reader。

`correct-lock-byte <profile> <plan-directory> <new-audit-directory>` 仅修复早期试导计划中恰好一个、已有 typed `Locked=true` 的物品：旧 `EquipmentLockId` 不应写入不相关的目标 `raw119[95]`。该命令要求全计划与当前库一致，先备份、落盘 intent，再 CAS 更新并记录修正收据，完整回读后输出修正计划。当前 `plan` 已不产生此错误；不要对正常计划运行该专用修正。

## 验证边界

早期试导将已学技能的位置写为 `65535`，会导致入场的技能通知构包失败。当前规划分配唯一的 0～254 位置，保留目标初始技能位置及黑暗武士组合根位置，额外技能放入未绑定区域；该槽位专用修复不改等级和 SP/TP；点数转换使用下述独立规则。规划及冷读均验证完整技能通知可序列化。

已有试导库使用 `plan-skill-repair <profile> <110-pvf> <110-client-profile> <new-plan.json>` 只读规划并审阅计划 SHA-256。停服后运行 `apply-skill-repair <profile> <plan.json> <reviewed-sha256> <new-audit-directory>`：持官方排他 lease，完整备份并落盘 intent，比较 revision/原 JSON，单事务修正与保存收据，提交后逐行及收据回读。仅改技能 Slot 和角色 revision，其他已知及未知 JSON 字段保留。重放旧计划因 revision/快照不符被拒绝；结果不明时先核对 `95jp-skill-repair:<operation>`，不得换 operation 重试。

`upgrade-entry-schema <profile>` 是官方停服 schema prepare 的薄封装；调用前须确认停服并按离线维护合同备份、记录升级 intent。`probe-create <profile>` 只允许以 `_entry_rehearsal` 结尾的隔离库，用真实存储入口提交并冷读弓箭手，禁止用于玩家库。

技能槽位自测覆盖等级/既有位置保持、幂等、通知序列化及无效输入拒绝。修正的实际 SQL 失败回滚、完整读回以及 schema 升级需在隔离库验证。

`self-test` 覆盖确定性 UID 与未知非零属性保护。迁移验收还需在隔离候选库检查逐行回读、角色资产冷读、重复导入拒绝与事务回滚，并在切换后验证网关认证。客户端列表、进城、背包、技能和副本由用户实际验收；服务端冷读或 HTTP 成功不代表客户端验收通过。


## 110 技能点规则与旧试导修正

初次 `plan` 不再复制 95JP 的剩余 SP/TP 或额外点数来源。按目标 PVF 的当前等级累计发放值，加上目标目录能够确认的已完成任务 TP 奖励，扣除当前技能在 110 的实际消耗；初始、转职和自动觉醒免费等级不扣点。已花 TP 超出目标总额时，仅重置该页 TP 加点；SP 加点保留。SP 超额或技能费用无法核算则拒绝规划，不静默清空。当前页、副页及已经存在的决斗页分别核算，未保存的页不凭空创建。恢复旧职业与永久任务后，按110正式自动觉醒规则补足免费一觉及符合条件的二觉等级；缺失的旧版技能不因此一直保留为0级，SP/TP余额不受免费恢复影响。初次规划另输出私有 `skill-point-conversion.json`，列出重置的 TP 技能和目标余额。

现有测试库使用以下离线流程；只处理原计划中的角色，后续新建角色和无关 JSON 字段保持不变。停服后重新获取快照，不能用在线审阅时的旧 revision 覆盖玩家的新进度。

```text
Serve100.Import95Jp points-snapshot <private-profile> <new-snapshot.json>
Serve100.Import95Jp points-plan <snapshot.json> <original-deployed-plan.json> <110-pvf> <110-profile> <new-plan.json>
Serve100.Import95Jp points-apply <private-profile> <plan.json> <reviewed-sha256> <110-pvf> <110-profile> <new-audit-directory>
Serve100.Import95Jp points-verify <private-profile> <plan.json>
```

`points-apply` 在官方 write lease 内复验资源摘要并重新计算完整变更，生成一致备份和落盘 intent，再在同一事务比较完整角色 JSON/revision、修改点数和超额 TP 技能、追加永久收据。提交后由新连接核对全部角色和完整计划收据。每个封存源的同一规则版本只允许一个计划，防止再次规划后重复重置玩家技能。`points-fail-sql` 参数相同，只允许 `_entry_rehearsal` 隔离库，在第三行更新后触发真实 SQL 错误验证整批回滚。

## 本服正式候选规则

从新封存的 95JP 快照执行 `plan-final`，参数顺序与 `plan` 一致。生成的 `95jp-release/v1` 计划保留原角色身份、等级、转职、复活币和容量，沿用现有技能点、已完成任务及地图进度转换规则。每角色携带 1000 万金币，不导入金库余额。每个迁移账号分配独立临时密码，点券与新云账号首次建立游戏档案时相同，均为 100 万。首次创建之外不覆盖点券余额。

此计划的第一步只建账号和角色。全部源 UID 先列为待转换，由 `assets-convert` 统一转换，不能在基础导入后直接开服。按下节的空库步骤执行 `apply`、`verify` 和资产补导，转换时必须提供与计划摘要相同的两版 PVF。资产计划写入前核对同一事务中的基础导入凭据和封存快照摘要，拒绝不同来源及已有物品的库。

- 保留兼容的非称号装备、装扮、宠物、宠物装备、护石、符文。称号按源资源类型和目标装备位排除，包含未穿戴的称号。材料、消耗品和其他普通堆叠物不导入。
- 已增幅装备的等级最高为 +12，普通强化与锻造不降级。增幅类型和数值元数据随装备保留，等级与实例核心同步。换编号的部分时装、光环和纹章只按明确对应表及两端资源复核后映射，使用 110 模板属性。
- 候选中的 `Held` 区分主动排除、过期、无可确认对应物和无法放置。先核对未转原因、实际放置数量和拆分后的 UID，再执行 `assets-validate`、`assets-apply`、`assets-verify`、`assets-coldread`。原始档案和临时密码均须私下保管。

Windows 本机离线候选可在私有 profile 同时指定 `LocalMySqlBin` 和 `LocalClientFile` 两个绝对路径，对应 MySQL 8.4 的程序目录和专用客户端配置文件。基础与资产写入先以同一回环地址、端口、TLS、实例 UUID 和库名校验维护连接，再以 mysqldump 备份。未指定时仍使用原容器维护入口。切换服务器须按实际实例重新核对配置，不复制本机连接参数。

## 从原始存档重新验证与正式切换

规则更新后，必须额外从封存的原始 95JP 数据生成新计划，并在全新的候选 schema 执行 `initialize`、`apply` 和 `verify`，然后按同一原始计划执行兼容资产补导与全体角色冷读。初次计划复制为同目录的 `deployed-plan.json` 后供 `assets-convert` 核对，来源 gzip 不变。此验证不能用已修补测试库的备份替代；必须证明角色/物品来源均是原始存档，目标规则已生效，测试中新建的角色和获得的物品不在候选库中。

正式开服以确认后的 95JP 一致快照重新生成独立候选库。停止并备份测试实例，完成正式候选库的导入、核对与切换后，清理退役测试库及其测试数据；不把测试期间的角色、物品、点数、任务或货币合并到正式库。95JP 原库、封存源和必要回退备份保留。切换和删除测试库必须在明确的开服操作中核对精确库名，不能在日常测试修复时提前清库。

基础 `apply` 与 `assets-apply` 的备份也使用 profile 中明确的维护容器/凭据文件配对，验证连接端口及实例UUID后才运行mysqldump。原始存档重导演练使用独立3307实例，避免批量导入挤占在线3306实例；默认3306行为保持。

## 110CN 测试服阿修罗赠礼

`asura-*` 是显式授权的测试服离线赠礼，不是原生建角奖励或通用存档编辑器。固定活动 `110cn-asura-gift/v1` 为执行时的每个注册账号新增一名110级三觉阿修罗，包括空角色列表和尚未初始化游戏账号的注册账号。已有角色、钱包和资产不改写；角色占用首个合法空槽，无空槽明确拒绝，不删除角色或隐式扩槽。

资源蓝本包含12件110神系列装备（仙40、智力红字增幅+15、短剑锻造8）、巴卡尔防具/武器及幽暗岛监视者融合、合法定制词条、2024称号/光环/宠物与宠装、神器克隆装扮及永久外观来源、3护石和9符文。技能使用正式前置、等级上限和SP/TP规则；保留合法未花点数。额外授予该新角色1000万金币、100复活币及已开放的背包/个人仓库容量。新蓝本按正式 `all_110_done` 章节跳过规则补齐110终章21284，并执行当前PVF三张特殊装备栏任务完成券的纯规则，解锁辅助装备、魔法石和耳环；不发放跳过任务的普通奖励。上述搭配是测试服固定赠礼政策，不声称代表唯一最优加点或原生毕业标准。

维护前可先在匹配资源上生成并检查蓝本；无须停服解析资源。正式发放按[离线维护合同](../../Docs/OfflineMaintenance.md)停止精确目标服务并重新获取快照，再使用同一蓝本快速规划：

```text
Serve100.Import95Jp asura-blueprint <110-pvf> <110-profile> <new-private-blueprint.json>
Serve100.Import95Jp asura-snapshot <private-database-profile> <new-private-snapshot.json>
Serve100.Import95Jp asura-plan <snapshot.json> <blueprint.json> <new-private-plan.json>
Serve100.Import95Jp asura-check <plan.json> <110-pvf> <110-profile>
Serve100.Import95Jp asura-apply <private-database-profile> <plan.json> <reviewed-sha256> <110-pvf> <110-profile> <stopped.service,other.service> <new-private-audit-directory>
Serve100.Import95Jp asura-verify <private-database-profile> <plan.json> <stopped.service,other.service>
```

目标限定为 `dnf110_import95_` 测试库，沿用上述私有profile、维护容器和凭据文件配对。snapshot只读、不登录；按一致事务冻结注册账号、角色ID/名称键/槽位/revision、既有资产身份和位置、永久UID登记、完整账号及分配器行和既有活动收据。不会复制旧角色玩法JSON或旧资产属性到计划。apply复算资源蓝本和完整新增行，核对精确服务均已停止、无其他数据库连接，取得正式排他write lease，再一致备份、持久落盘intent；全部新角色、完整装备/detail、UID/宠物序列和两层永久收据在一个事务提交。新角色触发器继续登记永久角色身份。提交后通过新连接逐字段回读全部新增行，并核对既有规划字段和分配器。

每账号永久收据保存活动、来源蓝本摘要、实际新角色ID及UID；总操作收据保存计划/快照/蓝本摘要和人数，不把旧玩家存档复制进foundation。备份、完整冻结计划及intent/result只保存在私有目录。换计划、改名、删除赠礼角色、换owner或恢复审计文件均不产生同活动的再次领取资格。原计划重跑先核对持久摘要及账号收据，不能再次插入；提交结果不明时保留原计划和operation核查，不用缺少result推断未提交。verify适合恢复在线前的严格读回；后续合法游玩改变revision或位置后，需要按永久收据审计，不能覆盖新进度。

`asura-coldread <profile> <plan> <stopped-units>` 经过正式登录、选角和完整资产读取，会改变owner/epoch，仅用于独立演练，不要求在线上执行。`asura-self-test <restricted-s9a1_test-profile> <blueprint> <new-report.json>` 使用主测试框架同格式、严格限定 `s9a1_test_` 授权的MySQL账号，创建并清理随机独立schema，覆盖已有/空/未初始化账号、旧角色和未知JSON保留、旧revision拒绝、真实SQL中途失败整批回滚、模拟丢失COMMIT响应后的持久收据恢复、防重规划、正式冷读和锁竞争。`asura-fail-sql` 参数同apply，仅允许 `_asura_rehearsal` 后缀库；第30次真实插入后触发SQL错误。只有该专用独立恢复库允许将服务列表写为 `@isolated-rehearsal`。

自动验证不代表客户端UI验收。用户待验：列表中新增“赠礼天帝…”角色能进入城镇，职业显示真·阿修罗；装备、融合、智力红字+15、技能栏、装扮外观、宠物、护石与符文正常显示和使用。线上执行前仍需最终审阅计划SHA256；不自动上传或写入远端。

### 已赠礼角色主线与特殊装备栏修复

旧蓝本遗漏的主线和装备栏状态使用 `asura-progress-*` 独立维护入口修复。目标必须来自指定已提交赠礼operation的总回执及逐账号回执，不能按名称猜测角色，也不重建已删除或转移账号的角色。正式资源提供110主线目录、章节终点及490016730/731/732三张任务完成券，补齐其对应674/649、675/650、2635/2636任务。只增加所需任务完成标志，并删除本轮已完成主线或装备栏的活动任务；保留既有非零完成标志、已选答案、其他活动任务、技能点、钱包、资产和未知JSON。遇到与正式章节规则冲突的既有答案整计划拒绝，不覆盖玩家选择。

```text
Serve100.Import95Jp asura-progress-plan <private-profile> <original-gift-operation-guid> <110-pvf> <110-profile> <new-private-plan.json>
Serve100.Import95Jp asura-progress-apply <private-profile> <plan.json> <reviewed-sha256> <110-pvf> <110-profile> <stopped.service,other.service> <new-private-audit-directory>
Serve100.Import95Jp asura-progress-verify <private-profile> <plan.json> <stopped.service,other.service>
Serve100.Import95Jp asura-progress-self-test <restricted-s9a1_test-profile> <old-gift-blueprint> <110-pvf> <110-profile> <new-report.json>
```

plan为一致只读快照，不登录账号；可提前试算，正式apply必须使用停服后未变化的计划。只冻结原赠礼角色完整行和永久回执，普通装备/武器完整行只保留摘要。apply复用既有目标库、停止状态、无其他连接和官方write lease约束，重新按匹配PVF复算，再一致备份、落盘完整私有intent，单事务CAS更新角色玩法JSON及revision并保存逐角色永久修复回执和紧凑总回执。永久回执记录变化任务、前后摘要和计划摘要，不复制完整旧存档。提交后使用新连接核对全部目标角色、原资产摘要和回执；verify用于恢复在线前严格回读，不启动客户端、不更换owner或最后选角。

同计划重跑只核对提交回执；新计划根据逐角色永久修复事实跳过，不重复推进revision。原本已满足全部状态的角色保持JSON字节不变，零变化计划不隐式写库。结果不明保留原operation、计划及审计目录查证，不换operation重试。`asura-progress-fail-sql` 参数同apply，仅接受 `_asura_rehearsal` 专用恢复库，在首个角色及其回执写入后触发真实SQL错误。独立MySQL自测覆盖整批回滚、丢失COMMIT响应恢复、过期行/转移账号拒绝、改名和已有进度/资产/未知JSON保留、防重及正式冷读。用户待验：原赠礼角色主线进度和三格特殊装备栏正常显示、已穿特殊装备可正常使用；客户端UI状态仍为NOT_OBSERVED。

## 110CN 能量核心存量账号归属迁移

`account-material-*` 只处理真实资源hash匹配的10341835能量核心、10341836超导能量核心。将旧普通背包、个人仓库和扩展个人仓库实例原行迁入账号共享list44材料区24～63；已有正确共享实例不动。每堆保持原UID、数量、完整attributes/raw119/detail，template_json仅补 `AccountMaterialInventory=true` 并保留其他及未知字段；不合堆、不拆分、不重建物品。同账号多堆分别占空格，已有命运收藏0～23和其他占位保持；容量不足、占位registry不一致、资源hash或原owner不匹配时整计划拒绝。账号金库等其他来源明确拒绝，不静默遗漏其位置登记。

```text
Serve100.Import95Jp account-material-plan <private-profile> <110-pvf> <110-profile> <new-private-plan.json>
Serve100.Import95Jp account-material-apply <private-profile> <plan.json> <reviewed-sha256> <110-pvf> <110-profile> <stopped.service,other.service> <new-private-audit-directory>
Serve100.Import95Jp account-material-verify <private-profile> <plan.json> <stopped.service,other.service>
```

此入口须配套正式 `AccountMaterialInventory` 资源/运行时规则及schema15的list44约束；普通本地和账号物品语义不变。plan使用一致只读事务冻结匹配完整实例、相关角色/账号revision、44占位/registry及UID身份索引，不读取其他玩家玩法存档。正式操作停服后重新规划；apply复算完整计划、核对停止状态和其他连接、持官方write lease，先完整备份并持久落盘intent，再单事务原行CAS、补共享位置登记、相关角色revision及账号asset_revision各推进一次、保存永久操作收据。数据库生成account_slot且既有身份触发器继续拥有UID索引；提交后独立连接核对全部前后事实、未变UID/index及收据，再落盘result。

同一计划重跑只核对原收据，不再次移动或推进修订；新计划见到已正确共享的实例为零变化，不隐式写库。结果不明保留原operation和计划核查，不能换operation盲目重试。verify适合恢复在线前精确读回，后续正常兑换改变数量后按持久收据审核。私有计划、备份及审计不提交Git。`account-material-fail-sql` 参数同apply，仅接受 `_account_material_rehearsal` 专用恢复库，在首个实际UPDATE后失败，验证整批回滚；也仅该专用库可使用 `@isolated-rehearsal` 服务哨兵。客户端实际材料显示与兑换由用户验收。

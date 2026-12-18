# 服务端构建、配置与运行

Git仓库自带服务端需要的频道脚本、sk.dat和解码配置，不提供Script.pvf。运行前需要自行提供与客户端一致的PVF作为本地只读输入，支持自行编辑；补齐后服务端可以在没有DNF.exe或游戏启动器的机器上独立运行。客户端启动另见[ClientStartup](ClientStartup.md)。

## 首次准备与启动

全新本地库完成 prepare/initialize、写入正式 DatabaseId 后，可执行 `dotnet <Host路径>/Serve100.Host.dll --root <运行目录> --activate-release-database` 打开首次写入。该命令沿用空库激活校验，只接受身份匹配、正式初始化且仍无业务修改的本地模块库；已有玩家库继续使用迁移和恢复流程。

1. 准备 Git、.NET 10 SDK 和已确认实例身份的 MySQL 8.4。Windows BAT 入口使用系统 PowerShell 5.1，首次编译需要 NuGet 依赖。启动前按下文填写数据库配置。
2. 准备匹配的完整客户端，DNF.exe与Script.pvf在同一目录。一键启动选择客户端后，在服务端缺少PVF时自动准备非空文件的本地副本，不限制固定大小或SHA256。仅启动服务端时也可自行将Script.pvf放到 `Server/Data/Pvf/Script.pvf`，运行[CHECK_RESOURCES.bat](../Tool/Commands/CHECK_RESOURCES.bat)确认文件存在且非空。Git检出和Git源码ZIP均不包含该文件，本仓库不提供PVF下载链接。
3. 日常使用双击[一键启动.bat](../一键启动.bat)打开新版登录器，选择客户端后点击“启动游戏”；首次使用需要 WebView2 Runtime。使用说明见[开始使用](../开始使用.md)。只需前台服务端时用 [START_SERVER.bat](../Tool/Commands/START_SERVER.bat)。
4. 脚本先核对资源，自动生成缺失的config/local.json；无.git的源码ZIP会建立本地源码导入快照并检查Git对象完整性，再自动编译并运行Host。已有Git仓库、配置与数据保留，本地PVF由Git忽略，不纳入源码快照。
5. 等实际日志出现ResourceReady和FoundationReady，服务端监听目录7001、普通游戏10019、自由决斗10501和排位10252；后两者可按[入口合同](Modules/Entry.md#决斗场选择入口)配置。停止用[STOP_SERVER.bat](../Tool/Commands/STOP_SERVER.bat)或前台Ctrl+C。

不附.NET运行时或编译输出，源码首次使用仍必须编译，BAT替使用者完成这个步骤。已有Git但无提交时需要开发者先提交；源码ZIP不要嵌在其他Git仓库内。自身实例仍运行时拒绝覆盖在线DLL。启动失败的交互窗口等待回车，自动化调用返回非零退出码。

## 运行资源布局

默认相对路径以源码Server为根：

```text
Data/
  channel_info.etc
  resource-manifest.json
  Pvf/
    Script.pvf
    sk.dat
    Client100Profile.json
```

上述布局中Script.pvf由用户在本地补齐，其余三个资源及清单随Git提供。已验证的参考PVF为SK封装的302793466字节，SHA256为 `8D305CF207B2372A4E73FD308F3964ECCFCDCD65F7A2F097B22C42C70EF3A465`，服务端只读其副本。现有本地PVF保留，禁止用 `git add` 或 `git add -f` 重新纳入跟踪。运行[CHECK_RESOURCES.bat](../Tool/Commands/CHECK_RESOURCES.bat)检查PVF存在且非空并记录实际SHA256，以及三个默认配套输入的大小与SHA256；可在本机配置`Resources:PvfSha256`固定本次部署的期望摘要。若配置`Gameplay:ClientDirectory`，同时检查两端PVF大小与SHA256一致。实际Host启动也在打开玩家库和监听端口前独立检查这些条件；未配置客户端目录的独立服务端仍可运行。参考资源身份及条目哈希见[特殊资产](Modules/SpecialAssets.md#配套资源身份与启动检查)。高级 Tool/Commands/START_SERVER会自动调用同样检查。资源来源与交付边界见[BundledResources](BundledResources.md)。

## 配置与数据库

公共默认配置为Server/config/server.json，本机覆盖为config/local.json，优先级仍为server.json→local.json→SERVE100_NEXT_环境变量，双下划线表示层级。默认配置指向上述Data布局，要求本地已补齐PVF，不填写客户端位置：

```json
{
  "Gameplay": {
    "LocalAccountEnabled": true,
    "ClientDelegatedCombatEnabled": true,
    "ChannelScript": "Data/channel_info.etc"
  },
  "Resources": {
    "Pvf": "Data/Pvf/Script.pvf",
    "ClientProfile": "Data/Pvf/Client100Profile.json"
  }
}
```

ClientProfile是PVF封装解码配置的历史字段名。需要自定义资源位置才修改这三个字段；sk.dat放在PVF旁边。资源检查对自定义路径确认文件存在性，Host随后验证封装和必需业务资源。PVF清单摘要仅作来源参考，自行编辑不必更新清单。修改后重启服务端以重新加载；客户端和服务端应使用一致版本。首次准备只在服务端缺少PVF时复制，后续修改客户端副本不会自动覆盖已有服务端副本。Host仍检查封装可解析性及必需业务字段，换资源后的实际兼容仍需重新验收。

ClientDelegatedCombatEnabled明确启用旧服本地战斗模式：客户端计算伤害与怪物HP，服务端校验当前生成对象并共同保存死亡、经验、任务和收据。此模式依赖LocalAccountEnabled和127.0.0.1入口，未开启时报告只作观察；它不提供逐击服务端伤害裁决。具体范围见[Combat](Modules/Combat.md)。

经验活动在本机 `Server/config/local.json` 的 `Gameplay` 中设置 `ExperienceMultiplier`，例如10开启十倍、1恢复普通经验。只修改该字段并保留原配置，重启服务端后生效；支持1～100的整数，没有自动结束时间。活动计算、封顶及历史领取边界见[成长规则](Modules/Skills.md#经验与疲劳)。启动日志 `LocalExperienceEventConfigured` 记录实际倍率与已启用经验来源。

以 [local.example.json](../Server/config/local.example.json) 为模板，在本机配置 `Storage.MySql.Database`、`ServerUuid` 和 `DatabaseId`。分别由模板中的两个环境变量提供运行与维护连接。前者只授予业务所需权限，后者用于明确的结构准备和维护操作。连接配置中的实例 UUID、schema 和库内逻辑 ID 必须匹配。

新服需先准备空 schema，再执行发布说明中的准备和初始化步骤。现有存档按迁移计划封存、转换和核对后使用。两种流程都在激活门禁打开后启动 Host。个人配置、凭据、数据库、备份和运行日志保存在本机授权目录。参见[发布入口](PublishedReadme.md)、[存储合同](Modules/Storage.md)和[迁移计划](Plans/2026-11-10-mysql/PLAN.md)。

`Gameplay:UnlimitedRaidChallenges` 缺省为 `true`：已接入的普通团本、洞察之眼、魔界大战、流放者山脉和黑鸦之境不再限制日／周入场、挑战和通关奖励次数，每次实际完成仍按同一场的永久凭据防止重复发奖。等级、前置、队伍、门票与疲劳仍依原规则校验；设置为 `false` 使用原次数政策。该值在启动时冻结，变更需下一次正常启动后生效；不会热修改在线玩法或历史记录。启动日志 `LocalRaidChallengePolicyConfigured` 记录实际开关，细节归各玩法模块文档。

## 编译与修复

本地游戏启动入口先检查固定端口7001/10019，发现占用时报告PID和程序路径，并在客户端准备、编译之前停止；请关闭占用服务端所属目录的实例后重试，不自动终止其他实例。仅服务端模式保留自定义/临时端口，由Host校验。当前完整资源预热的就绪等待默认为600秒，可用 `ReadyTimeoutSeconds` 调整（5～900）；仍保留就绪身份核对、截止时间和失败清理。

启动入口先校验已安装的服务端源码、SDK、构建配置和产物，匹配时跳过编译。需要编译时，把启动时的源码复制到独立候选并核对字节，再编译和原子安装这份快照。构建期间主目录的后续编辑或提交留待下次编译，不使已经成功的候选失效。安装前仍检查候选源码未被修改、运行配置和资源未变化；失败时保留候选和日志，并恢复上一份产物。候选目录的 `source-snapshot.json` 与 `Server/runtime/installed-source.json` 记录本次实际使用的源码身份。

复制候选期间若源码发生编辑、增加、删除或改名，入口会重新获取完整清单并复制，最多自动尝试5次，清除上轮复制的过期文件；只有逐文件校验及源清单复核通过才开始编译。持续编辑导致无法冻结时明确停止，保留原安装与排错材料，待编辑结束后重试。权限、路径边界等其他错误不作为源码变化忽略；候选冻结后的修改、运行配置及资源变化仍按上述安装保护处理。

只想编译或测试可单独运行BUILD.bat、TEST.bat --suite basic，basic仍使用独立合成资源。准备修改按[AGENTS](../AGENTS.md)、[CONTRIBUTING](../CONTRIBUTING.md)、[RepairGuide](RepairGuide.md)选择模块；实际检查见[Testing](Testing.md)。

## 清理临时产物

双击[清理临时产物入口](../Tool/Commands/CLEAN_TEMPORARY.bat)，先查看按磁盘实际分配大小排序的清单，输入 `Y` 后清理，直接回车只预览。从仓库根命令行可执行：

```powershell
.\Tool\Commands\CLEAN_TEMPORARY.bat -Mode Preview
.\Tool\Commands\CLEAN_TEMPORARY.bat -Mode Clean
```

脚本仅处理主仓库中的可再生成 `bin/obj` 缓存、旧成功客户端工具构建缓存，以及有匹配成功回执和固定字节身份的 `fixture-x64.dmp` 合成测试文件。合成 dump 删除前完整验证零填充内容，保留测试回执和日志。默认保留最近一小时有写入的产物、最近三组客户端工具构建、当前和上一组已选择工具对应的候选，以及存储清单显式保留路径；可用 `-MinAgeHours` 和 `-KeepRecent` 调整保留时间和组数。

源码、PVF、配置、玩家数据库、真实崩溃 dump、原始日志、失败或身份不明的候选、`LocalBuilds` 源码快照与回滚、已安装服务端和仓库外目录保留。检测到本仓库构建/诊断测试活动或无法取得构建锁时不删除；清理不结束游戏或服务端。未知旧目录不能仅凭文件名、大小或年龄删掉。

清单区分逻辑长度与 NTFS 实际分配，压缩文件的逻辑大小不等于可释放空间。计划、删除结果及前后磁盘余量记录在 `Work/CleanupReports`；部分失败返回非零退出码并保留具体原因。必要时先关闭正在执行的构建，再重新预览。

## 客户端与可选研究输入

一键启动会在关闭旧会话后选择完整客户端，工具缺失或损坏时自动编译并安装启动器与资源兼容工具，不需要另找二进制；已有完整工具复用。也可从仓库根运行 `.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<完整客户端目录>'` 提前单独准备，或在服务端就绪后按[客户端工具](../ClientTools/README.md)使用独立客户端入口。工具包按版本保存，已有本机配置保留；日常入口传递 `-BuildOnly` 不执行开发自测，单独构建入口保留自测。当前匹配启动器与入口仅支持本机127.0.0.1:7001/10019，分开启动不代表远端联机已通过。客户端程序、PVF与编译输出不在Git源码包内。

客户端工具构建不以瞬时空闲物理内存或虚拟内存达到2.5 GiB作为启动条件；Windows可回收缓存或使用分页内存。脚本保留串行编译、进程树预算、超时回收和失败日志，实际编译失败时不选择未完成的候选包。

PRECHECK_INPUTS.bat、--check-inputs、--prepare-client和Tool/Commands/LAUNCH_CLIENT.bat保留可选研究入口，需要额外客户端或冻结证据；它们不属于普通服务端启动步骤。full只有显式--evidence-root才加入原始回放，原始证据仍另备。

应用层帧记录在runtime/logs/frames.jsonl；工具菜单提供日志快照和网络抓包。具体见[Capture](Capture.md)和[Troubleshooting](Troubleshooting.md)。

`--check-inputs` 输入预检对客户端和服务端PVF均不要求固定SHA256或大小；只记录当前摘要，并检查文件非空、读取期间稳定，服务端继续做格式及必需资源只读准备。其他固定客户端文件、profile、频道脚本及冻结的33文件原始证据仍按各自身份校验。记录PVF摘要不代表匹配历史输入；未指定原始证据的full资源回归与冻结证据预检分别记录。

服务端产物可复用时，启动仅校验服务端范围的源码/构建输入和完整 Host 产物，不再复制候选、创建 worktree、编译或部署。该校验仍读取文件内容，不能仅凭时间戳跳过变更；仓库其他资源和登录器素材不参与服务端复用扫描。`Server/runtime/local-start-timing.json` 中 `BuildCheckSeconds` 单独记录校验耗时，`PreparationSeconds` 记录关闭旧会话、资源准备和校验至启动前的总耗时；冷编译及服务端初始化分别统计，不能把整个流程保证为固定十秒。

已就绪服务端的登录器交接另有 `ServerReused` 标记，`StartupSeconds=0` 表示没有创建新服务端，不能当作冷启动耗时。输入检查仍按内容读取，不以时间戳替代；路径检查使用原生文件属性逐级拒绝重解析点，减少重复 PowerShell 路径解析开销。交接行为见[分开启动](ClientStartup.md)。

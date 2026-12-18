# S9A1 本地登录器 UI（试用版）

这是从复刻启动器布局迁入的 WebView2 宿主。它默认进入 `local` 本地单机模式，不调用远程账号接口。源码仓库的“一键启动”和“编译并启动”已接入登录器：先关闭旧会话，按源码摘要及产物哈希准备 `Work/LauncherUI` 下的独立版本，再打开窗口。点击“启动游戏”时，源码模式调用 `Tool/Local-Run.ps1 -NonInteractive`，发布包模式调用 `Start-Game.ps1`，因此关闭、资源准备、服务端就绪与客户端兼容启动仍由原入口负责，调用不会再次打开登录器。

“编译并启动”会强制编译登录器，并把 `BuildRun` 传给后续源码启动。项目已保存目录和显式 `-ClientDirectory` 会带入窗口，超时、抓包及已停止数据备份选项继续传递；一键关闭按路径、PID、启动时间及参数核对本项目登录器后关闭。高级入口的 `-ServerOnly`、`-NonInteractive` 保留直接运行行为。

## 源码运行

从仓库根目录执行：

```powershell
dotnet run --project .\ClientTools\LauncherUI\LauncherUI.csproj -- --root (Resolve-Path .)
```

首次运行需要安装 WebView2 Runtime。客户端目录也可以预先设置：

```powershell
$env:S9A1_ROOT = (Resolve-Path .).Path
dotnet run --project .\ClientTools\LauncherUI\LauncherUI.csproj
```

## 发布试用版

```powershell
dotnet publish .\ClientTools\LauncherUI\LauncherUI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\Work\LauncherUI
```

发布后运行 `Work\LauncherUI\S9A1LauncherUI.exe`。发布目录的上级目录需要包含 S9A1 发布包的 `Serve100.Host.exe`、`Start-Game.ps1`、`ClientTools` 和 `Server`；源码运行时用 `--root` 指定仓库根目录。

## 服务端开关与状态

Release 的启动进度覆盖客户端校验、旧会话退出、服务端资源初始化、游戏启动和退出监视交接。百分比表示已到达的阶段，不估算 PVF 读取字节；新目录没有缓存时明确提示首次构建。实际下载更新才显示更新状态，检测到可用更新不会把普通启动误标成更新。游戏交接完成后，按 game-session.json 的客户端完整路径、PID、创建时间核对运行状态，退出后恢复启动按钮。

登录器名称统一为“黎明之光”。左下角以 14px 显示服务端实际状态，核对就绪记录对应的进程 ID、启动时间及本项目 Host 路径；失效的旧就绪文件不再显示绿色就绪。源码版提供“开启服务端 / 关闭服务端”，复用 `Tool/Local-Run.ps1 -ServerOnly -NonInteractive -NoCapture` 的准备、构建、归属检查和关闭流程，不启动客户端；发布包没有该源码入口时不开放这两个按钮。关闭操作会使正在连接该服务端的游戏断线，按现有关闭流程等待保存。

## GM 工具与客户端目录

首次打开未配置有效客户端时，会说明目录要求并打开选择框。必须选择直接包含 DNF.exe、Script.pvf、配套 DLL 和 ImagePacks2 / Music / SoundPacks 的完整客户端根目录；缺少或为空的文件逐项提示，拒绝保存错误目录。取消后仍可使用登录器，启动游戏时再次引导选择。此处只检查目录完整性，实际版本兼容仍由启动入口的配套检查器验证；发布包也读取自身 config/client.local.json 的已有选择。

PVF 校验及 GM 索引在独立子进程和后台任务中加载，不占用启动任务状态，可与服务端启动同时进行；加载期间只禁用 GM 发放。切换目录先取消并等待上一索引进程退出，防止旧结果覆盖新目录；关闭窗口时取消并回收索引进程。启动时仅在源码模式离线读取 HEAD，不执行发布包在线更新检查。

左侧导航固定提供“GM 工具”和“同步服务端最新代码”，不再显示空的悬浮工具箱。GM 页面显示当前客户端目录；登录器启动时自动加载已选客户端的名称索引，打开 GM 页面时刷新角色列表，也可更换目录或重新解析。目录优先级为显式启动参数、项目运行配置（含环境变量覆盖）、登录器保存的目录。源码模式只将本项目的 `Server` 目录交给索引器，索引输出按项目隔离；切换客户端时清除旧目录的搜索结果和角色列表。

支持物品名称的部分匹配、空格分隔的多个关键词，以及 ID / 路径搜索；结果显示名称、ID、类别和资源路径，完整匹配优先。超过 200 项显示总数并提示缩小范围。名称目录保存在 `%LOCALAPPDATA%/S9A1/LauncherUI/catalogs/<项目标识>/item-index.json`，绑定 PVF 内容 SHA-256、客户端解析配置摘要及解析器版本；每次加载核对内容，匹配则复用，变更或损坏则原子重建。内存字符索引按候选集合搜索，切换客户端时替换；没有名称的条目仍可按 ID / 路径查找。每个项目保留一份当前索引；上限为 60 万条、64 Mi 字符和 256 MiB 文件，单项名称最多 4096 字符，超限明确拒绝或将异常名称保留为无名项。索引是可删除重建的资源投影，不包含玩家存档。

角色列表只读服务端配置的 MySQL 逻辑库。页面分别显示健康空库、尚未激活和库身份变化。名单绑定逻辑库 ID，发放请求沿用该 ID。账号须有 GM 权限。角色在线且在城镇时立即投递；服务端未启动或目标角色离线时，将稳定操作编号、目标角色和发放参数写入 `Server/runtime/gm-mail-outbox/<逻辑库ID>`（发布包为根目录 `runtime/gm-mail-outbox/<逻辑库ID>`），提示“离线投递已保存”。角色上线进入城镇后自动经过现有角色队列和邮件事务投递，不在离线时直接修改玩家数据库。成功提示包含目标角色、物品、数量和邮件号，确认永久收据后才报告成功；本次登录器会话中结果未确认的邮件必须用原参数重试，复用同一操作编号。角色重选、新建后重新打开 GM 页面刷新列表。装备数量为 1，道具数量遵守 PVF 堆叠上限；不支持的特殊实例由服务端拒绝。小晶体和灵魂共 12 类共享材料在邮件领取后进入账号固定共享槽，可跨角色读取；普通武器、称号、材料、配方、徽章、符文来源及宠物消耗品沿已支持附件规则发放。时装、宠物及宠物装备仍须使用游戏内 GM 专用发放，普通邮件入口明确拒绝。游戏内邮件显示和领取由用户验收。

验证：`powershell -NoProfile -File Tool/Test-LauncherUIGm.ps1`、`node Tool/Test-LauncherUIFrontend.cjs`，以及 `Tool/Commands/TEST.bat --group GmItemCatalogTests,LocalGmHostTests --case "GM name catalog" --case "GM launcher mail"`。均不启动客户端。实际 PVF 与共享仓库回归可用 `Tool/Commands/TEST.bat --suite full --group LocalGmHostTests,LocalGmGameTests,SharedMaterialRulesTests,SharedMaterialStorageTests,SharedMaterialSourcesTests,SharedMaterialResourceTests`，只读实际资源、使用独立测试库。

## 本机 MySQL 存档备份与隔离演练

源码版的“存档管理”已接入 MySQL 整库一致备份、最近 200 份完整快照列表和打开备份目录。先退出游戏并关闭本地服务端，再点击备份；工具取得与启动入口相同的生命周期锁及数据库维护锁，按生效的本机配置核对实例 UUID、逻辑库 ID、schema、端口和阶段。其他进程仍持有 writer 时不备份。快照保存在本项目 `Work/SaveBackups`，目录及中间文件仅当前 Windows 用户可读，不将数据库或凭据纳入 Git。

首次使用时，管理员复制 `Server/config/save-management.example.json` 并填写 MySQL 8.4 工具目录及只包含 `[client]`、`user`、`password` 的 owner-only option 文件路径，然后在页面点击“选择维护配置”。配置导入到本项目忽略的 `Server/config/save-management.local.json`，配置本身不含密码。备份凭据须可读取实际源库的全部表和触发器；不复用普通游戏登录密码。源码版所需工具不存在时明确提示，不声称发布包和云服已接入本机存档管理。

可选 `Rehearsal` 配置为 `{ "ServerUuid": "目标实例UUID", "Port": 3307, "Database": "s9a1_test_加32位小写十六进制", "CredentialsFile": "C:/Private/restore.cnf" }`。由管理员在回环 MySQL 8.4 上预建 `utf8mb4 / utf8mb4_0900_bin / DEFAULT_ENCRYPTION=NO` 的空 schema，并为目标专属账号仅直接授予该精确 schema 的 `SELECT, INSERT, UPDATE, CREATE, REFERENCES, ALTER, TRIGGER`，不授予全局或通配范围权限。目标必须区别于当前源库；页面和确认窗口显示实际目标端口和 schema。

“隔离恢复演练”复用 `Restore-MySqlStandalone.ps1`，只向该预建空测试库恢复。新备份使用 `mysqldump-primary-key/v2`：保留全部数据和触发器正文，仅移除 mysqldump 的标准触发器 DEFINER 声明、统一 LF 换行，让目标触发器归属精确恢复账号。恢复后按同一 profile 再导出，完整摘要一致且数据库 ID、阶段、writer generation、存储格式和触发器校验通过才生成 proof。现有 v1 命令行备份默认行为保留；没有存储格式字段的旧清单按格式 1 解释，新清单记录精确格式，当前只接受已发布的 1～6。页面仅列出新 v2 完整快照，未完成或无效清单不提供演练入口；载荷摘要在实际演练时复验。

演练通过不会替换或切换当前玩家存档；实际原库回退、单账号导入、新库切换不在本批支持范围。目标成功后已不为空，再点演练会拒绝；失败目标也保留检查，不自动清空重试。配套程序、资源和配置须另行保留。`-DryRun` 只核对配置/所选清单并返回来源和目标，不打开 MySQL、不创建备份。

验证：`powershell -NoProfile -File Tool/Test-LocalSaveManagement.ps1`、`node Tool/Test-LauncherUIFrontend.cjs`、LauncherUI Release 构建，以及 `Tool/Test-LocalSaveMySql.ps1 -ConfigPath <受限测试配置> -RehearsalProfilePath <专属隔离目标说明>`。真实 MySQL 探针复用现有随机 schema 夹具创建带角色、物品和邮件的活动源库，校验干运行、配置变化拒绝、整库导出、跨实例恢复、重复/篡改拒绝、源库再次导出不变；专属目标恢复后保留供检查。未启动游戏或桌面登录器，实际页面操作为 `NOT_OBSERVED`。

## 源码版同步服务端最新代码

点击左侧“同步服务端最新代码”打开独立窗口，可缩放、最大化；重复点击会回到已有窗口。窗口展示项目与客户端目录、本地分支、origin 目标分支、登录器版本、服务端状态及检查时间。本机 HEAD 在启动时离线读取，点击“检查更新”获取 origin 的最新提交信息（不修改当前源码），查看待更新列表后点击“同步并编译启动”。每条提交显示短哈希和标题，可展开完整哈希、作者、时间及完整说明；远端新增和本地独有提交分别列出，不截断历史。更新后列表标记为“本次更新”，当前 HEAD 切换为实际应用的提交。检查后本机 HEAD、跟踪分支或远端目标变化时停止同步，要求重新检查。

独立窗口同时展示目标提交完整说明、两个版本之间的文件增删改，以及检查时的暂存区、工作区和未跟踪文件快照。重命名按删除与新增显示，忽略文件不列入；这些快照不是持续刷新的工作区状态。操作记录路径及备份恢复引用在生成后显示，失败可展开完整错误。关闭同步窗口不会取消任务，再次打开继续查看；窗口共用登录器现有任务状态，不另起同步进程。发布包模式明确提示不支持源码同步，发布包在线更新检测及下载安装入口已停用。

同步页显示当前阶段、经过时间和 Git 实际下载进度；没有可计算的整体百分比时使用不定进度条。覆盖连接检查、下载、备份、应用源码、编译登录器/客户端工具/服务端及启动等待。网络失败保留本机 HEAD，提示检查网络、权限和 Git 代理/VPN；检查过程可取消，失败后可重新检查。源码版不读取 Release ZIP 更新清单，也不自动拉取代码；普通“启动游戏”继续使用本地代码。

同步复用 `Tool/Local-Run.ps1 -Mode BuildRun -NonInteractive -SyncOrigin`：持有现有启动锁并关闭本项目旧游戏会话，强制 fetch 当前分支跟踪的 origin 分支；没有 origin 跟踪设置时使用 origin 上的同名分支。随后保存原 HEAD 及暂存、未暂存、未跟踪文件的恢复引用，将源码对齐远端提交，编译登录器、配套工具与服务端并启动游戏。不会自动合并本地改动，也不推送远端。正在运行的登录器保留到本次启动结束，新登录器产物下次打开生效。

本机 `local.json`、忽略的 PVF 和运行存档原位保留，不执行 `git clean`。远端文件与本地保留文件冲突、远端包含运行数据、分离 HEAD、正在合并/变基或拉取失败时停止；编译或启动失败也不会报告同步启动成功。Git 单步超时三分钟后终止该子进程树。恢复及失败记录保存在 `Work/OriginSync/<时间及标识>/sync.json`，其中 `BackupRef` 保留原提交，`WorktreeRef` 保留原暂存区、工作区和未跟踪文件。恢复时先关闭游戏和服务端，从 `BackupRef` 建立恢复分支，再按需执行 `git stash apply --index <WorktreeRef>`，不要把恢复内容自动叠加到新的线上代码上。

**尚未推送到 origin 的本地修复也会进入恢复副本。** 若希望同步服务端最新代码后继续包含这些修复，应先按项目发布流程将其合入 origin；登录器不会代为上传。

## 日志与发布包更新

启动游戏及服务端开关的每次操作日志保存到 `%LOCALAPPDATA%/S9A1/LauncherUI/logs/<项目标识>/<时间及标识>.log`，主日志记录退出码，同目录的 `.stdout.log`、`.stderr.log` 实时保存输出。日志使用直接文件句柄，不因后台游戏或退出监视继承输出句柄而等待它们退出。失败弹窗显示具体日志绝对路径及该项目 runtime 日志目录，可选择打开本次日志所在目录；设置中的日志入口也指向最近一次日志。提权启动仍保留完整输出，后台 GM 索引失败在 GM 页面显示独立日志路径。查看或发送日志前可检查其中的本机路径等信息。

发布包在线更新已停用：不读取远端清单，不使用旧 updateUrl 或 S9A1_LAUNCHER_MANIFEST_URL 配置，不下载或安装远端 ZIP。“启动游戏”始终启动本地版本；设置页显示停用状态并隐藏更新按钮。源码模式的 Git 提交检查及用户主动同步流程保留。

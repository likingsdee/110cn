# Windows x64 Release 使用说明

完整解压后保留 Serve100.Host.exe、DLL、原生依赖、ClientTools、Plugins、config 和 Licenses。服务端、客户端启动工具和测试插件加载器均为自包含程序，不需要另装 .NET Runtime 或 SDK。游戏客户端需自行准备，与包内 PVF 保持匹配。

服务端使用本机 MySQL 8.4。首次安装运行 `init-config.bat`，在 `config/local.json` 的 `Storage.MySql` 中填写 schema 和实例 UUID，通过配置指定的环境变量分别提供运行和维护连接。空 schema 由管理员单独创建。

本页适用于本地PUBLISH工具生成的程序包。发布工具已经校验并复制四个运行输入到本程序目录：Data/channel_info.etc、Data/Pvf/Script.pvf、Data/Pvf/sk.dat和Data/Pvf/Client100Profile.json。PVF来自构建机器自行提供的匹配原始文件，profile用于封装读取；清单见Data/resource-manifest.json。这种完整程序包无需再补资源。Git仓库及Git源码ZIP仅提供另外三个资源，不提供PVF；清单的IncludedInGit标记说明Git范围，不改变本地程序包内容。

双击“一键启动.bat”。首次运行会提示选择完整客户端目录（包含 DNF.exe），检查通过后保存到本包 config/client.local.json；后续直接双击即可启动服务端和游戏。已保存目录失效时会重新提示选择。启动器要求管理员权限，出现系统提示时选择允许。服务端配置首次自动创建，已有 config/local.json 保留。

需要更换客户端时运行 `一键启动.bat -SelectClient`，也可传入 `-ClientDirectory "D:\游戏\DNF100"`。`-CheckOnly` 仅检查并保存目录，不启动游戏或服务端。取消选择或兼容检查失败不会替换原保存目录。

也可运行“!启动登录器.bat”。发布包在线更新已停用，启动游戏直接使用本地版本，不检查或下载远端安装包。没有有效客户端时，登录器会引导选择直接包含 DNF.exe、Script.pvf、ImagePacks2 的完整目录，并列出缺失文件。GM 的 PVF 名称索引在后台加载，可同时点击启动游戏。启动时显示阶段进度；新发布目录首次构建服务端 PVF 缓存可能需要一两分钟，后续复用缓存。完成后显示“游戏运行中”，不会等待游戏退出才结束进度。操作失败时弹窗显示本次详细日志路径，并可选择打开所在目录；启动脚本输出位于 `%LOCALAPPDATA%/S9A1/LauncherUI/logs/<项目标识>/`，服务端初始化输出位于本包 `runtime/logs/startup/<启动标识>/`。

再次启动前请先退出游戏。一键启动会等待本包上一次服务端正常关闭、启动当前服务端并核对就绪身份后，再启动客户端；不会结束其他目录的同名进程。服务端就绪默认等待600秒，以容纳完整资源冷启动；可通过一键启动参数 `-ReadyTimeoutSeconds` 调整（5～900秒）。启动失败查看 runtime/logs 和 runtime/client-launch/runtime/logs。客户端启动失败或取消管理员提示时服务端仍运行，可以重试或执行 stop-server.bat。

仅运行服务端时使用 start-server.bat，独立监听本机频道 7001、游戏 10019；无需选择或安装客户端。init-config.bat 可用于提前生成服务端配置。默认相对路径以本程序目录为根。

当前匹配启动器和业务入口只支持已验收的本机地址，未宣称已适配远端。客户端启动器要求管理员权限，与服务端运行分开处理。

通过一键启动进入游戏后，退出游戏会自动保存并关闭本次服务端，等待关闭完成即可再次启动。退出监视状态及失败原因见 runtime/game-session.json；也可手动运行 stop-server.bat 关闭服务端。独立 start-server.bat 启动的服务端不随游戏退出，前台运行时可按 Ctrl+C。启动锁 runtime/game-start.lock 自动删除；日志目录内的空 .lock 文件可以保留，服务端退出会释放其占用，不需要手动删除。Release 不附带抓包入口和抓包查看工具，不打开抓包窗口。诊断日志在 `runtime/logs`，就绪记录在 `runtime/next-ready.json`，玩家数据由配置的 MySQL 逻辑库保存。

一键启动会先关闭所选客户端目录内的残留游戏和辅助进程，再正常关闭占用 127.0.0.1 的 7001、10019 端口的旧 Serve100 服务端（包括旧发布目录）。关闭前核对完整路径、PID、启动时间以及服务端就绪记录；等待服务端保存退出，不强杀服务端。无法确认归属的占用程序会报错提示，其他客户端目录和其他监听地址的实例保持运行。

一键启动会在客户端资源就绪后自动加载测试插件，两项功能初始关闭。单独按 Insert 开关当前及后续房间的敌怪秒杀；单独按反引号（Esc 下方、数字1左侧）开关城镇 ×5、副本 ×3 移速，再按恢复。按住、后台或带 Ctrl/Shift/Alt/Win 不重复切换。插件位于 Plugins/QuickTest100，日志在该目录的 Logs 及 releases/bundled；加载失败会报错，退出游戏后重试。

新服空库运行 `prepare-database.bat`，将返回的 `DatabaseId` 写入 `config/local.json`，然后运行 `initialize-database.bat`。初始化创建 `local` 账号和 **1,000,000 点券（CERA）**，角色列表为空。初始化完成后，按迁移计划完成备份和激活验收再启动。已有存档使用旧档导入流程，初始化命令会拒绝已导入、非空或已激活的目标。

本发布包首次生成的 config/local.json 默认授权本地账号 local 使用 GM。在游戏中按 Enter，输入 `//item 物品ID [数量]` 发物品、`//quest 任务ID` 接任务、`//questclear2 任务ID` 标记任务完成（不补发奖励），或 `//kill` 清除当前房间怪物。物品和任务命令要求城镇就绪，清怪要求已进入副本房间。未知或不支持的内容仍会拒绝，成功效果沿正常存档和通知流程生效。聊天框打开后松开回车，再次按回车提交；此发布包包含开框按键的松键保护。

关闭 GM 时将 config/local.json 中 Gameplay.GmAccounts 改为 `[]`，重启两端。已有配置不会被一键启动覆盖；从旧包迁移配置时，需要手动加入 `"GmAccounts": ["local"]` 才能授权。客户端聊天桥接以当前服务端实际生效权限为准，真正的命令授权仍在服务端。

当前没有--help/--version；普通运行只验证自己的配置和必要资源，不调用固定客户端研究预检。正常停服后备份数据，不只复制单个EXE，不要混入配套清单以外的profile、玩家数据库或完整抓包。

顶层许可PENDING，保留第三方许可。实际玩法与UI范围以各项收据为准，生成程序不代表全部玩法已完成。

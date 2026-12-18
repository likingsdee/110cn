# 构建与分发程序

Git源码分发包含代码、文档、入口和三个配套资源，不包含Script.pvf。PUBLISH.bat另生成Windows x64自包含Host程序目录，目标Windows机器无需.NET Runtime，但构建机器需SDK、NuGet访问和 Zig 0.16.0，并需要本地已补齐匹配PVF。顶层许可待定，当前输出仅为待发布候选。

```powershell
.\构建Release.bat
# 自动化调用（不暂停窗口）：
.\Tool\Commands\PUBLISH.bat
```

一键入口经 `Tool/Build-Release.ps1` 冻结当前源码（包含未提交的源码修改），复用 `Publish-Original.ps1` 在独立 Git worktree 构建。默认输出 `dist/Server100-win-x64-时间戳/`、同名 `.zip` 和 `.zip.sha256`；`-Output 'dist/自定义名称'` 可指定仓库 dist 内尚不存在的目录。已有目录或归档拒绝覆盖，失败不替换旧发布包。成功/失败日志和源码快照留在 `Work/ReleaseBuilds/<id>/`，临时检出在结束时移除。不会覆盖 `Server/artifacts`，不启动或停止现有游戏及服务端，也不执行开发测试。

发布包包含独立服务端、自包含的成对客户端启动器与资源兼容工具、试用版 `LauncherUI` 以及“一键启动.bat”和“!启动登录器.bat”；不包含游戏客户端、抓包入口或抓包查看工具。`LauncherUI` 只负责本地单机界面、客户端目录选择、现有 `Start-Game.ps1` 编排；发布包在线更新检测及下载安装已停用；原生 `DNF100Launcher.exe` 与 `DNF100ResourceLauncher.exe` 仍必须成对使用。启动器先编译，实际 EXE 的 SHA256 编入资源兼容工具，两个工具均无需目标机器安装 .NET。它复用本地 `Server/Data/Pvf/Script.pvf` 及三个 Git 配套资源；个人配置、运行数据和抓包不进入源码快照或发布包。当前源码未提交时，发布清单保留 `SourceDirty` 与实际源码摘要，不能只用 HEAD 当作完整产物身份。

发布包同时从冻结源码编译测试插件，放入 `Plugins/QuickTest100/releases/bundled`，自包含加载器随包分发。`Tool/Publish-QuickTest.ps1` 只构建、打包和校验文件，不执行开发测试。Zig 按 `-PluginCompiler` / `QUICKTEST100_COMPILER`、插件 Work/Toolchain、最近通过的插件构建记录、PATH 顺序寻找；隔离构建前解析为完整路径传给发布脚本，不复制工具链。插件 manifest Schema 2 标记 `QuickTestSelfContained`，枚举并校验整个托管/原生运行文件集；已有五文件 Schema 1 运行包继续可用。

一键启动先校验插件包和匹配客户端，资源就绪后复用 `ClientTools/QuickTest-Plugin.ps1` 按本次 PID、启动时间、客户端路径自动加载；初始秒杀与移速均关闭。发布 local.example.json 默认仅授权 `local` 账号的 GM。Host 就绪记录的 LocalGmCommands 来自实际生效的服务端权限；启动脚本核对就绪身份后才写入客户端桥接开关，不在脚本里另行推导配置优先级。现存 local.json 保持原值，关闭权限后重启两端即可关闭桥接。命令范围与保存合同见 [GM 模块](Modules/Gm.md)。

分发时提供完整ZIP，不能只拿EXE；config/local.json和runtime不会从源码运行目录复制。当前本地发布工具仍先核对清单列出的四个运行输入，再随Data目录复制到发布输出，包含用户自行提供的Script.pvf；`IncludedInGit=false` 只限定Git跟踪，不改变本地程序包复制行为。按输出README使用“一键启动.bat”启动两端，或使用start-server.bat、stop-server.bat独立启停服务端。

首次一键启动选择含 DNF.exe 的完整客户端目录，静态兼容检查通过后原子保存 config/client.local.json；路径失效重新选择，`-SelectClient` 主动更换，`-ClientDirectory` 显式指定，`-CheckOnly` 只检查和保存目录。正式启动先核对身份并关闭所选客户端目录的残留进程，正常关闭本包上次服务端及占用所需本地端口的已核对旧 Serve100 服务端，再探测端口可用性；未知占用不自动结束。等待新进程、启动时间、RunId、Host 路径/哈希和端口就绪匹配后，要求就绪记录的 NativePartyNotices 为布尔 true，并将该实际值写入启动桥的 client.nativePartyNotices，再调用配套客户端工具。缺失、false 或非布尔值均在启动游戏前拒绝。客户端 UAC 取消或启动失败保留服务端供重试。Release 不打开抓包窗口，服务端内建诊断日志继续记录。真实客户端界面与游戏流程由用户验收。

每次服务端启动的 stdout/stderr 独立保存到 `runtime/logs/startup/<RunId>/server.stdout.log` 和 `server.stderr.log`；Host 在配置读取或初始化早期退出时也保留输出，失败及超时信息列出该次绝对日志目录。启动脚本退出后，已启动的 Host 继续写入自己的日志文件。

发布启动按实际 IPv4 回环绑定核对端口。其他程序的 IPv6-only `::` 监听可以与 `127.0.0.1` 同端口共存，不作为需要关闭的旧服务端；真正阻塞 IPv4 的双栈监听仍由绑定检查拒绝，并报告占用信息，不自动关闭未知程序。

本地程序包与 `git archive` 源码ZIP的资源范围不同：后者不含PVF，运行或发布前按[Setup](Setup.md)自行提供并校验。此前四资源交接包属于历史范围，本次Git调整未更改那些包。

源码配置以 Server 为根，程序包配置以发布目录为根。发布配置使用自己的 Data/channel_info.etc 与 Data/Pvf。运行 `init-config.bat` 生成本机模板，再填写 MySQL 8.4 实例、schema 和逻辑库 ID。维护和运行连接由各自的环境变量提供。程序机器可独立运行服务端。个人 local.json、连接凭据、玩家数据和备份留在授权本机目录。数据库准备入口见[发布说明](PublishedReadme.md)。

发布后先在独立目录验证实际启动、停止、数据库和端口，再配置匹配客户端验UI。当前程序没有--help/--version快捷运行入口；运行方法由README说明，使用已有--root/--request-stop等参数。其他平台未做本轮运行验收。

一键启动在资源就绪后按本次游戏 PID、启动时间及完整路径建立隐藏退出监视，再加载插件。游戏退出后，监视器经启动锁串行核对原服务端 RunId、PID、启动时间及路径，沿正常停服入口等待保存和日志排空；服务端被替换或已退出时，旧监视器自行退出，不向新会话发送关闭请求。监视状态及失败原因记录在 `runtime/game-session.json`；独立 `start-server.bat` 不绑定游戏生命周期。`runtime/game-start.lock` 通过持有句柄的 DeleteOnClose 在成功、失败及进程退出时删除；日志 `.retention/*.lock` 保留为空占位文件，停服释放句柄即可重新使用，不按文件存在判定占用。

启动编排专项可从仓库根使用 Windows PowerShell 5.1 执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Tool\Test-ReleaseStartup.ps1`。该测试使用独立合成客户端文件和服务端进程，覆盖选择与取消、目录复用、并发启动拒绝、旧就绪记录拒绝、游戏退出后的自动停服与再次启动、旧监视器回收、进程身份拒绝及启动失败，不启动真实游戏。发布后的真实工具另运行 `ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe --self-test`；`一键启动.bat -CheckOnly` 可核对真实客户端兼容性，但不代表游戏界面已验收。

发布目录保留第三方许可和依赖metadata；源码来源/整仓许可状态见LICENSE_STATUS与THIRD_PARTY_NOTICES。PUBLISH成功不等于已推送、部署、UI通过或授权完成。正式发布应附实际被测提交与DLL哈希，源码后续变化重新生成测试身份。

启动记录采用同目录临时文件和原子替换。读取程序未共享删除权限时，Windows错误32、33或1175可在2秒内重试；持续占用、只读或其他失败保留原记录并报告具体路径与错误码，不通过删掉原文件再写入来规避。Tool/Test-ReleaseJson.ps1在Windows PowerShell 5.1下验证真实读取占用解除、限时失败、原文保留及临时清理。

退出监视从已核对身份并保留句柄的游戏进程读取退出码，随会话记录GameExit.ExitCode、Hex和ObservedUtc保存；退出码是诊断依据，不能单独证明退出原因。

发布ZIP统一使用正斜杠作为目录分隔符。
该规则与release-manifest.json中的Path一致。
Windows PowerShell 5.1可运行Tool/Test-ReleaseArchive.ps1验证。
验证覆盖中文路径、完整内容及已有归档保护。

# 放在客户端目录的启动工具

将本目录的START_CLIENT.bat、INIT_CLIENT_CONFIG.bat、Start-Client.ps1、Resource-Launcher.ps1、QuickTest-Plugin.ps1与client-launch.example.json复制到完整客户端根目录，即DNF.exe旁边。使用仓库一键启动时不需要复制这些脚本。仓库自带 [DNF100Launcher](Launcher/README.md)、[ResourceCompatibility](ResourceCompatibility/README.md) 和试用版 [LauncherUI](LauncherUI/README.md) 的完整源码，工具需要 Windows x64 .NET 10 运行时；二进制由本机编译，不随Git提供。

## 首次编译与安装

安装 .NET 10 SDK 后，从仓库根执行：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<完整客户端目录>'
```

入口先编译启动器，再把实际启动器 SHA256 编译进资源兼容工具，执行自测并生成完整文件哈希清单。安装到客户端 `LocalTools/SourceBuilds/<BuildId>` 后原子更新 `LocalTools/source-tools.local.json`；启动入口优先选择该清单中的成对工具，校验全部文件，拒绝缺失、修改或混用版本。客户端 EXE、资源与本机配置保持原文件。安装前须关闭该客户端；入口不会启动游戏或结束已有进程。省略 `-ClientDirectory` 时仅生成 `Work/ClientToolsBuild/<BuildId>/candidate`。

旧工具包及旧配置保留；已有当前指针时备份为 `source-tools.previous.local.json`。回滚时关闭该客户端，将备份指针复制回当前指针。无源码构建指针时仍识别已匹配的 `LocalTools/DNF100Launcher.exe` 与 `LocalTools/ResourceCompatibility/sound-v1` 固定旧包。手工 `dotnet publish` 的产物须通过统一入口形成完整清单后才可用于正常启动。

## 独立客户端启动

直接双击START_CLIENT.bat即可；首次运行会自动生成仅供本机的client-launch.local.json，已有配置不会覆盖。默认启动器路径为LocalTools/DNF100Launcher.exe；若使用其他路径，修改配置中的Launcher。INIT_CLIENT_CONFIG.bat仅供需要提前编辑配置时使用，不是启动前置步骤。按顺序：

1. 在服务端机器运行服务端Tool/Commands/START_SERVER.bat，等FoundationReady。
2. 在客户端目录运行START_CLIENT.bat。

客户端工具不启动或停止服务端，不读取服务端源码、数据库或PVF。正常启动会只读核对本机频道监听Host及其就绪收据，并在客户端client-start目录写入配套启动器配置，使用--server-verified跳过旧控制器。两次7001监听核对都仅计入回环地址及通配地址；其他程序仅监听其他地址的同号端口时不参与本机Host身份判断。

独立客户端入口和仓库的一键启动均通过资源兼容工具委托上述匹配启动器。工具仅追踪本次新启动的匹配DNF后代，在原生入口签名匹配时将ImagePacks2、Music和SoundPacks相对路径补为固定客户端绝对路径，避免工作目录变化后贴图重开失败，以及进出副本、回城或换房时音乐文件打开失败。音乐兼容核对fmodex64.dll完整路径和固定SHA256，覆盖ANSI与Unicode打开入口，保留原调用参数、实时IAT和LastError。贴图、音乐与音效兼容均安装后才报告启动就绪，不修改资源或客户端磁盘文件。已有本项目游戏进程时拒绝附加，需先关闭游戏再从正常入口启动。启动成功只证明资源兼容安装完成，游戏内贴图、音乐切换与音效仍由用户验收。

当前外部兼容启动器固定支持本机127.0.0.1:7001/10019；不能只改IP就声称已支持云端或局域网。远端部署需要另行实现并验证启动器地址、频道地址通知及相关服务端入口。当前分开启动的本机流程可独立使用。

源码构建的启动器哈希由工具包清单登记，并编译进配套资源兼容工具；固定旧启动器SHA256为82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31。要求97,925,648字节版本DNF.exe及其完整配套文件。客户端自身版本检查在客户端执行，服务端启动不检查这些文件。启动器要求管理员权限；取消权限提示就不会启动游戏，服务端继续运行。

排查时在客户端终端执行：

```powershell
.\START_CLIENT.bat -CheckOnly
```

此命令只核对客户端配置、启动器、资源兼容四件套和三个匹配客户端文件的哈希，生成兼容配置，不启动游戏，不运行启动器，也不请求管理员权限。它不能证明游戏UI已进入。-PrepareOnly检查文件存在及两项启动工具版本并写兼容配置，不执行三个客户端文件的哈希检查。

兼容启动器日志在client-start/runtime/logs/client-launcher-latest.log；资源修复日志为同目录的texture-path-latest.log，成功分别记录NPK_ABSOLUTE_PATH_READY和MUSIC_ABSOLUTE_PATH_READY，写明PID和资源根目录；新增SOUND_ABSOLUTE_PATH_READY记录三个音效入口安装；最终RESOURCE_STARTUP_READY要求三项均完成。修复前已读取失败的音效元数据需重启客户端才能重建。一键启动的日志位于Server/runtime/client-launch/runtime/logs。包装脚本的连接或权限错误见终端及client-start/runtime/logs/start-client.log。直接双击失败时保留窗口；在终端带参数运行时返回非零退出码。

服务端Git仓库不提供PVF，运行前按[Setup](../Docs/Setup.md)自行提供匹配的原始Script.pvf作为本地只读输入并校验，两边仍应保持版本匹配；此工具没有两端整份PVF的联网哈希校验。本地PVF、客户端文件、LocalTools二进制、client-launch.local.json和client-start输出不提交公开仓库。

## 本地秒杀与移速测试插件

插件源码现由主仓库的 [Plugins/QuickTest100](../Plugins/QuickTest100/README.md) 统一管理；构建入口和编译器配置见该目录说明。源码目录与下面的本机运行包分别保存。

可选插件包放在服务端根目录的 `runtime/plugins/QuickTest100`，`current.json` 选择 `releases` 下的版本目录。每个版本包含原生 DLL、QuickTestLoader 四件套及记录五个文件 SHA256 的 `manifest.json`。这些本机二进制及日志不加入公开源码包。

服务端一键启动发现该插件包后，在客户端贴图、音乐修复就绪后自动加载。独立客户端入口可在 `client-launch.local.json` 增加 `QuickTestDirectory`，值为本机插件根目录的绝对路径；未配置时保持独立启动行为。`-CheckOnly` 与 `-PrepareOnly` 不加载插件。

插件自动加载后两项功能默认关闭：单独按 `Insert（Ins）` 切换当前及后续房间秒杀；单独按反引号键（键盘 Esc 下方、数字 1 左侧的键）切换移速，城镇 ×10、副本 ×3，再按恢复。原 `Ctrl+Home` 不再控制移速；按住不重复切换，游戏不在前台时不触发。

共享脚本 [QuickTest-Plugin.ps1](QuickTest-Plugin.ps1) 只选择本次资源启动记录中路径、PID、精确启动时间一致的游戏。加载器从服务端版本目录直接加载 DLL，不复制到客户端；重复加载、版本不匹配或身份变化均拒绝。自动加载器完成后退出，不保留后台轮询进程。插件失败会保留已经启动的游戏和服务端、返回非零启动结果，并记录错误；修复后重新启动客户端，不在同一进程盲目重试。

插件根目录 `Logs/autostart-*.json` 记录加载状态，版本目录的 `Logs/quicktest-loader-*.log` 记录原生安装返回码，`quicktest100-<PID>.log` 持续记录开关、场景倍率和错误。自动加载成功只证明插件安装完成，秒杀及移动效果由用户在游戏内验收。

双击服务端 [Tool/Commands/QUICKTEST_LOG.bat](../Tool/Commands/QUICKTEST_LOG.bat) 可实时查看当前游戏的插件日志。入口按自动加载记录核对游戏路径、PID 和启动时间；关闭窗口或按 Ctrl+C 只停止查看，不关闭插件。启动失败时查看上述 `autostart-*.json` 中的错误。

匹配的诊断版插件还在同一日志中记录 `[音频]` 状态变化，包括主窗口前后台、场景、配置音量和原生音频状态。复现失声时可直接分析该文件；这些只读诊断记录不代表声音故障已修复。

剧情视频路径由配套启动器独立固定：仅在原生视频读取器的 CreateFileW 调用处，将相对 `Video/` 或 `Video\` 路径补为本次客户端目录下的绝对路径，避免工作目录变化导致打开失败。其他路径原样交给原生函数，视频封装、解码器、播放状态、按键和结算不改；不修改客户端或视频磁盘文件。该安装由启动器单独负责，外层资源兼容模式也不重复安装。`VIDEO_ABSOLUTE_PATH_READY` 只证明入口安装成功，完整CG播放仍需游戏内验收。

独立客户端入口写入完整原生队伍配置，并只读核对7001端口实际监听进程的路径、创建时间、Host摘要及其`runtime/next-ready.json`，随后把该收据绝对路径交给启动器复验，不复制旧收据、不启动或停止服务端。普通服务端入口带有`--root`时自动定位；手动省略该参数时，可在`client-launch.local.json`填写绝对`ServerRoot`。`-PrepareOnly`／`-CheckOnly`仍不读取服务端或启动游戏。

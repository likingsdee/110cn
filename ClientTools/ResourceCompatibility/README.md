# 客户端资源路径兼容

新发现的辅助进程若已退出，不再查询其可能已被 Windows 丢弃的完整路径；查询期间失败时，须由持有句柄复核同一 PID、创建时间及正式退出，才能忽略该候选。存活进程查询失败仍保留原错误，未验证的已退出进程不成为归属祖先。配套启动器检查后台发送线程时同样仅跳过句柄确认已退出的线程；线程消失则在任何协议写入前延后安装，存活线程的权限、栈或上下文错误继续报错。

## 100级经验读取

`ExperienceCompatibility` 恢复固定启动器替换的两个原生 U64 经验读取调用（RVA `374A40E`、`33FB3EB`，目标 `4FB40F0`），与服务端100级累计经验及对应角色状态包配套。固定启动器完成标记、两个入口完整签名、原生读取函数、关联stub及其分配归属全部通过后，才暂停本次启动的匹配客户端并恢复调用。写入失败回滚两个入口和页面权限；无法证明回滚成功时沿用归属核对后的停止策略。

外部资源模式下，启动器完成全部必要安装后原子发布 `runtime/logs/launcher-startup-ready.json`。资源工具核对启动器与客户端各自的 PID、创建时间及客户端完整路径后，才开始经验入口的严格验证；旧记录、PID 重用和其他客户端的记录不能提前触发验证。任务导航的原生标记只证明安装顺序，不能单独证明启动器已完成。资源工具最多等待 60 秒发现本次启动的客户端，从首次发现起再等待最多 135 秒，覆盖原生安装的 120 秒及交接和窗口稳定检查。后续发现的子进程不会刷新截止时间。云登录器和脚本入口最多等待资源工具 210 秒，成功就绪时立即返回。收到交接后的签名和权限异常继续报错。

自动自测覆盖入口、权限、分配绑定和失败回滚，不附加游戏。证据来自匹配映像原始字节与汇编；REA/Ghidra因本机运行环境不满足未成功，不能声称已有Ghidra结果。100级经验显示、升级与重连由用户游戏内验收（NOT_OBSERVED）。

本模块将本工作区原 `ClientCompatibility/TexturePaths100` 中已使用的贴图、音乐兼容源码纳入 S9A1，并增加 SoundPacks 音效兼容。历史目录保留，不同步。沿用仓库的[来源与第三方通知](../../THIRD_PARTY_NOTICES.md)，此迁入不赋予额外许可。

当前资源启动入口在创建客户端之前验证根目录的 `Music`。若存在备用工作目录 `AntiCheatExpert/InGame/x64`，在其中创建或复验指向同一源目录的 `Music` 目录联接。联接持久保留，源音乐随资源更新实时可见。源目录、父路径和已有目标会先检查，发生冲突时保留原文件并报告具体路径。日志 `MUSIC_PATH_VERIFIED` 记录来源和模式，`MUSIC_PATH_ERROR` 记录失败阶段、路径、异常和 HRESULT。按 PID 输出的 `MUSIC_ABSOLUTE_PATH_READY` 沿用现有日志接口。此入口不再执行旧 FMOD 音乐代码分配流程。

客户端工作目录可被配套组件改到 `AntiCheatExpert/InGame/x64`。旧工具覆盖 ImagePacks2 与 Music，但音效管理器仍保留相对 SoundPacks 归档名；重新打开归档或读取音效时会找错目录。新工具分别覆盖音效目录初始化、归档 CreateFileW 和 CRT 宽字符 fopen 调用，使用固定客户端绝对前缀。仅 SoundPacks 相对前缀会被补全，绝对路径及其他资源路径直接委托原函数。原参数、调用约定、解码、音量及前后台静音逻辑均保留。

客户端 SHA256 固定在 Program.cs；代理启动器 SHA256 由项目的 DelegateLauncherSHA256 编译属性登记，FMOD 固定在 MusicAbsolutePathCompatibility.cs。目标为固定 C1 客户端，音效三个调用 RVA 为 `3A7DF79`、`51B3A09`、`5066C8B`。去保护 AF 映像的同地址原字节、目标函数及存活 C1 快照交叉核对；这不是对任意同名客户端的支持。三个原调用及目标函数签名完整匹配后，暂停本次启动的已归属客户端并安装。失败按逆序回滚；无法证明完整恢复时不恢复未知入口执行，复核路径、PID 和创建时间后关闭该目标；关闭失败保持暂停并返回错误。

源码中的 stub 由三个 Python 生成器生成，注释记录统一为 UTF-8/LF 的生成器 SHA256。根目录最多 512 个 UTF-16 单元；路径缓冲最多 1023 个单元，越界回到原函数处理。编译和运行不依赖 Python；重新生成需要 keystone-engine 0.9.2，已有机器码测试使用 Python 标准库与 Windows x64 API。

普通使用从仓库根成对构建并安装：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<完整客户端目录>'
```

入口先编译 [DNF100Launcher](../Launcher/README.md)，将实际 EXE 的 SHA256 通过 `DelegateLauncherSHA256` 编译属性写入本工具，再执行 `--self-test` 并生成完整文件清单。省略客户端目录时仅构建候选，不部署。单独编译本项目未指定该属性时沿用旧启动器固定哈希；这种候选不能任意搭配重新编译的启动器。

在统一入口输出的候选上验证机器码，报告写入本机 `Work`：

```powershell
& '<候选目录>/ResourceCompatibility/DNF100ResourceLauncher.exe' --self-test
python ClientTools/ResourceCompatibility/Test-NpkAbsolutePath.py
python ClientTools/ResourceCompatibility/Test-MusicAbsolutePath.py --report Work/AudioSfx/music-wrapper-tests.json
python ClientTools/ResourceCompatibility/Test-SoundAbsolutePath.py --report Work/AudioSfx/sound-wrapper-tests.json
```

统一入口将完整候选安装到客户端 `LocalTools/SourceBuilds/<BuildId>`，核对文件清单后原子更新 `LocalTools/source-tools.local.json`。此前版本保留，旧指针备份为 `source-tools.previous.local.json`；回滚时关闭本客户端，将备份指针恢复到当前指针。由[共享选择脚本](../Resource-Launcher.ps1)校验清单并选取成对工具；固定旧包仍支持 `LocalTools/DNF100Launcher.exe` 与 `LocalTools/ResourceCompatibility/sound-v1`。正常启动入口要求贴图、音乐、音效兼容及原生64位经验读取恢复均完成后才报告 RESOURCE_STARTUP_READY；此标记证明安装，不能代替游戏内验收。

工具只跟踪本次代理新建的匹配客户端，不附加已有游戏。首次音效索引读取失败可能留下缺失元数据，改路径不会重新生成这些条目，部署后须从正常入口重新启动一次。即使是新进程，签名轮询也不等于证明赶上全部首次加载；用户仍需验收菜单、攻击、技能音效、切回前台及副本回城音乐。音效不恢复时保留 texture-path-latest.log 和插件只读音频诊断，继续核对初始化时序，不直接调用未知重初始化函数。

音效兼容的既有分析使用匹配文件原始字节、Capstone、运行时只读状态和文件打开夹具交叉核对；当时 REA/Ghidra provider 因 JDK/运行环境不满足未成功，不能视为已有 Ghidra 分析结果。原始证据保存在仓库外，不随源码交付。自动测试不访问游戏或玩家库；客户端声音验收仍需用户完成，未观察时为 NOT_OBSERVED。

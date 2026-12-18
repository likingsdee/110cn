# 独立测试插件加载器

本工具只加载 `DNF100QuickTest.dll`，默认客户端目录为加载器所在目录；使用其他客户端位置时显式传入 `--client-dir <绝对目录>`。源码随 S9A1 主仓库管理，正常构建和隔离验证使用 [BUILD.ps1](../BUILD.ps1)，见 [插件说明](../README.md)。S9A1 启动入口可自动调用，用户负责单独 Ins 和反引号的游戏内验收。加载器自身不启动游戏、不修改固定启动器，也不连接服务端或读取玩家数据。

需要 Windows x64 和 .NET 10 普通运行时。将构建输出中的 EXE、DLL、deps/runtimeconfig JSON 一起保存；测试插件 DLL 可以与 EXE 同目录，也可使用 `--dll` 指定绝对路径。开发布局还支持 EXE 所在目录的 `../artifacts/DNF100QuickTest.dll`。

```powershell
# 从 S9A1 仓库根目录取得最近一次验证通过的本机输出。
$pluginRunDir = (Get-Content -LiteralPath '.\Plugins\QuickTest100\Work\latest-verified.txt' -Raw).Trim()
$pluginLoader = Join-Path $pluginRunDir 'Loader\QuickTestLoader.exe'
$pluginDll = Join-Path $pluginRunDir 'DNF100QuickTest.dll'

# 仅检查本地 DLL、必要导出、参数与客户端文件；不接触进程、不复制文件
& $pluginLoader --verify-only --dll $pluginDll --client-dir '<匹配100客户端绝对目录>'

# 纯 PE 合成向量自测；不接触进程、不读写文件
& $pluginLoader --self-test

# 在当前自有测试进程执行标准 DLL 加载；不搜索 DNF，不调用安装导出
& $pluginLoader --remote-load-self-test $pluginDll

# 创建自有隐藏窗口进程，验证由原有消息线程跨进程加载，错误映像被拒绝
& $pluginLoader --window-load-self-test $pluginDll

# 用户启动对应游戏、进入就绪状态后，明确运行加载
& $pluginLoader --client-dir '<匹配100客户端绝对目录>' --dll $pluginDll
```

加载前校验 `DNF.exe` SHA256 固定为 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`，只允许指定完整路径上的唯一 DNF 进程。记录并反复核对 PID、进程创建时间、完整路径和文件 hash。DLL 必须为 PE32+ x64 DLL，四个导出必须是可执行节内的直接导出：`InstallCompanion100`、`CompanionStatus100`、`QuickTestStatus100`、`QuickTestMessageHook100`。

手动默认模式将 DLL 复制为客户端目录的 `DNF100QuickTest.dll`，相同 hash 的现有文件复用，不覆盖不同 hash。自动模式传入 `--in-place --dll <绝对路径>`，直接从服务端插件目录加载，不复制客户端文件；从验证到安装结束一直以只读共享句柄固定 DLL 并核对实际路径及 hash。更新或加载超时后应重启游戏；任意路径已有同名插件均拒绝再次安装。

自动入口同时传 `--pid <PID> --created-filetime <FILETIME>`，只打开这个精确进程并验证路径、启动时间和客户端 hash，失败不回退搜索。`--no-follow` 在安装及默认关闭状态均确认后返回，不常驻跟随日志；不传该参数时保持手动日志跟随。`--loader-options-self-test` 验证新参数、文件固定及独立测试进程的身份拒绝。

正常加载采用指定游戏主窗口线程的 `WH_GETMESSAGE`，不注册全局 hook。通过注册消息 `DNF100QuickTest.Install.v2` 发起一次安装，消息带目标 PID 与新随机 nonce。DLL 回调先固定模块，再调用安装入口，并以 CREATE_NEW 创建本次唯一的 40 字节版本 2 结果文件。加载器检查请求前结果文件不存在，核对结果长度、PID、nonce、模块基址、精确路径、映像大小和文件 hash；最终取消临时消息 hook，释放加载器本地 DLL 引用。游戏中的 DLL 保留至进程退出，确保已安装代码不因取消临时 hook 被卸载。

正常游戏路径不再创建远程加载或安装线程，不分配远程调用代码，也不修改系统入口。已有远程加载探针仅可在其自身测试进程使用。每个游戏进程只加载一次；已加载的模块拒绝复用，避免磁盘文件与内存版本不一致。安装失败后也需退出游戏重新进入就绪状态再加载。原三个状态/安装导出 ABI 为 `DWORD WINAPI(LPVOID)`，窗口入口为 `LRESULT CALLBACK(int,WPARAM,LPARAM)`；安装成功码为 `1`。窗口结果等待上限为 10 秒；超时仍取消临时 hook，并提示重启后再试。结果文件会保留供诊断。

手动跟随模式尾随 DLL 所在目录的 `quicktest100-<pid>.log` UTF-8 日志。Ins/反引号中文开关和场景倍率提示由原生插件在状态生效后记录。安装成功要求回调 Install、Companion、Quick 均为 1，证明安装成功且两功能初始关闭。Ctrl+C 只退出日志观察，不卸载 DLL；需要时按 Ins/反引号关闭对应功能或退出游戏。游戏进程退出后观察自动结束。日志截断后从头读取；保留完整行，等待尚未写完的 UTF-8 字符和半行。

退出码：`0` 成功；`2` 参数错误；`10–13` 本地布局/PE/客户端校验失败；`20–28` 进程、目标 DLL 或模块校验失败；`30` 远程线程未完成；`31` 原生安装返回失败；`90` 文件、权限、PE 或 Win32 异常。安装返回失败时日志包含原生返回码；工具不无限重试。

加载器项目为 [QuickTestLoader.csproj](QuickTestLoader.csproj)。[BUILD.ps1](../BUILD.ps1) 将输出与中间文件均放在插件本目录的独立 `Work/Verify-*` 目录，运行全部自测并保存逐命令预算记录，不部署 DLL。

代码验证不代表游戏内效果通过。用户验收包括：自动加载成功；Ins 开关与当前/后续房间怪物行为；反引号城镇 x10、副本 x3 与切换复原；重启和插件更新流程。

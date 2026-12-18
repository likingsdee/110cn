# 常见问题与反馈

| 问题 | 核对方式 |
| --- | --- |
| 找不到dotnet / net10.0不支持 | SDK不是仅Runtime；检查global.json与dotnet --list-sdks |
| 找不到Serve100.Host.dll或指定命令/文件 | 完整源码中的高级 Tool/Commands/START_SERVER会先编译；不要只复制一个BAT或从Server直接运行未编译输出 |
| 源码ZIP首次启动 | 安装Git/.NET10 SDK、完整下载包含Data的仓库；高级 Tool/Commands/START_SERVER自动快照与编译，已有仓库不会自动提交 |
| 提示本源码实例已运行 | 使用本目录STOP_SERVER正常停止；启动器不会覆盖在线DLL或结束其他实例 |
| Git无提交 / 源码身份不一致 | ZIP源码先init/add/commit，改源码后重新BUILD；旧报告不代替新提交 |
| 已有独立Git仓库，却提示inside another Git repository | 旧版启动脚本可能在中文路径及非UTF-8窗口中误读Git路径；更新Tool/Start-Source.ps1。新版按UTF-8读取，不需要删除.git或重装Git。确实位于外层仓库时，移至独立目录或自行按该仓库规则导入 |
| NuGet失败 | 看实际源/网络错误；依赖以csproj为准 |
| PVF/profile/频道脚本失败 | 运行CHECK_RESOURCES.bat核对配套四文件；恢复缺失或损坏文件，配置路径基于Next，不改哈希绕过损坏 |
| 客户端目录缺DLL或Launcher不匹配 | 在客户端目录核对自己的配套文件；这不是服务端启动条件 |
| Missing resource compatibility files | 客户端LocalTools缺少DNF100ResourceLauncher四件套；按[客户端工具说明](../ClientTools/README.md)完整补齐。编译服务端不会生成这项外部工具；不要重命名旧启动器或绕过版本校验 |
| 使用一个参数调用Wait时发生异常 | 旧客户端脚本掩盖了TCP连接错误；完整更新ClientTools脚本。新版显示目标频道地址与内层Socket错误，ConnectionRefused通常表示该地址没有服务端监听 |
| 服务端缺资源 | 配套文件已随仓库交付；完整恢复Next/Data目录，再运行CHECK_RESOURCES.bat；自定义路径按Setup核对 |
| 客户端权限提示被取消 | 匹配启动器要求管理员权限；取消则不启动客户端，服务端继续运行 |
| 端口占用 | 查本次PID/ready，正常停本实例；不强杀其他进程 |
| 客户端无法连接 | 服务端先FoundationReady；客户端只探测频道TCP端口，核对客户端自己的地址/版本 |
| 历史研究LAUNCH_CLIENT无法启动 | 该工具另核对本机PID/Host与固定输入，普通启动改用客户端目录START_CLIENT |
| 代码修改没有效果 | 重新构建Release；确认通过当前高级 Tool/Commands/START_SERVER运行，避免旧输出 |
| PRECHECK_INPUTS/full缺原始证据 | 这是冻结研究专项，普通BUILD/basic/启动不需要它 |
| 点击无变化但Sent出现 | 联查消费者、包序和实际UI；Sent不是客户端成功 |
| 快照末尾不完整/JSON损坏 | 正常停服后再抓，保留错误，不把损坏完整行当正常数据 |
| TShark缺失或接口错误 | 安装工具/驱动并选正确接口；应用帧记录不依赖TShark |
| 单个EXE无法运行 | 完整保留对应程序目录、DLL和原生依赖，见Distribution |

报告包含：源码提交/程序身份、平台、执行命令、复现步骤、预期与实际、实际错误文本、必要最小日志。真实资源及UI没执行时写NOT_RUN/NOT_OBSERVED。账号凭据、其他profile/密钥、玩家数据库和完整原始抓包保持私有，不粘贴配套解码配置内容。

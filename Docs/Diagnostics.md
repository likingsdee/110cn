# 客户端退出诊断与 AI 证据包

日常启动默认建立独立诊断会话，观察本项目客户端及匹配子进程的身份和退出。每次异常退出或无法解释的退出保留新的 incident 与诊断包；正常退出和统一关闭请求只记退出事实，不记成闪退。服务端或启动器先退出不会把客户端观察器立即停掉。

自动步骤完成的是证据收集和初步分类，没有调用远端 AI 服务。包内 `RootCause=UNKNOWN`；有 dump 时异常代码、模块和 RVA 也只是异常位置。AI 必须结合身份、完整性、时间线和缺口继续分析，不能把最后一包、最后一行、异常模块、退出码或服务端 Sent 当作根因或客户端成功。

## 每次事故的材料

```text
Server/runtime/diagnostics/sessions/<RunId>/session.json
Server/runtime/diagnostics/sessions/<RunId>/monitor.jsonl
Server/runtime/diagnostics/sessions/<RunId>/exit-<IncidentId>.json
Server/runtime/diagnostics/sessions/<RunId>/incidents/<IncidentId>/...
Server/runtime/diagnostics/sessions/<RunId>/bundles/<IncidentId>/
    AI-README.md
    summary.json
    manifest.json
    metadata-hashes.json
    session.json
    incident.json
    evidence/...
```

原始日志、事件 XML、CrashDNF*.cra 和 dump 保留原件；脚本不自动清理事故或覆盖已有包。包失败时保留完整 incident，并在 incident 旁写独立 `*.bundle-error-<随机号>.txt`，已创建的包也写错误文本。磁盘满或无写权限可能连错误文件也无法创建，此时标准错误仍报告失败。

统一关闭遇到诊断监视器已经异常退出时，先核对本项目及旧记录中的进程身份均已结束，再把活动 `local-run.json` 原字节归档为旧会话的 `interrupted-local-run.json`，写独立 `stop-recovery.json`，成功后才移除活动回执，允许后续启动。恢复记录明确 `ObservationGap=true`、`Drained=false`；不把旧 Ready/Failed 状态改成 Stopped，不补造错过的退出事实，不重跑事故包。身份无法核实、进程仍存活、路径不匹配或归档/恢复记录写入失败时保留活动回执并报错；已有不同内容的归档不会覆盖。磁盘空间恢复后，可再次运行一键关闭或一键启动完成这一恢复。

`session.json` 记录本次 RunId、启动时间、客户端目录、服务端/启动器的 PID、完整路径和启动时间，以及 HostPath、BuildId、DLL SHA256 和各日志开始偏移。每份 `incident.json` 记录客户端进程身份、退出码、退出种类、原因、时间线、观察器健康、模块身份、新证据路径及缺口。不要只凭同名进程或 PID 关联；PID 可复用。

会话更新先写同目录临时文件，再原子替换 `session.json`；观察器以共享读写和删除的只读句柄读取一次完整快照，替换期间读到的是完整旧文档或完整新文档。读取后仍核对 RunId、项目根、服务端根和已绑定的客户端目录；无效 UTF-8、坏 JSON、身份变化和实际读取失败仍使观察失败，不吞错或循环重试。

包收集本次帧、服务端标准输出/错误、结构化服务端事件、客户端观察器、启动器和实时窗口日志；服务端同 RunId 的 `runtime/logs/server/<RunId>/run.json` 及同步 emergency 文件 `fatal-*.json` 也按白名单收集，核对内容 RunId，不扫描其他运行目录。启动器每次启动会重建日志，因此先在新 session 归档启动前旧日志，再记录新日志；归档在 manifest 标作 `PreviousRunArchive`，只能提供背景，不能当作本次原因。帧与 stdout/stderr 根据启动收据的字节偏移排除之前会话的数据。详见[完整帧说明](Capture.md)。

Windows Application 事件仅收集观察器按客户端 PID、完整路径和事故时间匹配的原始 XML；不导出整个 Application 日志。客户端 Crash.cra/dmp 仅使用本次会话新发现的材料；旧文件不自动归到当前事故。配置不原样收集，包只白名单导出身份和诊断设置；不读取 profile、密钥、玩家数据库或整个客户端目录。

客户端根部的 `BugTrace.log` 和 `LagLog.txt` 也属于明确白名单。BugTrace 可能报告 Time、Thread ID、ExceptionCode（如 `0xC0000005`）、ExceptionAddress、模块基址及栈，是有用的原生异常位置参考；LagLog 提供时延背景。观察器按本次启动基线和事故窗口保存副本，包保留原始字节、原始路径、窗口/偏移及 Association。编码未知时不强制 UTF-8、JSON 或换行解释；manifest 标作 `NativeTextReference`，`SnapshotBytesComplete` 说明副本字节是否完整保存，`OriginalSourceWindow` 保留基线、窗口、修改时间、来源变化、遗漏和 `CompleteWithinWindow`。原窗口变化或有缺口时 `Complete=false`，不能用完整副本掩盖窗口不完整。静态旧内容不能自动认作本次闪退或根因，报告的异常地址与模块也需要独立时间、进程和 dump/事件支持。没有 dump 仍可读取这些报告，但应保留 UNKNOWN 与具体证据缺口。

原生日志的原始来源还要通过路径检查：已存在的 `OriginalSourcePath` 及父目录链拒绝 reparse point，不能凭 `BugTrace.log`/`LagLog.txt` 的名字把文件链接目标打包。来源被拒绝时不复制该项快照，完整 incident 和原快照仍留在原处，manifest 记录拒绝及缺口。原文件已经删除时可保留先前保存的合规快照；`OriginalSourceRecheck.State=MissingOriginalNotRechecked` 明确说明原文件无法重新检查。`ExistsNoReparse` 仅说明检查时的路径元数据，不证明历史原文件内容与快照相同。

`OriginalSourceWindow` 区分请求结束偏移 `RequestedEndOffset` 与实际保存的 `EndOffset`，并保留 `ExcludedBaselinePrefixBytes`、`SessionBaselineLength`、`AppendVerification`、`ParserState`、`ParserOmittedBytes` 和 `SourceTimestampReliable`。正常追加前刻意排除的基线字节不算预算遗漏；`RewrittenExistingPath` 指相对基线改写，`SourceChanged` 指采集期间变化。旧版收据未提供的验证字段记为 `NOT_RECORDED` 或 null，不补造时间、编码或解析完整性。

## 手动生成与可搬运 dump

从仓库根运行，把示例占位符替换成实际文件和新的目录：

```powershell
.\Tool\New-DiagnosticBundle.ps1 `
  -SessionFile '<绝对路径>/runtime/diagnostics/sessions/<RunId>/session.json' `
  -IncidentFile '<绝对路径>/runtime/diagnostics/sessions/<RunId>/exit-<IncidentId>.json' `
  -OutputDirectory '<绝对路径>/runtime/diagnostics/sessions/<RunId>/bundles/<新的目录名>'
```

同一 incident 可手动生成新目录，但已有目录拒绝覆盖。Session 必须属于当前工具所在项目的 `ServerRoot/runtime/diagnostics/sessions/<RunId>`；输出只允许该服务端私有 `runtime/diagnostics`，拒绝父路径穿越和 reparse point。日志也只能来自该服务端 runtime，事件和分析 JSON 来自该 session。列出的原生 crash/dump 可以来自记录的客户端目录；dump 还可引用 `%LOCALAPPDATA%/CrashDumps` 或精确目标应用现有 WER 注册表配置的 DumpFolder。包只读这些目录设置，不扫描整个客户端或系统盘。

默认日志及非 dump 事故材料总预算 64 MiB，保留有界日志尾部；每个不超过 128 MiB 的完整小 dump 自动复制到事故包，单 dump 最大 2 GiB。dump 预算与日志预算独立，可用 `-LogBudgetBytes`、`-AutoCopyDumpBytes` 和 `-MaxDumpBytes` 调整。超限、无权限、缺文件、共享锁、来源变化和磁盘空间不足都写 manifest，不静默截断。包不会把部分 dump 记为完整。

自动保存的小 dump 已独立于 WER 原件，可避免系统 DumpCount 保留策略覆盖先前事故材料。更大的完整稳定 dump 默认引用原机文件：manifest 的 `SourcePath`、`SHA256`、长度与 `Status=Referenced` 明确标出来源，`ReferenceReason` 和 `RetentionRisk` 说明未复制原因与外部删除风险。`Portable=false` 表示把包搬到别处并不包含 dump；需要长期保留或交给另一个分析环境时添加 `-IncludeDump`，输出到新的包目录。复制前检查空间并预留 16 MiB 写元数据；空间不足时不启动部分复制，保留原件并记录引用和缺口。复制中失败产生的 `.partial` 明确标记不完整，不能拿它当完整 dump。核对 `Complete=true`、`Portable=true` 和 SHA256，再搬运新包。

## 状态、WER 与 dump 检查

观察器见[客户端诊断脚本](../Tool/Client-Diagnostics.ps1)；WER 设置由[Configure-CrashDumps](../Tool/Configure-CrashDumps.ps1)管理，已有 dump 由[Read-MiniDump](../Tool/Read-MiniDump.ps1)检查。以下操作不会启动客户端：

```powershell
.\Tool\Configure-CrashDumps.ps1 -Mode Status -Application DNF.exe,DNF100Launcher.exe
.\Tool\Read-MiniDump.ps1 -Path '<完整新 dump 的绝对路径>' -OutputPath '<私有分析输出.json>'
.\Tool\Configure-CrashDumps.ps1 -Mode Enable -Application DNF.exe,DNF100Launcher.exe `
  -ConfirmMachineChange -OwnerId '<本次唯一所有者标识>' `
  -BackupPath '<私有备份.json>' -DumpFolder '<已经存在的私有 dump 目录绝对路径>'
.\Tool\Configure-CrashDumps.ps1 -Mode Restore -ConfirmMachineChange `
  -OwnerId '<同一所有者标识>' -BackupPath '<同一私有备份.json>'
```

Status 默认只读。Enable/Restore 对指定应用的 HKLM LocalDumps 设置执行有所有者和备份的改动，需要相应权限及显式 `-ConfirmMachineChange`；`-RegistryView Registry64|Registry32` 指定视图，原值被改变时 Restore 会拒绝覆写别人的设置。日常诊断观察现有 WER，不自动更改整机设置。启用 WER 不保证所有退出都有 dump：正常退出、直接杀进程、客户端自己的异常处理、收集延迟、路径权限和系统策略都可能使 dump 缺失。Read-MiniDump 只解析已有 dump，不读取正在运行的客户端内存，不安装符号或调用调试器。缺少 dump、精确事件或匹配符号时，读取 `MissingEvidence`，按提示补证据；状态错误或 `CollectIncomplete=true` 不能写成“已经定位”。

dump 目录允许多个 `StreamType=0, DataSize=0, Rva=0` 的全零未使用槽位，读取器跳过这些槽位；[Microsoft 的流类型定义](https://learn.microsoft.com/en-us/windows/win32/api/minidumpapiset/ne-minidumpapiset-minidump_stream_type)将类型0列为保留的 `UnusedStream`。类型0带非零大小或 RVA、重复的其他流类型、越界描述符仍拒绝；4096项目录与8 MiB元数据读取预算保持不变。跳过空槽不补造缺失的系统架构、进程身份、符号或根因，原 dump 始终只读。

## AI 读取顺序与证据边界

1. `summary.json`：确认 RootCause、CollectIncomplete、进程身份、时间、BuildId、当前源码提交与实际 Host DLL 哈希。当前源码可能已经变动，不能把当前提交自动当作事故运行的源码；以启动时 BuildId/哈希为准。
2. `manifest.json`：逐项核对源路径、冻结文件长度、起止字节偏移、SHA256 范围、省略字节、读取错误和 SourceChanged。`metadata-hashes.json` 核对元数据文件完整性。
3. `incident.json` 和 `session.json`：确认父子进程、计划关闭标记、退出分类和观察器健康，再看精确匹配事件、dump 检查结果、Crash.cra 与 BugTrace/LagLog 的原始文本参考。`ReportedNativeExceptions` 是源日志报告的位置，须核对原始路径、时间窗、Association 与模块身份，旧报告不能当作新事故。
4. 本次服务端事件与帧、stdout/stderr、客户端观察器和启动器日志：沿完整时间线追请求与消费者；将 `PreviousRunArchive` 留作背景。
5. 输出“已观察事实、假设、反证、缺失证据、下一次验证步骤”，存在缺口时保留 UNKNOWN，不猜测根因。

日志以打开源文件时的长度为结束位置，流式读取并保持原字节。超过预算时从尾部选取并对齐下一个完整行，manifest 报告省略的前缀。JSONL 完整坏行保留且记录解析错误；末尾没有换行的字节保留并单独记录，不当成完整 JSON。独立 `.json` 文件按完整 JSON 文档验证，不要求末尾换行。大于 4 MiB 的单 JSON 行或独立文档保留原字节但明确跳过解析，避免无限内存消耗。源文件在收集期间发生长度或时间变化，标为 SourceChanged；源被截短或提前结束会保留 `.partial` 和失败状态。

完整磁盘快照仍不包含尚在进程队列、文件缓冲或此后追加的数据，正常 flush 也不保证断电持久性。原始帧、日志和 dump 可能包含账户或运行数据；留在忽略的 runtime 目录，分享前人工核对必要范围。诊断脚本不上传、不调用在线 AI、不修改游戏规则或数据。

## 独立合成验证

```powershell
.\Tool\Test-DiagnosticBundle.ps1
.\Tool\Test-ClientDiagnostics.ps1 -MiniDumpOnly
```

测试只在本仓库忽略的 `Work/DiagnosticBundleTests/<随机号>` 建合成日志、假 dump、假 DLL 和收据，使用 Windows PowerShell 5 子进程调用真实包脚本。覆盖两次事故不覆盖、精确偏移、坏完整 JSON、未完整中文尾部、日志预算、dump 引用/复制、共享锁/缺文件、secret 配置与数据库排除、父路径穿越和错误 sidecar；还验证原生日志窗口字段、真实文件链接来源拒绝与删除原来源后保留快照。文件链接用例需要本机创建符号链接的权限，未能创建会明确失败，不伪报已验证。它不读取玩家数据、真实客户端内存或 PVF，不启动游戏、Host，不证明实际闪退或 UI 行为。结果绑定两个脚本 SHA256，按[Testing](Testing.md)单独记录实际运行结果。

`Test-ClientDiagnostics -MiniDumpOnly` 在忽略的 `Work/ClientDiagnosticsTests` 中运行现有 dump 合成段，验证系统/异常/上下文、多个全零未使用槽、真实流重复、非空未使用槽、越界、缺架构及读取后原字节 SHA256。该选项不运行进程观察夹具；默认不带选项仍执行整个客户端诊断夹具，包含同一组 dump 回归。

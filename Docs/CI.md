# 平台模板与CI

本页维护Forgejo模板同步、工作流入口及runner前提；测试覆盖与实际结果口径仍以[Testing](Testing.md)为准。工作流文件存在、本地验证通过、远端CI运行和分支保护启用是不同事实。当前仓库尚无已核实的远端运行或runner可用性，远端CI为NOT_RUN；不能据此声称Linux测试已通过或自动审阅服务已接入。

## 模板唯一来源

| 文档模板 | Forgejo副本 |
| --- | --- |
| [PullRequest](Templates/PullRequest.md) | [PR模板](../.forgejo/PULL_REQUEST_TEMPLATE.md) |
| [FeatureTask](Templates/FeatureTask.md) | [功能Issue](../.forgejo/ISSUE_TEMPLATE/feature.md) |
| [BugReport](Templates/BugReport.md) | [缺陷Issue](../.forgejo/ISSUE_TEMPLATE/bug.md) |

只编辑文档模板，然后从仓库根同步和检查；工具生成Issue元数据、正文及按目标目录重算的相对链接：

```powershell
python Tool/Check-Templates.py --write
python Tool/Check-Templates.py
python Tool/Check-PublicSource.py --root .
```

[同步工具](../Tool/Check-Templates.py)比较完整生成结果，缺失文件、正文/元数据漂移或文档来源链接失效均返回非零。[公开扫描](../Tool/Check-PublicSource.py)已调用它，因此既有CHECK和Build-Source的Check流程都会执行；校验不会自动修改文件。模块合同和交接模板仍直接使用Docs/Templates中的版本。

## 可执行工作流

| 文件 | 触发与执行内容 | runner前提 |
| --- | --- | --- |
| [portable.yml](../.forgejo/workflows/portable.yml) | PR opened/synchronize/reopened；公开扫描与模板校验；Debug/Release构建及完整portable | codeberg-small标签、容器执行、网络访问；使用.NET10 noble SDK镜像并安装Python3 |
| [windows-basic.yml](../.forgejo/workflows/windows-basic.yml) | 手动workflow_dispatch；指定仓库/完整SHA；公开扫描与模板校验；Debug/Release构建及完整basic | 管理员输入真实Windows runner标签；Git、Python3.11+、兼容global.json的.NET10 SDK、系统PowerShell5.1 |

Linux沿用参考仓库ServerS5A9实际工作流的codeberg-small标签及.NET SDK镜像，未验证它们在本仓库的注册、容量或权限。两个配置各用独立检出，矩阵最多同时执行一个配置。SDK实际版本写入构建身份；镜像标签允许后续更新，复现时还需记录实际镜像digest，不把它描述为固定镜像构建。

PR工作流从head.repo.clone_url抓取head.sha，以detached HEAD核对完整SHA。事件与手动输入只通过环境变量传入shell，限制无凭据HTTPS URL与完整提交哈希，不将未受信任值拼进脚本，不使用pull_request_target或私有配置。新检出目录已存在就失败，避免复用旧DLL。当前检出不注入认证token，私有仓库需管理员另行落实最小权限认证后再运行。

Windows工作流没有预设虚构的windows-latest标签，也不自动运行未受信任PR。管理员在Actions的手动入口填写已注册且隔离的Windows runner标签、待测仓库HTTPS clone URL及完整SHA；测试PR时填写该PR的head.repo.clone_url和head.sha。先复查提交并确认runner隔离，手动执行仍须以该次真实结果为准。

runner使用一次性工作区或经核验的任务隔离机制，由runner生命周期负责成功、失败和超时后的子进程回收、文件句柄释放及工作区清理。独立目录只防止旧产物复用，不提供跨任务安全隔离或磁盘容量管理；未具备收尾机制的长期Windows宿主不作为本工作流的执行前提。Linux容器需允许安装Python的包管理操作，并能访问SDK镜像、仓库及NuGet；具体权限和环境仍在首次远端运行时核对。

每个job在日志输出套件结果、提交、源码摘要、BuildId、运行平台及实际程序集哈希；完整JSON报告在本次检出的Server/artifacts/test-results和test-runs下。未配置云端artifact上传/保留服务，不能宣称这些文件已上传或永久保存。构建失败或测试未生成报告时日志明确记录Report=NOT_RUN；job失败仍保留失败状态。15/20分钟job截止是runner停止边界，不能替代进程树内存、进程数或性能测量；需要专项预算时按Testing另验。

## 可信 Windows runner 的 MySQL 验收

在一次性 Windows runner 中检出已审阅的完整提交，安装兼容 `global.json` 的 .NET SDK，并准备仅回环监听的独立 MySQL 8.4 实例。预先创建专用控制 schema，并使用只获 `s9a1_test_` 前缀权限的测试账号。runner 在检出目录外保存受限 JSON 文件，包含 `database`、`serverUuid`、`connectionString`，连接字符串显式指定回环地址、端口和同名控制 schema。测试核对实际实例 UUID、版本、TLS 与授权，每个用例自行创建和回收随机测试 schema。

从已审阅且干净的检出根目录执行 [MySQL 验收脚本](../Tool/Test-MySqlStorage.ps1)：

```powershell
powershell.exe -NoProfile -NonInteractive -File .\Tool\Test-MySqlStorage.ps1 -ConfigPath $env:S9A1_MYSQL_TEST_CONFIG -ExpectedCommit $ReviewedCommit
```

脚本串行执行真实 MySQL 服务端定向回归与独立的合成 SQLite 导入回归，并核对服务端 JSON 报告与本次提交、配置及筛选范围。报告仍写入 `Server/artifacts/test-results` 和 `Server/artifacts/test-runs`，导入测试结果写入该次执行日志。当前验收入口覆盖合成输入，候选发布、恢复演练、匹配 PVF 和客户端验收各自登记结果。把该入口交给可信 runner 的独立作业，既有任意 PR 检出工作流使用无凭据环境。按作业生命周期回收实例、临时 schema 和凭据，远端执行状态以平台的实际结果为准。

## 远端接入与结果登记

管理员须将工作流放入目标Forgejo仓库，启用Actions，核实对应标签的在线runner及实例/runner版本对workflow_dispatch、矩阵、容器和forgejo上下文的支持。runner不可用时任务可能排队，不能写PASS；工作流的自动触发规则也不配置分支保护或独立评审。

交付材料分别登记本地命令/平台/结果与远端run链接、被测head SHA、配置和报告身份；未执行的Windows或LinuxCI填NOT_RUN，未观察客户端UI填NOT_OBSERVED。portable只证明其实际平台和覆盖，不替代本轮需要的Windows边界、外部兼容、客户端UI或性能验证。现有远端工作流选择完整套件不等于每次本地修复必须全量；本地回归范围按Testing的实际影响选择。

工作流语法与runner标签匹配依据[Forgejo Actions参考](https://forgejo.org/docs/latest/user/actions/reference/)，PR执行边界依据[Forgejo安全说明](https://forgejo.org/docs/latest/user/actions/security/)；SDK镜像所带PowerShell见[Microsoft说明](https://learn.microsoft.com/en-us/powershell/scripting/install/powershell-in-docker)。正式远端验收需结合目标实例版本与实际日志核对。

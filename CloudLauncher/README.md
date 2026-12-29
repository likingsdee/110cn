# 110CN 云服登录器

[登录器说明](UI110/README.md)介绍玩家使用的功能。[Linux 部署指南](Deployment110/README-110CN.md)说明账号、存档、证书、网关启动与客户端资源发布。服务端与客户端使用同版 PVF，已有玩家库沿用原连接和迁移流程。

## 从仓库根目录构建

使用 Windows 和 .NET 10 SDK。已有七张 PNG 素材时，直接将所在目录传给 `-ClientAssets`。如需从匹配客户端提取素材，可运行第一条命令。输出目录应使用新路径。

```powershell
.\CloudLauncher\UI110\Prepare-ClientAssets.ps1 -ClientDirectory $clientRoot
.\CloudLauncher\Build-110CN-Launcher.ps1 -ClientAssets .\CloudLauncher\UI110\artifacts\ClientAssets -OutputDirectory $newOutput
```

构建完整云服使用 [Build-110CN.ps1](Build-110CN.ps1)，显式传入匹配的 `-PvfPath`、`-ReconstructedDnfPath`、`-ClientAssets` 和 `-OutputDirectory`。在分发前检查目标服务器配置、证书和 [网关配置](Gateway/README.md)。不要将私钥、数据库配置或玩家存档放进登录器包。

## 目录与验证

- `UI110` 是桌面程序的入口，`Shared` 存放图标、更新事务、程序交接和凭据存储。更新清单与差分工具使用 `Updates` 下的协议定义。
- 110CN 仍使用 `s9a1-110cn-v1`。网关的兼容档案和各自的清单校验独立保留。移除旧窗口不会迁移玩家存档或更改登录器的本地设置位置。
- `Deployment110` 是 110CN 部署包的脚本来源。`Deployment` 保留共用运维工具，包括 [GM 入口](Deployment/GM-PUBLIC.md) 和 [日志维护](Deployment/RETENTION.md)。

在 Windows 运行以下命令检查差分更新、完整更新、程序下载和记住密码功能。进程交接验证使用独立的单文件验证项目。

```powershell
dotnet run --project CloudLauncher/Verification/Launcher.Verification.csproj -c Release
dotnet publish CloudLauncher/HandoffVerification/HandoffVerification.csproj -c Release -o $handoffOutput
& (Join-Path $handoffOutput 'HandoffVerification.exe')
```

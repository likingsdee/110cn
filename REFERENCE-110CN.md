# 110CN 群友参考包 · 2026.12.18-live.2

[完整包下载](https://github.com/likingsdee/110cn/releases/download/110cn-20261218-live2/110CN-20261218-live2-full.zip) · [发布页与 SHA-256](https://github.com/likingsdee/110cn/releases/tag/110cn-20261218-live2) · [源码分支](https://github.com/likingsdee/110cn/tree/share/110cn-20261218-live2)

请下载 Release 中的 **110CN-20261218-live2-full.zip**。GitHub 自动生成的 Source code 只包含源码，缺少本版 PVF、对应的 110 资源文件和编译产物。

## 包内目录

| 路径 | 用途 |
| --- | --- |
| `CloudServer110/game` | Linux x64 游戏服务，含 .NET 运行时、GM 网页、数据和配置模板 |
| `CloudServer110/game/Data/Pvf` | 完整的 Script.pvf 和配套的 110 版 sk.dat |
| `CloudServer110/gateway` | 账号网关、登录和更新接口 |
| `CloudServer110/tools/delta-builder` | 生成资源增量包的 Linux 工具 |
| `CloudServer110/README-110CN.md` | 数据库初始化、证书、网络与启动说明 |
| `Launcher110/DNF110CloudLauncher.exe` | Windows x64 登录器 1.2.6，自带运行时 |
| `Source` | 本次服务端、网关、登录器、工具与测试源码，附七张登录器 PNG |
| `Source/Tool/Private110` | 本服资源制作脚本及未央、单刷等调整说明 |

## 第一次使用

1. 将完整包解压到新目录。可先在解压目录运行 `sha256sum -c SHA256SUMS` 校验内容。只看代码可以直接打开 Source。
2. 将 CloudServer110 目录放到 Linux x64 主机。按目录内的 README-110CN.md 使用自己的空 MySQL 8.4 数据库和全新证书。使用 Bash 执行脚本。如果解压时丢失了执行权限，在 CloudServer110 目录运行 `chmod +x game/Serve100.Host gateway/HF100.CloudGateway tools/delta-builder/DeltaBuilder`。
3. 在登录器的服务器设置中填入自己网关的 HTTPS 地址与新证书的 SHA-256 指纹。示例默认地址为 `https://127.0.0.1:7443`，全零指纹是占位值。登录器使用独立的 DNF110ReferenceLauncher 设置目录。
4. 请自备相匹配的 110CN 64 位游戏客户端。先备份原文件，再同步本包的 Script.pvf。服务端使用本包 game/Data/Pvf 下成对的两个文件。源码目录内 100 版的 sk.dat 仅供原工程使用。
5. 如需启用客户端更新，使用 `publish-client-update.sh` 从自己的更新目录生成清单，目录中只放准备分发的客户端资源。请勿将 cloud.env、tls 或数据库放入更新目录。

## 重新编译

使用 Windows、PowerShell 7 和 .NET 10 SDK。在完整包根目录打开 PowerShell，选择新的输出目录并执行以下命令。

```powershell
./Source/CloudLauncher/Build-110CN.ps1 -PvfPath ./CloudServer110/game/Data/Pvf/Script.pvf -ClientAssets ./Source/CloudLauncher/UI110/ClientAssets -OutputDirectory ./Rebuilt
```

本版以服务端 `2ca1d01` 为基础，登录器 1.2.6 和素材构建入口来自 `97049ff`。为分享重新编译并使用独立的本地登录配置。资源版本为 `2026.12.18-live.2`，包含未央调整、武器兼容、奶职单刷和星辰百变自选等改动。使用本包已生成的完整 PVF 时无需重复运行修改脚本。

包内没有完整游戏客户端、本服数据库、玩家存档、正式服证书、SSH 凭据或线上连接配置。自行部署时请先在隔离环境验证。原项目的署名、许可状态及第三方说明见 Source 目录的 LICENSE_STATUS.md、THIRD_PARTY_NOTICES.md 和 Licenses。

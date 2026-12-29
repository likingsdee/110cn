# 110CN 群友参考包 · 2026 年 12 月 29 日

[下载完整 ZIP](https://github.com/likingsdee/110cn/releases/download/110cn-20261229-58bab80/110CN-20261229-58bab80-full.zip) · [发布页和 SHA-256](https://github.com/likingsdee/110cn/releases/tag/110cn-20261229-58bab80) · [本版源码](https://github.com/likingsdee/110cn/tree/share/110cn-20261229-58bab80)

只看实现可以直接浏览分享分支。需要搭建测试服或重新编译时，请下载 Release 附件 **110CN-20261229-58bab80-full.zip**。GitHub 自动生成的 Source code 压缩包缺少运行程序、完整 PVF、配套的 110 版 sk.dat 和七张登录器界面素材。

## 本版变化

服务端基于 `58bab80`。本版覆盖 12 月 18 日参考包之后的更新，以下几处可作为阅读入口。

| 内容 | 变化 | 源码说明 |
| --- | --- | --- |
| 技能 | 普通、物理、魔法转换按两套技能栏保存，重新进图时同步 | [技能](Docs/Modules/Skills.md) |
| 军团和攻坚战 | 伊斯大陆、次元回廊、幽暗岛按有奖励资格的阶段补足光迹，调整希洛克和奥兹玛的结算与同步 | [军团和攻坚](Docs/Modules/Raids.md) |
| 组队 | 同频道的普通队伍可由队长从风振处带 2～4 人进入修炼道场 | [队伍](Docs/Modules/Party.md) |
| 交易 | 符合模板和实例状态限制的换装装备可以限次上架，仍保留绑定、锁定和交易渠道限制 | [拍卖行](Docs/Modules/Auction.md) |
| 存储 | 优化选角和战斗记录读取，分批归档较早的战斗明细 | [服务端](Server/src) |

## 完整包目录

| 路径 | 用途 |
| --- | --- |
| `CloudServer110/game` | Linux x64 游戏服务、.NET 运行时、GM 网页、数据和配置模板 |
| `CloudServer110/game/Data/Pvf` | 同一套 Script.pvf 和 110 版 sk.dat，资源版本为 2026.12.24-live.1 |
| `CloudServer110/gateway` | 账号、登录和更新服务 |
| `CloudServer110/tools/delta-builder` | Linux 客户端资源增量包制作工具 |
| `Launcher110/DNF110CloudLauncher.exe` | Windows x64 登录器 1.2.11 参考构建，含运行时 |
| `Source` | 源码、测试、文档、资源制作工具和登录器构建素材 |

## 第一次使用

1. 下载 ZIP 和同页的 SHA256SUMS.txt。Linux 下在下载目录运行 `sha256sum -c SHA256SUMS.txt`。Windows 下用 `Get-FileHash .\110CN-20261229-58bab80-full.zip` 对照摘要。解压到新目录后可在包根目录运行 `sha256sum -c SHA256SUMS` 逐文件校验。
2. 将 CloudServer110 目录放在独立的 Linux x64 测试主机上。按目录内的 README-110CN.md 准备自己的空 MySQL 8.4 数据库和新证书。若解压时丢失执行权限，在该目录运行 `chmod +x game/Serve100.Host gateway/HF100.CloudGateway tools/delta-builder/DeltaBuilder`。使用 Bash 执行部署脚本。
3. 自备匹配的 110CN 64 位客户端。先备份客户端资源，再同步完整包里的 Script.pvf。服务端应保持本包 110 版的 Script.pvf 与 sk.dat 配套。已有完整 PVF 时无需再次运行修改脚本。
4. 登录器使用独立的 DNF110ReferenceLauncher 配置目录。默认网关为 `https://127.0.0.1:7443`，全零指纹为占位值。请在服务器设置里填入自己的 HTTPS 地址和新证书的 SHA-256 指纹。
5. 如需客户端自动更新，按部署说明用 `publish-client-update.sh` 从专用目录生成清单。只放入你准备分发的客户端文件。请将数据库、生产配置和证书留在更新目录之外。

## 从完整包重新编译

在 Windows 安装 PowerShell 7 和 .NET 10 SDK。在解压根目录执行下列命令，选择一个全新的输出目录。

```powershell
./Source/CloudLauncher/Build-110CN.ps1 -PvfPath ./CloudServer110/game/Data/Pvf/Script.pvf -ClientAssets ./Source/CloudLauncher/UI110/ClientAssets -OutputDirectory ./Rebuilt
```

参考版从同一份工程重新编译，按 1.2.11 标记登录器版本，隔离默认连接设置，并替换示例中的公网地址。包内不含完整游戏客户端、客户端补丁集、生产环境配置、SSH 凭据、服务器证书、玩家数据或数据库备份。依赖特定客户端版本及外部素材的功能需要自行配套验证。

原工程的署名、许可和第三方说明见 [LICENSE_STATUS.md](LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 和 [Licenses](Licenses)。

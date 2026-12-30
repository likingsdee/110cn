# 110CN 从源码搭服和制作玩家补丁

先在 Windows x64 安装 Git、PowerShell 7.2 或更新版、.NET 10 SDK。用 PowerShell 7 的 pwsh 执行下列命令。首次发布需要从 NuGet 获取依赖和 Windows、Linux 运行时包。建议在短路径下预留 10 GB 空间。服务端运行环境为 Linux x64 和 MySQL 8.4。

```powershell
git clone --single-branch --branch share/110cn-build https://github.com/likingsdee/110cn.git
cd 110cn
pwsh -File ./Build-110CN.ps1 -Target Server -Download
```

这一步从 [本版 Release](https://github.com/likingsdee/110cn/releases/tag/110cn-build-20261230-efe7e68) 获取素材，编译游戏服、网关和增量工具，将配套 Script.pvf 和 sk.dat 一起放进 `artifacts/110cn/Server-2026.12.29-efe7e68/CloudServer110`。只需要服务端时，到这里即可转到[部署指南](CloudLauncher/Deployment110/README-110CN.md)。如果只想检查源码能否编译，用 `-Target Compile`，无需 Release 或客户端，输出缺少运行素材。

## 同时构建服务器、登录器、更新目录和玩家 ZIP

服主先用 `Get-FileHash 'D:\110CN\DNF.exe' -Algorithm SHA256` 核对**自己已有**的程序，将下面示例的路径换成实际位置。指定文件只读，脚本不会启动游戏或覆盖输入。

| Release 模式接受的程序 | SHA-256 |
| --- | --- |
| 2026.12.16-live.6 基线，47.0.16.0，232853504 字节 | `1027c97e80aa5e7bd46554e9d097be67a35d8975bee3db7b48e7d61e18a6813a` |
| 已配套的目标版本，232943616 字节 | `f5828a232e47b22adde2d50eeda7f6429555e92ea6a6407c77d5c9f23128806f` |

仅看版本号不能确认兼容。素材 ZIP 含程序差分，基线匹配时在临时目录生成目标程序并复验，已有目标程序时直接使用。拿到其他版本的原版程序会停止，不能保证任意原版客户端都能当构建基线。只使用自己有权使用和分发的文件。

```powershell
pwsh -File ./Build-110CN.ps1 -Target All -Download -DnfPath 'D:\110CN\DNF.exe' -OutputDirectory ./artifacts/first
```

也可以手动下载 [110CN-BuildInputs-efe7e68.zip](https://github.com/likingsdee/110cn/releases/download/110cn-build-20261230-efe7e68/110CN-BuildInputs-efe7e68.zip)，保持 ZIP 原样放在仓库根目录，省略 `-Download`。存放在别处时用 `-Inputs 'D:\Downloads\110CN-BuildInputs-efe7e68.zip'`。自动下载只保留本次构建所需的临时副本。[清单](CloudLauncher/ClientPack110/inputs.json) 固定了版本、附件及各文件的摘要。Release 的 Source code 压缩包只有源码。已有完整 NuGet 离线缓存可加 `-NuGetPackages 'D:\nuget\packages'`。

| 输出内容 | 用途 |
| --- | --- |
| `CloudServer110` | 整个目录上传到自己的新服务器。按其中 README 建库、生成独立 TLS 证书并配置服务。 |
| `CloudServer110/client-updates` | 网关读取 manifest.json 和 files 里的 9 项更新。只构建 Server 不生成这部分。 |
| `Launcher110/DNF110CloudLauncher.exe` | 用仓库中的 WPF 源码和 7 张 PNG 编译的 Windows x64 登录器。 |
| `110CN-Client-2026.12.29-efe7e68.zip`、`SHA256SUMS.txt` | 发给玩家的补丁及摘要。玩家自备匹配的完整 110CN 客户端，备份后解压到根目录。 |

玩家 ZIP 内含新编译的登录器、说明、DNF.exe、Script.pvf、sk.dat、dstr.dat，以及斗萝重做的 audio.xml、两个女法师特效 NPK 和两个音效 NPK。服务端与玩家包共用同一份 PVF 和 sk.dat。不会打入账号、数据库、服务器配置、证书私钥或整套游戏目录。

## 给自己的服预设地址

默认登录器使用回环地址和占位指纹。玩家可在「设置」中填写服主公布的 HTTPS 网关地址和证书 SHA-256 指纹。也可以先按部署指南生成证书，随后执行以下命令，换成自己的地址和指纹。只提供公开指纹，切勿填入证书密码或私钥。

```powershell
$pin = Read-Host '输入 configure-tls.sh 显示的证书 SHA-256 指纹值'
pwsh -File ./Build-110CN.ps1 -Target Client -Download -DnfPath 'D:\110CN\DNF.exe' -GatewayUrl 'https://example.org:7443' -CertificateSha256 $pin -Version 'group.1' -OutputDirectory ./artifacts/group1
```

`Client` 只编译登录器并制作补丁与更新目录。将 `artifacts/group1/client-updates` 部署在服务器的 `CloudServer110` 下，发给玩家 `110CN-Client-group.1.zip` 和校验文件。若已部署旧版，先备份原更新目录，先传齐 files 再切换 manifest.json。服务器端也要同步同版本的 PVF 与 sk.dat，并在维护窗口重启游戏服。不要用构建输出覆盖已配置的 cloud.env、tls、游戏存档或数据库。

## 修改自己的素材再打包

```powershell
pwsh -File ./Build-110CN.ps1 -Target Prepare -Download -DnfPath 'D:\110CN\DNF.exe' -OutputDirectory ./artifacts/materials
# 在 artifacts/materials 副本中调整对应文件，保留目录结构
pwsh -File ./Build-110CN.ps1 -Target All -Inputs ./artifacts/materials -Version 'group.2' -OutputDirectory ./artifacts/group2
```

`Prepare` 产生 16 项独立输入。传入目录时视为服主自备的可信素材，仅读取[固定文件列表](CloudLauncher/ClientPack110/Program.cs)中的文件，允许自定义内容，不再强制比对 Release 的摘要。请自行核实版本兼容性。构建完成前会逐项校验更新资源和 ZIP。所有构建都要求使用新输出目录。默认位置为 `artifacts/110cn/<目标>-<版本>`。自备素材、密钥及产物请放在 Git 之外或被忽略的 artifacts 下。

## 版本和授权

本分支在上一份分享快照的基础上同步服务端至 `efe7e68`，含巴卡尔图鉴碎片、未央入场、幽暗岛周常及网吧和公会增益的更新。配套 PVF 已包含幽暗岛周常改动。源码入口为 [Server](Server)、[CloudLauncher](CloudLauncher) 和[根目录构建脚本](Build-110CN.ps1)。

本分支公开源码，沿用原项目署名与授权说明。顶层许可尚未确定，客户端资源与第三方依赖各自适用原有条款。参见 [LICENSE_STATUS.md](LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 和 [Licenses](Licenses)。

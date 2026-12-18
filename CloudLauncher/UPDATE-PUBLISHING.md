# 客户端资源更新发布

云服登录器通过当前 HTTPS 网关读取可信更新清单，再通过专用 HTTP 端口下载内容寻址文件，并校验清单中的 SHA256。更新只分发数据，不执行更新包中的脚本，不操作账号或游戏数据库。首次接入更新端点需要部署支持此端点的网关；后续资源发布无需重启网关或游戏服。

从仓库根目录使用 Windows PowerShell 5.1 生成发布包。`LauncherDirectory` 必须是 [Build.ps1](Build.ps1) 生成的 `Launcher` 目录，其下有完整、配套的 `ClientTools`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\CloudLauncher\Publish-ClientUpdate.ps1 `
  -ClientDirectory 'D:\DNF100' `
  -LauncherDirectory 'D:\CloudRelease\Launcher' `
  -OutputDirectory 'D:\ClientUpdates\release-20261111' `
  -Version '2026.11.11.1'
```

默认包含 `Script.pvf`、`sk.dat`、`dstr.dat`、`ClientTools/Launcher`、`ClientTools/ResourceCompatibility` 及 `ClientTools/cloud-tools.json`。配套清单必须准确覆盖两套组件的全部文件和 SHA256，直连版本还必须包含 `ClientTools/Launcher/DNF100DirectTransport.dll`；请从同一次构建取得两套组件，避免旧组件混用。构建需要已安装的 Zig 0.16.0，可向 Build.ps1 传入 `-ZigPath` 或设置 `DIRECT_TRANSPORT_ZIG`；编译器只在构建机使用，玩家无需安装。

PVF 可选差分发布在上述命令中增加 `-PvfBaseFiles @('D:\PreviousRelease\Script.pvf')`，最多八个已发布基线。发布脚本使用 .NET 10 构建仓库内的 `DeltaBuilder`，从冻结的目标 blob 生成内容分块差分，并独立重建、核对最终 SHA256 后才加入清单。相同基线与目标自动跳过；比完整 PVF 更大的补丁自动省略。完整 PVF 必须同时保留，供未知基线及差分失败回退使用。生成器只读取基线和目标，不修改输入；取消、失败及发布失败均不替换旧清单。

先部署支持可选 `deltas` 字段的新网关，再发布带差分的清单；旧网关会拒绝陌生字段。支持差分的登录器版本从 `0.1.8` 开始。旧登录器仍能读取 schema=1 清单并下载完整 PVF；首次使用差分需替换为新版登录器 EXE（原有资源更新不会热替换登录器自身）。已持有目标摘要的客户端无需下载 PVF；已知旧摘要只下载匹配补丁；其他旧版本下载完整文件。配套 ClientTools 和其他文件继续按内容变化下载，不因 PVF 差分而强制重下未变文件。

差分清单仍通过现有证书校验的 HTTPS 网关认证，没有另设离线签名或私钥。HTTP 补丁下载与完整文件共用 `files/<SHA256>`，不能更改可信清单中的基线、补丁及目标摘要。登录器先检查基线长度和 SHA256，再检查补丁长度和 SHA256；补丁仅含复制/新增字节指令，无路径或可执行内容。重建仅写入事务临时目录，输出大小受清单限制；最多一百万条指令，每条最多 64KiB，复制范围必须位于基线内。重建目标再次通过长度和 SHA256 后，交给原有安装、备份及中断恢复事务。损坏、缺失、超时或不适用的补丁回退完整文件；用户取消立即停止，不继续完整下载。磁盘检查包含完整重建文件、当前补丁及恢复空间，差分减少网络流量而不免除本地完整 PVF 空间。

可单独生成并核对一个补丁（输出文件必须不存在，工具不发布文件）：

```powershell
dotnet run --project CloudLauncher/DeltaBuilder/DeltaBuilder.csproj -- `
  'D:\PreviousRelease\Script.pvf' 'D:\CurrentRelease\Script.pvf' `
  'D:\Candidate\pvf.delta' 'D:\Candidate\pvf.delta.json'
```

`Script.pvf` 条目的可选 `deltas` 数组中，每项为 `algorithm="dnf-copy-v1"`、`baseSize`、`baseSha256`、补丁 `size`、补丁 `sha256`；条目自身的 `size/sha256` 始终描述完整目标。补丁二进制按小端保存：`DNFDLT01`、8 字节基线长度、8 字节目标长度、32 字节基线 SHA256、32 字节目标 SHA256；之后为 `0 + int64偏移 + int32长度` 的复制命令或 `1 + int32长度 + 原始字节` 的新增命令，以单字节 `255` 结束且禁止尾部多余字节。分块边界随内容重新同步，支持插入导致的后续偏移变化。

更换 PVF 时须让游戏服务端使用同一版本的资源，并按原有停服、备份与重启流程生效，再发布客户端更新。此发布入口只分发客户端文件，不修改正在使用的服务端 PVF，也不替代游戏服务端资源同步。

需要额外资源时，在 PowerShell 调用中使用 `-ExtraFiles @('example.dll','ImagePacks2/example.npk')`。允许客户端根目录 DLL、`ImagePacks2` 下 NPK，以及上述默认资源和配套组件中的 DLL/EXE/JSON/DAT/BIN。路径仅允许 ASCII 字母、数字、下划线、连字符、点和 `/` 分隔符。禁止绝对路径、`..`、冒号、链接、Windows 保留名、大小写重复路径及源/输出目录重叠。根目录 `DNF.exe`、`DNF100CloudLauncher.exe`、个人配置、日志与备份不属于更新范围；不通过更新包替换登录器自身。显式包含 `DNFBase.dll` 或 `TenProxy.dll` 时仍须匹配当前原生客户端固定摘要。

每个文件最多 4GiB，总计最多 16GiB/4096 项，清单最多 1MiB。脚本先复制并哈希阶段文件，校验配套清单，再安装 `files/<大写SHA256>`；最后原子替换 `manifest.json`。失败时已有清单保持不变，已有 blob 保留。不要将生成包或第三方客户端资源加入源码 Git。

把整个输出目录通过已有、安全的文件传输方式传到 Linux 上独立的 incoming 目录，然后在云服包目录执行：

```bash
bash ./publish-client-update.sh /srv/incoming/release-20261111 /srv/dnf100/client-updates
```

目标目录应与网关运行账号可读、发布账号可写的目录对应。建议使用持有该资源目录写权限的发布账号运行；以 root 发布时网关仍可使用独立的 `dnf100` 账号读取。此目录只放公开客户端资源：新 blob 与清单在原子替换前显式设置为 `0644`，本次清单引用的已有 blob 通过 SHA256/长度及普通文件校验后也规范化为 `0644`；本工具新建的资源根目录和 `files` 目录设为 `0755`，不受发布进程 umask 影响。已有目录及目录外路径的权限不自动放宽，应预先保证网关账号具有父目录遍历权限。不要将密钥、证书或个人配置放入资源目录。

部署脚本要求 Bash 和 Python 3，拒绝符号链接，逐一验证所有 incoming blob 的 SHA256/长度，然后在发布锁内安装不可变 blob，最后原子替换清单。它保留旧 blob，保证正在下载旧清单的客户端仍能完成；不会重启服务或修改数据库。incoming 与目标目录不能重叠。回退时重新发布先前保留的完整 incoming 包；不要只恢复旧服务端二进制或删除仍可能使用的 blob。

网关默认读取其程序目录相邻的 `../client-updates`。可通过进程环境 `HF100_CLIENT_UPDATES_ROOT` 指定绝对目录；自定义路径需在网关服务配置中设置后重启网关生效。

网关默认额外监听 HTTP `7080`，只接受 `GET /api/v1/updates/files/<64位摘要>`，其他路由和方法拒绝；登录、注册、会话、隧道和清单继续使用现有 HTTPS 端口。可用 `HF100_CLIENT_UPDATE_HTTP_PORT` 调整资源端口。清单响应的 `downloadBaseUrl` 默认由 HTTPS 请求主机名和资源端口生成，例如 `http://example.com:7080/`；存在 NAT 或独立映射时显式设置 `HF100_CLIENT_UPDATE_HTTP_BASE_URL` 为相同主机的公开 HTTP origin URL，并开放对应 TCP 端口。客户端只接受同主机 HTTP 下载来源，不携带凭据、不跟随重定向；文件字节必须符合 HTTPS 清单摘要。

| 请求 | 行为 |
| --- | --- |
| `GET /api/v1/updates/manifest.json` | 通过 HTTPS 返回 schema=1、profile=`s9a1-100cn-v1` 及 `downloadBaseUrl` 的 camelCase JSON；未显式配置且尚无清单时为 204；显式配置缺文件或清单/文件无效时为 503 |
| `GET /api/v1/updates/files/{sha256}` | 只接受 64 位十六进制摘要；不存在为 404；摘要不匹配或读取失败为 503；按流传输，不加载整个大文件 |

清单响应使用一次完整、不可变字节快照。网关仅缓存当前清单的有界 blob 验证结果（最多4096个完整文件及8个PVF差分），清单或文件长度/修改时间变化后重新核验；下载时对实际打开的文件重新验证摘要，再发送同一文件流。内容寻址文件必须保持不可变，发布时只新增文件；清理旧 blob 需要另行确认所有在途下载和回退需求。

不依赖 MySQL 的网关自动回归：

```powershell
dotnet run --project .\CloudLauncher\Gateway\HF100.CloudGateway.csproj -p:NuGetAudit=false -- --self-test-updates
```

该入口只启动动态回环 HTTP fixture，覆盖清单、下载与关键拒绝路径，不启动客户端、不连接数据库。自动测试不代表客户端实际游戏内验收通过。

Linux 发布器的合成回归运行 `python3 CloudLauncher/Deployment/test-client-update-publish.py`；只在系统临时目录创建 fixture，覆盖差分元数据、损坏/缺失补丁、完整回退包、旧清单兼容及发布失败保留旧清单，不接触正式资源目录。

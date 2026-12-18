# HF100 云端账号网关

此网关提供多账号注册、登录、会话认证及 WSS 游戏转发。匹配服务端为配套的 S9A1 云服 Host。信息接口通过实际后端握手返回就绪状态，后端尚未就绪时启动接口返回 HTTP 503。

账号采用 3 至 32 位 ASCII 字母、数字或下划线，去除两端空白后转为小写。密码为 8 至 128 个字符，以随机 32 字节盐和 PBKDF2-SHA256 600000 次迭代保存。凭据与游戏存档保存在同一个 MySQL 8.4 数据库，默认名称为 `dnf100_cloud`。MID 为凭据表分配的正整数，以字符串返回。会话 token 为随机 256 位，保存在网关进程内存中，有效期 12 小时，服务器重启或注销后失效。

## 构建和自检

需要 .NET 10 SDK。

```powershell
dotnet restore HF100.CloudGateway.csproj
dotnet run --project HF100.CloudGateway.csproj --no-restore -- --self-test
dotnet run --project HF100.CloudGateway.csproj --no-restore -- --self-test-diagnostics
dotnet publish HF100.CloudGateway.csproj -c Release -o publish --no-restore
```

`--self-test` 使用隔离 MySQL 共享数据库和本机临时端口，覆盖注册、账号大小写、重复与并发注册、密码校验、重启持久化、MID 稳定、token 失效、初始化拒绝及维护锁取消、请求大小、限流、生产 HTTPS 配置及两账号 96 KiB WSS 传输。临时证书仅用于本机测试。`--self-test-diagnostics` 不依赖数据库，验证隧道与日志关闭边界；实际运行平台、源码身份及部署结果由每批发布记录说明，自动自检不代表游戏界面验收。

## 运行配置

生产入口使用包含私钥的有效 HTTPS PFX 证书。登录器支持系统信任的证书及管理员提供的 SHA-256 证书指纹。网关默认监听 `https://0.0.0.0:7443`，证书密码通过环境变量提供。

```powershell
$env:HF100_GATEWAY_CERTIFICATE = 'C:\HF100\gateway.pfx'
# 在当前进程环境中设置 HF100_GATEWAY_CERTIFICATE_PASSWORD。
$env:S9A1_MYSQL_RUNTIME_CONNECTION = 'Server=127.0.0.1;Port=3306;Database=dnf100_cloud;User ID=运行用户;Password=密码;'
$env:S9A1_MYSQL_MAINTENANCE_CONNECTION = 'Server=127.0.0.1;Port=3306;Database=dnf100_cloud;User ID=维护用户;Password=密码;'
$env:HF100_GATEWAY_URLS = 'https://0.0.0.0:7443'
$env:S9A1_CLOUD_TUNNEL_KEY = '与游戏Host相同的64位十六进制密钥'
# 首次部署先按完整云服部署说明运行 initialize-database.sh。
dotnet HF100.CloudGateway.dll
```

Linux 运行同一 DLL，安装 ASP.NET Core 10 运行时，并设置同名环境变量；完整 Linux 发布包自带运行时。应由专用系统用户持有运行配置及证书私钥。HTTPS 监听地址仅接受 IP 或 `localhost`，多个地址使用分号分隔。

首次部署创建一个数据库并配置这组连接，填写游戏配置中的 Database 和 ServerUuid。完整发布包的 `initialize-database.sh` 调用游戏 Host 的 `--initialize-cloud-database`，统一创建凭据表与游戏表；随后通过 `start-cloud.sh` 启动网关与游戏服务。

完整发布包的证书配置脚本自动设置 `HF100_GATEWAY_GAME_ROOT`。网关由该目录读取 `config/server.json` 和 `config/local.json`，与游戏服务共用 Database 和 ServerUuid 配置。独立网关的兼容配置可通过 `HF100_GATEWAY_MYSQL_SERVER_UUID` 指定实例身份。

网关默认使用 `S9A1_MYSQL_RUNTIME_CONNECTION`，维护连接默认使用 `S9A1_MYSQL_MAINTENANCE_CONNECTION`。需要为网关分配独立的数据库用户时，可设置 `HF100_GATEWAY_MYSQL_CONNECTION`；该连接仍指向同一个 `dnf100_cloud` 数据库。对应维护用户可通过 `HF100_GATEWAY_MYSQL_MAINTENANCE_CONNECTION` 指定。

网关不读取代理转发头，限流依据连接来源 IP。直接监听 HTTPS 时注册上限每 IP 每分钟 5 次，登录上限每 IP 每分钟 20 次，并限制同时处理的请求数。请求体上限 16 KiB。日志包含错误类型，密码和 token 不写入日志。备份整个数据库，覆盖凭据表与游戏表，并保留实例身份及 DatabaseId。

`start-cloud.sh` 为游戏与网关启用 `--bounded-console`。控制台分别写入 `game/runtime/local-server.stdout.log`、`game/runtime/local-server.stderr.log` 及 `gateway/runtime/` 下同名文件，每池含归档最多8 MiB，不再向旧 `logs/game.log`、`logs/gateway.log` 无限追加。已有历史文件保留在原应用备份中。收到正常停止信号时等待两个子进程退出并返回成功；后台控制台写入失败会请求关闭应用，保留原异常并以失败退出。

直连端口在未完成认证前的外部失败（非 TLS 明文扫描或握手失败、5 秒认证超时、缺失或无效启动凭据、对端中途断连）均由 Host 归类记录 `CloudAdmissionRejected` 信息事件并释放连接，不产生 `Error` 级连接故障日志，也不输出原始凭据字节；服务端正常停服取消仍按预期关闭处理。认证拒绝不会创建账号会话或执行游戏帧。

游戏隧道记录打开、关闭、持续时间、双向字节数及连接失败类别，以随机 TunnelId 关联。异常仅记录类型和 SocketErrorCode，不记录原始异常消息、账号、MID、token或握手密钥。正常关闭及会话取消与网络失败分开记录；只有隧道类别启用 Information，框架日志仍保持 Warning。`--self-test-diagnostics` 无需数据库，使用本机临时端口验证二进制转发、正常关闭、后端拒绝、凭据排除及控制台限额与关闭故障。

## HTTP 接口

请求和响应均为 JSON，属性名为 camelCase。

| 方法与路径 | 请求 | 成功响应或明确的当前状态 |
| --- | --- | --- |
| GET `/health` | 无 | `{ "service": "s9a1-cloud-v1", "status": "ok" }` |
| GET `/api/v1/info` | 无 | 服务标识、版本、实际后端就绪状态、`s9a1-100cn-v1` 协议配置及原生角色字段格式 |
| POST `/api/v1/register` | `{ "account": "player_123", "password": "..." }` | `{ "account": "player_123", "accountMid": "1" }` |
| POST `/api/v1/login` | `{ "account": "player_123", "password": "..." }` | `{ "token": "64个十六进制字符", "expiresUtc": "UTC时间", "accountMid": "1" }` |
| POST `/api/v1/launch` | `{ "token": "登录返回的token" }` | 已认证账号编号、就绪配置、端口清单及会话期限 |
| WSS `/api/v1/tunnel/{port}` | `Authorization: Bearer token` | 双向二进制游戏流 |
| DELETE `/api/v1/session` | `Authorization: Bearer token` | HTTP 204，关闭该会话的游戏连接 |

统一错误响应为 `{ "code": "...", "message": "..." }`。格式错误返回 400，重复账号返回 409，登录失败或会话失效返回 401，限流返回 429。

凭据表保存 MID，配套 Host 将 `cloud:MID` 绑定到游戏会话。后端连接先核对短期 HMAC 证明，再交给原有游戏协议。允许的后端端口为 7001、10019、10501、10252、10063，以及特殊大厅的 10023、10032、10045、10050、10054、10066、10067、10069、10071、10072、10073、10074、10075、10076。特殊频道需要 0.1.9 或更新的配套桌面登录器；后端监听仍只绑定回环，公网不额外暴露游戏端口。

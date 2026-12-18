DNF100 云服候选包

本包包含 S9A1 MySQL 多账号存档、TLS 网关和匹配的 Windows 登录器。实际源码身份与验证结果见随包发布记录。云服程序面向 Linux x64，附带 .NET 10 运行时。服务器需要 MySQL 8.4、OpenSSL、Bash 及 .NET 所需的系统库。

1. 完整解压到服务器，例如 /opt/dnf100-cloud。账号凭据和游戏存档统一使用一个 MySQL 8.4 数据库，例如 dnf100_cloud。
2. 创建全新的 dnf100_cloud 数据库。按 game/config/local.example.json 填写 game/config/local.json 的 Database 和 ServerUuid。ServerUuid 使用 SELECT @@server_uuid 查询。DatabaseId 由统一初始化命令写入。
3. 运行 bash configure-tls.sh 103.236.92.250。脚本生成本机证书、网关密钥和 cloud.env，输出证书 SHA-256 指纹。脚本同时自动设置游戏目录，供网关读取同一套 Database 和 ServerUuid 配置。
4. 在 cloud.env 填写 S9A1_MYSQL_RUNTIME_CONNECTION 与 S9A1_MYSQL_MAINTENANCE_CONNECTION，均指向 dnf100_cloud。连接字符串示例为 Server=127.0.0.1;Port=3306;Database=dnf100_cloud;User ID=用户名;Password=密码;。运行账号需要业务读写权限，维护账号用于明确的建表初始化。网关默认共用这组连接配置。
5. 运行 bash initialize-database.sh，一次初始化数据库中的账号凭据表和游戏表。该命令只接受新服空库或尚未开始游戏的同一初始化状态。完成后输出 DatabaseId，配置文件同步保存该 ID。开始游戏后，继续通过 start-cloud.sh 启动。
6. 在云平台安全组和服务器防火墙放行账号 HTTPS TCP 7443、资源下载 TCP 7080，以及游戏 TLS TCP 7001、10019、10501、10252、10063、10023、10032、10045、10050、10054、10066、10067、10068、10069、10071、10072、10073、10074、10075、10076、10078，并放行组队发现 UDP 11001、11002，组队中转 UDP 11100–11483 及原生 TCP 中继 11003，再运行 bash start-cloud.sh。游戏进程直接连接频道与游戏端口；只有完成 TLS 与启动票据认证的连接才进入游戏协议。等待 game/runtime/local-server.stdout.log 出现 FoundationReady 后使用登录器。游戏与网关控制台日志分别在 game/runtime 和 gateway/runtime 内限额轮换，每个 stdout/stderr 池含归档最多8 MiB；旧 logs 历史文件不再追加。
7. Windows 完整解压登录器包，运行 DNF100CloudLauncher.exe。设置里填写服务器 https://103.236.92.250:7443 和步骤 3 的 SHA-256 指纹，选择匹配的完整客户端目录，注册账号并开始游戏。构建机的匹配客户端为 E:\DNF100\DNF100。
8. 游戏启动完成后可关闭桌面登录器，游戏内 TLS 连接独立运行。重新打开登录器时仍禁止替换运行中的客户端文件。启动票据最长有效12小时，过期后新建连接需要重新登录；已经建立的连接不依赖登录器存活。停止云服时在运行脚本的终端按 Ctrl+C，等待程序保存退出。

直连版本0.2.0必须配套升级云服务、桌面登录器与 ClientTools（含 Launcher/DNF100DirectTransport.dll）。旧 WSS 转发入口在直连模式返回426，提示更新。已有部署需同时在 cloud.env 设置 S9A1_CLOUD_DIRECT_ENABLED=true 和 S9A1_CLOUD_DIRECT_ADDRESS=服务器公网IPv4，在 game/config/server.json 设置 Server.CloudDirectEnabled=true、Server.Address=0.0.0.0。保留原云账号开关、密钥和证书；不要重新生成证书或初始化已有数据库。全部改动与旧配置、旧程序及两份更新清单一起保存回滚。

新账号沿用当前版本 1,000,000 CERA 的初始化值。角色名称和原生角色编号全局唯一。默认关闭云账号 GM 权限。

完整云服构建默认在 game/config/local.json 设置 Gameplay.NativeTownProfile140=true，与随包启动器匹配，用于神器装扮城镇动作。填写数据库配置时保留该字段；迁移旧 local.json 时显式合并该字段。通用 local.example.json 仍采用旧读取模式，不能用它整份覆盖已生成的云服配置。该能力经网关和启动会话传递，玩家需使用配套启动器重新启动游戏；生成候选包本身不会改变在线配置。

包中 PVF 来自构建机匹配客户端，客户端与服务器应使用相同 PVF。保留 MySQL 数据、cloud.env 和 tls，备份整个 dnf100_cloud 数据库中的凭据表和游戏表，并记录对应的实例身份与 DatabaseId。

现有存档需按对应迁移流程处理，并完成 cloud-auth 模块准备。initialize-database.sh 用于新云服数据库初始化。迁移前需正常停服并保存备份。

自动验证、部署结果与尚待游戏内观察的项目以本批发布记录为准；本文说明部署步骤，不代表在线服务器状态。

已获授权的远程 GM 可独立使用标准 Nginx 的 HTTPS/账号密码反代，部署、凭据保护、只读探测和回滚见 GM-PUBLIC.md；游戏与 GM 均保持原进程及回环端口。

测试服可按明确运维策略不保留全备。六小时增量日志轮转与磁盘保护见 RETENTION.md；该入口不创建备份，也不改变上面的通用迁移要求。

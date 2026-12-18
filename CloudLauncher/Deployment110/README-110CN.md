# DNF 110CN 原生直连云服 Linux 部署指南

本套件面向 **Linux x64** 云服务器（Ubuntu 22.04/24.04、Debian 12、Rocky/AlmaLinux 9 等），内置 .NET 10 自包含运行时，无需在服务器安装 .NET SDK。

## 架构特点
- **客户端直连**：110CN 客户端直接连接云服务器公网 IP，**不经过登录器中转**，零转发延迟，启动游戏后可随时关闭登录器。
- **零客户端注入**：通过 `TCLS_SHAREDMEMEMORY` 传入账号 `UIN` 与网关签发的 16 字节 `HMAC-SHA256` 原生票据（最长 12 小时有效）；游戏服在首包加密 `C1` 完成常量时间验签，非法连接绝不触碰数据库。
- **多账号共用库**：账号凭据表与游戏存档共用同一个 MySQL 8.4 数据库。

---

## 第一步：服务器准备（MySQL 8.4）

1. 将打包产物 `CloudServer110` 上传并解压至服务器（例如 `/opt/dnf110-cloud`）。
2. 在服务器安装 **MySQL 8.4**、**OpenSSL**（以及可选 **Python 3** 用于发布资源更新）。
3. 在 MySQL 8.4 中创建全新数据库及运行/维护账号（示例）：
   ```sql
   CREATE DATABASE dnf110_cloud CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
   CREATE USER 'dnf110_runtime'@'127.0.0.1' IDENTIFIED BY '请替换强密码A';
   CREATE USER 'dnf110_maint'@'127.0.0.1' IDENTIFIED BY '请替换强密码B';
   GRANT SELECT, INSERT, UPDATE, DELETE ON dnf110_cloud.* TO 'dnf110_runtime'@'127.0.0.1';
   GRANT ALL PRIVILEGES ON dnf110_cloud.* TO 'dnf110_maint'@'127.0.0.1';
   FLUSH PRIVILEGES;
   SELECT @@server_uuid;
   ```
4. 编辑 `/opt/dnf110-cloud/game/config/local.json`，填入：
   - `Storage.MySql.Database`：`"dnf110_cloud"`
   - `Storage.MySql.ServerUuid`：上面 `SELECT @@server_uuid;` 查出的 UUID
   - （`DatabaseId` 留空，会在初始化步骤自动回写）

---

## 第二步：生成 TLS 证书与环境配置

```bash
cd /opt/dnf110-cloud
bash configure-tls.sh 你的云服务器公网IPv4
```

脚本会生成 `tls/gateway.pfx` 和 `cloud.env`，并打印 **SHA-256 证书指纹**（请保存好，分发给玩家填到登录器“服务器设置”）。

然后编辑 `cloud.env`，填入两个 MySQL 连接串：
```bash
S9A1_MYSQL_RUNTIME_CONNECTION='Server=127.0.0.1;Port=3306;Database=dnf110_cloud;User ID=dnf110_runtime;Password=请替换强密码A;SslMode=Preferred'
S9A1_MYSQL_MAINTENANCE_CONNECTION='Server=127.0.0.1;Port=3306;Database=dnf110_cloud;User ID=dnf110_maint;Password=请替换强密码B;SslMode=Preferred'
```

---

## 第三步：一键初始化数据库

```bash
bash initialize-database.sh
```
初始化成功后会自动建好账号表与 110CN 游戏表，并将 `DatabaseId` 写入 `game/config/local.json`。

---

## 第四步：放行云服务器安全组与防火墙端口

| 用途 | 协议 | 端口 | 必须 |
| :--- | :--- | :--- | :--- |
| 账号注册/登录与票据签发（HTTPS） | TCP | `7443` | 必须 |
| 客户端资源/PVF 自动更新（HTTP） | TCP | `7080` | 启用自动更新时必须 |
| 110CN 频道目录服与全部游戏/军团/团本频道 | TCP | `28001-28510` | 必须（单条范围规则覆盖全部 28xxx 固定频道） |
| 多人组队 P2P/中继（可选） | UDP / TCP | UDP `11001-11002`, `11100-11483`; TCP `11003` | 仅多人组队联机时需要 |

---

## 第五步：启动云服

```bash
bash start-cloud.sh
```
等待 `game/runtime/local-server.stdout.log` 出现 `FoundationReady` 即可。建议使用 `tmux`、`screen` 或 `systemd` 托管运行。按 `Ctrl+C` 可优雅保存并停服。

---

## 第六步：分发登录器给玩家

将打包输出的 `Launcher110` 文件夹发给玩家（包含 `DNF110CloudLauncher.exe` 与随包重建版 `Payload/DNF.exe`）：
1. 玩家打开 `DNF110CloudLauncher.exe`，点击 **服务器设置**，填入 `https://<公网IP>:7443` 和第二步生成的 **SHA-256 指纹**；
2. 点击 **选择目录** 指向本地 110CN 客户端目录；
3. 若提示未就绪，点击 **一键准备客户端**（会自动备份原版 `DNF.exe` 与 ACE 到 `.dnf110-backup`）；
4. 注册账号 → 点击 **开始游戏** 即可原生直连云服务器，游戏启动后可随时关闭登录器。

---

## 附录：发布客户端热更新（如更新 Script.pvf）

将更新后的 `Script.pvf`（或 `ImagePacks2/*.npk`、`DNF.exe`）放入服务器的临时目录（如 `/tmp/patch-1.0.1`），执行：
```bash
bash publish-client-update.sh 1.0.1 /tmp/patch-1.0.1
```
无需重启网关，玩家下次打开登录器或点击“检查资源更新”时即自动校验并下载更新。

# 测试云服空间保护与日志模式

该维护入口适用于 `/opt/dnf100-cloud/runtime` 中的 MySQL 8.4 测试实例（13306），不适用于宿主机其他 MySQL。当前测试云服政策是关闭 MySQL binlog、不创建备份，继续保留容量保护；没有全备和增量日志恢复链。脚本不改玩家表、不改变 MySQL 启动配置、不自动启动游戏。

## 设置与运行

安装前核对实例 `@@server_uuid`、`dnf100_cloud.s9a1_storage_state` 的 `HEX(database_id)`、模块与 Active 状态，以及复制消费者。配置 `/opt/dnf100-cloud/maintenance/retention.json` 包含对应的 `server_uuid`、`database_hex` 和明确的布尔项 `"binlog_enabled": false`；不存密码。脚本通过 chroot 内 Unix socket 使用已有 root 管理授权，不使用 TCP root 或改凭据。

关闭 binlog 由部署入口修改目标 MySQL 的启动选项并重启完成（例如 `--skip-log-bin`）。禁用模式每次必须读到 `@@log_bin=0`，并要求 `sync_binlog=1`。`innodb_flush_log_at_trx_commit` 默认要求 1；如果实例明确采用每秒刷盘策略，须在维护配置中显式写入整数 `"innodb_flush_log_at_trx_commit": 2`，脚本才接受实际值 2。只允许整数 1/2，拒绝布尔、字符串和其他值；实际值与配置不符仍报错。此项仅声明现有策略，脚本不会修改数据库参数。值 2 不提供每次提交同步刷盘保证，主机或系统故障可能丢失尚未落盘的事务。维护结果记录已核对的刷盘值。它不执行 `PURGE`、`FLUSH BINARY LOGS`、`SHOW BINARY LOGS`，也不检查压缩、行镜像或日志保留设置。配置与实际模式不符时非零退出，仍保存容量采样；状态中的 `retention_seconds` 和 `logs` 为 `null`，表示此模式不适用、未查询日志列表。

兼容原六小时模式时显式设置 `"binlog_enabled": true`；省略该项也默认 `true`，以兼容旧配置。该模式要求 `@@log_bin=1`。仅此模式在目标实例执行原设置：

```sql
SET PERSIST binlog_expire_logs_seconds=21600;
SET PERSIST binlog_expire_logs_auto_purge=ON;
```

六小时模式拒绝配置刷盘值 2，维持事务压缩 ON / ZSTD 3、ROW/FULL、`sync_binlog=1`、`innodb_flush_log_at_trx_commit=1`、`ABORT_SERVER`。维护脚本会核对这些值，漂移时非零退出，不偷偷改变策略。MySQL 必须正常读取配置文件；`--no-defaults` 启动会跳过 `mysqld-auto.cnf`，不能用于该持久设置。

把 `cloud-retention.py`、`run-runtime-python.sh` 和配置放入 root 所有、0700 的 `/opt/dnf100-cloud/maintenance`。两个 `dnf100-retention.*` 单元安装到 `/etc/systemd/system`，然后执行：

```sh
systemd-analyze verify /etc/systemd/system/dnf100-retention.service /etc/systemd/system/dnf100-retention.timer
systemctl daemon-reload
systemctl enable --now dnf100-retention.timer
systemctl start dnf100-retention.service
```

两种模式均每分钟检查一次。仅六小时模式使用 MySQL 原生 `PURGE BINARY LOGS BEFORE NOW() - INTERVAL 21600 SECOND`，每五分钟 `FLUSH BINARY LOGS`。原生清理以完整文件为单位；包含近期记录的文件和活动文件保留，实际可能略多于六小时。禁止用文件删除命令清理数据库 binlog。计时器和维护锁防止重入；最新状态覆盖保存，不累积状态副本。

## 空间保护

两种模式下，当可用空间低于 **1 GiB + 最近增长率 × 180 秒**，或可用 inode 低于 2048，先正常停止经过 unit 路径、chroot、用户、PID 和命令核验的 `dnf100-cloud.service`。仅六小时模式随后尝试清理过期日志，其保留范围不因空间压力缩短；禁用模式不执行日志维护 SQL。均不自动重启游戏。1 GiB 静态余量覆盖已观察的压缩前约 203 MiB/分钟峰值的三分钟以上写入；动态缓冲覆盖轮询和正常停止耗时，不能保证无关进程突发填满磁盘时仍有余量。

维护 SQL 失败仍保存容量采样，返回失败供 systemd 记录；坏缓存退回空历史，继续静态空间保护。处理磁盘问题并确认余量恢复后，再人工启动游戏。

检查命令：

```sh
systemctl status dnf100-retention.timer dnf100-retention.service --no-pager
journalctl -u dnf100-retention.service -n 10 --no-pager
cat /opt/dnf100-cloud/maintenance/state.json
```

## 验证

`python CloudLauncher/Deployment/test-cloud-retention.py` 验证禁用模式不操作日志、两种模式漂移拒绝、同步落盘、身份拒绝、低余量、重复运行、失败采样和损坏状态等边界。真实 MySQL 部署分别检查重启后 `@@log_bin` 与新连接的同步落盘设置。兼容六小时模式的隔离验证需要生成合成数据，关闭并老化测试日志后检查 purge、轮换、重启持久化和数据字节不变；不得在玩家实例修改日志时间戳。

原生过期语义参见 [MySQL 8.4 binary logging options](https://dev.mysql.com/doc/refman/8.4/en/replication-options-binary-log.html)。

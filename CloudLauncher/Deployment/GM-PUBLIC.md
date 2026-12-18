# GM HTTPS 账号密码入口

本入口用于已获授权的远程管理。标准 Nginx 默认在 TCP 443 终结 TLS，对全部页面、静态文件与 API 执行 Basic 账号密码验证，再反代既有 `127.0.0.1:17871` GM。它可独立部署，不依赖离线发放功能；不会改变业务资格、玩家存档、GM 令牌、游戏监听或 GM 进程。

## 安装与凭据

Ubuntu/Debian 主机上先核对现有 443 监听、游戏和 GM 的 PID/启动时间及配置，保存必要证据。将本目录的安装、回滚、探测脚本、Nginx 模板与 systemd unit 一起复制到仓库外的受控部署目录。确保 GM 回环入口已运行，再以 root 执行：

```bash
bash install-gm-public.sh <公网IPv4>
```

安装器只管理 `dnf100-gm-public.service` 和 `/etc/dnf100-gm-public`。缺少 Nginx 时使用发行版 apt 包，安装期间屏蔽其默认服务并保持默认服务禁用，避免另开 HTTP 80。已有 Nginx 时不修改其配置或服务；已有其他 443 监听时拒绝安装。不会重启 `dnf100-cloud`、网关或 GM。不要将同名进程、共享配置和不明目录当作本入口的资源。

CentOS 7 使用独立兼容安装器，要求已有 `/usr/sbin/nginx`、`nginx` 用户组、OpenSSL 与可信 Python 3 包装入口。它不安装软件、不改发行版 Nginx 服务，必须显式提供实际运行的游戏与 GM unit 名称；只观察这些 unit 的进程身份，不启动、停止或重启它们。例如从仓库根目录执行（参数填写本机已核对的实际值）：

```bash
bash CloudLauncher/Deployment/install-gm-public-centos7.sh <公网IPv4> <Python3包装脚本绝对路径> <实际游戏.service> <实际GM.service> [HTTPS端口]
```

兼容入口使用 `dnf100-gm-public-centos7.service` 模板安装同名的 `dnf100-gm-public.service`，适配 systemd 219；证书 SAN 通过 OpenSSL 配置生成，密码使用 Python 标准 `crypt` 的随机盐 SHA-512，均不依赖 OpenSSL 1.0.2 缺少的命令选项。旧 Nginx/OpenSSL 仅启用 TLS 1.2，不声称支持 TLS 1.3；Ubuntu 入口仍启用 TLS 1.2/1.3。共享模板的 worker 用户与 TLS 协议由所属入口填写。安装前检查 SELinux 与防火墙的实际状态，按具体拒绝证据处理，不全局关闭安全策略。

CentOS 入口可用最后一个参数指定已核对空闲且公网可达的 HTTPS 端口，如 `8443`；省略仍为 `443`。非默认端口的 Host 必须为精确的 `IP:端口`，Origin 只允许空或精确的 `https://IP:端口`；更新端口仅更新凭据文件的 URL，保留原密码与证书。探测器从 URL 读取端口。默认 Ubuntu 443 展开配置保持一致。

首次创建账号 `gmadmin`、随机 192 位密码、SHA-512 crypt 密码散列与 RSA 3072 位自签名证书；证书有效期 365 天，SAN 为指定 IPv4。重复安装保留现有密码和证书，先验证 IP 一致。受控材料均位于 Git 以外：

| 文件 | 用途与权限 |
| --- | --- |
| `/etc/dnf100-gm-public/credentials.json` | 管理地址、账号、密码、证书 SHA-256 指纹，root 0600 |
| `/etc/dnf100-gm-public/server.key` | TLS 私钥，root 0600 |
| `/etc/dnf100-gm-public/htpasswd` | 密码散列，root:worker组 0640 |
| `/etc/dnf100-gm-public/server.crt` | 自签名公开证书，可供受信任管理机验证 |

目录为 root:worker组 0750；Ubuntu 的 worker 组为 `www-data`，CentOS 7 为 `nginx`。脚本不会输出密码、散列、GM 令牌或私钥。不要将凭据、备份、日志和证书私钥添加到 Git。将凭据下载到管理机时使用权限受限的仓库外目录，避免在命令行参数或日志中打印密码。

浏览器打开凭据文件中的 `https://<公网IPv4>/`。首次会提示证书不受系统信任；通过可信通道核对安装器输出的 SHA-256 指纹与证书后，允许此证书，再输入账号密码。该证书只对应此 IP。密码与 Basic 凭据仅通过 HTTPS 发送，没有 HTTP 跳转入口；浏览器可能缓存账号认证，结束后关闭专用浏览器会话。证书临近到期时另行安排有备份的换证，不重新运行网关 TLS 初始化。

## 请求边界

默认 443 的外部原始 Host 只接受指定 IP 或该 IP 的 `:443`；Origin 只接受空或精确的 `https://<公网IPv4>`，其他来源返回 403。非默认端口使用上述带端口的精确值。检查完成后，Nginx 将 Host 和非空 Origin 改为 GM 所需回环值。它清除代理用的 Authorization 和客户端提供的转发头，保留 `X-GM-Token`。缺少 GM 令牌的写请求仍由原 GM 拒绝；已通过 Basic 验证的用户拥有原 GM 界面的管理权限。

单 IP 每秒 10 请求、突发 30、并发 10，超出为 429；请求体最多 8192 字节。TLS 至少 1.2（具体协议见上述平台边界），页面和错误均 `no-store`。访问日志不写查询参数、认证头、请求体或回复体。日志通过本机 syslog socket 以 `gm_public` 标记发送，复用系统既有日志保留策略；使用 `journalctl -t gm_public` 查看，不另建无限增长的文件。

## 探测与回滚

从仓库根目录做静态检查；Linux 上使用真实 Bash 和 systemd：

```bash
bash -n CloudLauncher/Deployment/install-gm-public.sh
bash -n CloudLauncher/Deployment/install-gm-public-centos7.sh
bash -n CloudLauncher/Deployment/rollback-gm-public.sh
systemd-analyze verify CloudLauncher/Deployment/dnf100-gm-public.service
python3 -m py_compile CloudLauncher/Deployment/probe-gm-public.py
```

CentOS 7 对兼容 unit 运行 `systemd-analyze verify CloudLauncher/Deployment/dnf100-gm-public-centos7.service`；Python 检查和 HTTPS 探测使用同一个已核对的 Python 3 包装脚本，不能假定 `python3` 在 PATH。安装器保存游戏 unit、其子进程与 GM 的 PID、启动时间、可执行路径和进程根目录，并核对回环 GM 监听属于指定 GM unit；部署前后不一致则回滚反代。

安装器执行回环 HTTPS 探测并比较游戏服务身份，证据和旧配置保存在 root 0700 的 `/var/backups/dnf100-gm-public/<时间-PID>`。探测覆盖匿名/错密 401、合法登录 200、API/静态文件保护、Host/Origin 拒绝、公开 IP SAN/指纹、无令牌写入 403 和超长请求 413；不会发放资产、提交有效业务写请求或记录玩家列表。它只是 HTTP 检查，不能代替用户实际浏览器或游戏内验收。

```bash
python3 CloudLauncher/Deployment/probe-gm-public.py --credentials /etc/dnf100-gm-public/credentials.json --certificate /etc/dnf100-gm-public/server.crt --connect-ip 127.0.0.1
bash CloudLauncher/Deployment/rollback-gm-public.sh /var/backups/dnf100-gm-public/<本次备份>
```

回滚停止且仅停止本入口服务，恢复先前配置、证书和启用状态；首次安装回滚会移除本入口配置与 unit，保留当前候选、凭据和日志供审计，不卸载发行版包，不改变游戏或 GM 服务。安装失败在已修改本入口后自动尝试同一回滚，错误证据继续保留。

要验证实际公网路径，在受控管理机上安全取得 `credentials.json` 和 `server.crt`，执行相同探测并省略 `--connect-ip`。实际配置的公网 TCP HTTPS 端口同时依赖主机防火墙与云安全组；本脚本不改其他服务规则。回环通过、实际公网失败时分别检查监听、路由和现有云权限，不能仅据本机成功声称已放行安全组。

实现依据：[Nginx Basic Authentication](https://nginx.org/en/docs/http/ngx_http_auth_basic_module.html)、[TLS 配置](https://nginx.org/en/docs/http/configuring_https_servers.html)、[请求限速](https://nginx.org/en/docs/http/ngx_http_limit_req_module.html)。

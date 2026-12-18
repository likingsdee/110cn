# 仓库与远程上传

当前主仓库为 `S9A1`，主分支为 `main`。服务端位于 `Server/`，启动器与资源兼容工具位于 `ClientTools/Launcher/`、`ClientTools/ResourceCompatibility/`，客户端测试插件位于 `Plugins/QuickTest100/`，随同一个 Git 仓库管理。

`origin` 地址：`https://codeberg.org/hongye/S9A1.git`。

## 提交范围

提交源码、测试、文档、配置示例、启动脚本、客户端工具和[资源清单](../Server/Data/resource-manifest.json)中 `IncludedInGit=true` 的三个精确文件：`Server/Data/channel_info.etc`、`Server/Data/Pvf/sk.dat`、`Server/Data/Pvf/Client100Profile.json`。保留 `.gitignore`、`.gitattributes`、`.forgejo` 等隐藏文件。

`Server/Data/Pvf/Script.pvf` 保留为本地只读输入，不提交、不随Git源码包导出；禁止 `git add -f` 或修改忽略规则重新跟踪。清单仍记录其运行所需大小和SHA256。全新检出需要自行提供匹配PVF，步骤见[Setup](Setup.md)。

编译输出、`Work/`、运行目录、玩家数据库、本机配置、原始抓包、dump、客户端和启动器二进制均不提交。不要直接压缩已运行的整个目录；需要源码包时按 Git 跟踪范围导出。

## 后续上传

涉及用户自行修改PVF才能生效的修复，上传说明必须链接并列出对应资源前置条件，不能把“已推送服务端代码”描述为完整部署。原生钻石装扮合成器10007495及礼包10007496的修改条目、同步重启与旧存货限制见[配套PVF修改](Modules/SpecialAssets.md#原生钻石合成器10007495的配套pvf修改)；此说明随源码提交，PVF文件本身仍不提交。

涉及PVF的发布说明应区分参考资源与部署要求，附[参考整包及条目哈希](Modules/SpecialAssets.md#配套资源身份与启动检查)。实际部署可配置`Resources:PvfSha256`，已配置本机客户端目录时启动会核对两端文件一致。神器1787是否存在可读取完整属性的原生路径，以[原生ACK范围复核](Protocol.md#原生神器ack字段范围复核)为依据；原先的UAV1配套扩展及结果启动器适配已从本发布分支撤下；结果预览属性修复暂不纳入，不能标为已完成的纯服务端原生预览修复。

本轮已同时撤下结果预览适配和神器窗口按钮等待标记初始化兼容补丁；相对本分支上游基线的最终差异不包含任何`ClientTools`改动。这些客户端界面问题暂不纳入本次合并，服务端业务修复及PVF资源身份/启动检查保留。本地测试版本不受发布分支撤回影响。

以下为常规后续上传步骤，从 S9A1 根目录执行。先检查远程已有提交，保留历史，不强制推送：

```powershell
git status --short
git remote -v
git fetch origin
git log --oneline --left-right main...origin/main
git push -u origin main
```

远端有新增提交时先整合并验证；普通推送被拒绝时不要使用 `--force`。以上命令由维护者明确要求上传后执行。清除已上传PVF的历史属于维护者明确授权的单独仓库维护任务，不能由这组常规命令代替，也不能仅靠后续删除提交消除旧历史中的文件。

## 校验与导出

```powershell
python .\Tool\Check-PublicSource.py --root .
git diff --check
git fsck --full
git archive --format=zip --output="S9A1-source.zip" HEAD
```

`git archive` 包含已提交的服务端、启动器、资源兼容工具、插件及三个Git配套资源，不包含本地PVF或其他忽略文件。新下载后按[README](../README.md)提供匹配客户端与PVF，运行 `BUILD_CLIENT_TOOLS.bat -ClientDirectory '<客户端目录>'` 成对构建安装工具，然后启动；无需历史源码目录或预先取得启动器EXE。本地[PUBLISH程序包](Distribution.md)仍会校验并复制四个运行输入，其范围与Git源码包不同。完整测试要求见[Testing](Testing.md)。

顶层许可证待定；来源与授权范围见[LICENSE_STATUS](../LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)和[BundledResources](BundledResources.md)。

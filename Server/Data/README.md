# 配套服务端资源

Git提供本目录中的频道脚本、sk.dat、资源解码配置和校验清单，不提供Script.pvf。首次运行前自行提供与客户端一致的PVF（支持自行修改），放到 `Server/Data/Pvf/Script.pvf`；现有本地PVF保留，服务端只读这些输入，不修改客户端资源。

| 文件 | 用途 | Git提供 |
| --- | --- | --- |
| channel_info.etc | 频道请求使用的匹配脚本 | 是 |
| Pvf/Script.pvf | 服务端职业模板、区域等定义；需自行提供与客户端一致的PVF | 否，本地只读输入 |
| Pvf/sk.dat | 此封装PVF的配套文件 | 是 |
| Pvf/Client100Profile.json | 此封装PVF的读取配置；不包含玩家账号数据 | 是 |
| resource-manifest.json | 四个输入的来源大小、SHA256及IncludedInGit标记；PVF摘要仅作参考 | 是 |

从仓库根运行[CHECK_RESOURCES.bat](../../Tool/Commands/CHECK_RESOURCES.bat)可检查四个默认运行输入，PVF只检查存在且非空，另三个默认配套资源检查大小与SHA256。一键启动.bat 和 Tool/Commands/START_SERVER.bat会先做同样的检查，再自动编译、启动。默认布局和修改路径见[Setup](../../Docs/Setup.md)。下载完整仓库后仍须自行补齐PVF，不能只下载源码子目录而漏掉本目录的其他资源。

Git资源例外只覆盖清单中 `IncludedInGit=true` 的三个精确路径与登记字节。Script.pvf由Git忽略，禁止通过 `git add -f` 或修改忽略规则重新跟踪；本地文件不因取消跟踪而删除。此范围不扩展到客户端EXE/DLL、NPK、其他密钥、完整抓包、转储、玩家库或本机配置。读取配置内容不输出到日志。本地修改PVF无需更新清单；修改后重启服务端并保持客户端与服务端版本一致。Host仍检查封装和必需业务字段。

资源来源和许可状态见[配套资源说明](../../Docs/BundledResources.md)与[第三方通知](../../THIRD_PARTY_NOTICES.md)。

# 服务端与客户端分开启动

服务端启动只依赖服务端配置、数据库及服务端资源。服务端机器不需要安装DNF.exe，不读取客户端文件，也不要求匹配启动器、原始抓包或客户端进程。

登录器先点“开启服务端”，再点“启动游戏”时，会复用当前就绪实例：核对进程身份、诊断会话、源码与产物，以及配置、环境覆盖和实际资源内容。匹配时只准备客户端连接，不关闭或重新预热服务端，进度显示“服务端：已复用”；游戏已运行时保留原会话。客户端启动失败只清理此次客户端，保留原服务端。输入已变化或旧回执缺少运行输入摘要时，回到正常关闭、准备和启动流程。日常两个 BAT 入口及在线同步仍先统一关闭。

## 服务端目录

源码运行时以下路径以Server为根，自包含发布时以发布目录为根：

```text
Data/
  channel_info.etc
  Pvf/
    Script.pvf
    sk.dat
    Client100Profile.json
runtime/
  logs/
  next-ready.json
config/
  server.json
  local.json
```

Git提供配套sk.dat、资源解码profile及频道脚本，不提供Script.pvf。源码运行前自行提供匹配客户端的原始PVF到 `Server/Data/Pvf/Script.pvf` 并校验，服务端只读本地副本且不将其加入Git。本地PUBLISH程序包仍可包含已校验的四个运行输入。Resources:ClientProfile是历史字段名，表示PVF封装解码配置，不表示服务器需要客户端程序。具体文件见[配套资源](BundledResources.md)。

按配置说明准备匹配资源及已激活的 MySQL 8.4 schema，再运行 START_SERVER.bat。出现 ResourceReady 和 FoundationReady 后，服务监听本机 7001/10019，独立等待客户端连接。就绪记录含实际逻辑库 ID。参见[配置与运行](Setup.md)。

## 客户端目录

源码仓库的一键启动先打开新版登录器，选择包含 DNF.exe 的完整客户端目录后点击“启动游戏”；同目录须包含 Script.pvf 及配套文件。`-NonInteractive` 与 `-ServerOnly` 直达原脚本流程。服务端缺少PVF时，从该目录校验并准备只读副本；两套工具缺失或损坏时自动成对构建并安装，准备失败就停止启动。也可从仓库根运行 `.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<完整客户端目录>'`，提前编译安装[启动器源码](../ClientTools/Launcher/README.md)和[资源兼容源码](../ClientTools/ResourceCompatibility/README.md)。安装前关闭该客户端。独立启动另复制[ClientTools](../ClientTools/README.md)中列出的工具文件到DNF.exe旁边，双击START_CLIENT.bat；一键启动不需要复制这些脚本。独立入口首次运行自动生成client-launch.local.json，已有配置保留。

客户端脚本不读取服务器的local.json、PVF、源码、DLL、数据库或就绪文件。它只按客户端自己的配置连接已启动的服务器，服务端和客户端的配置不互相复制。启动器兼容投影写在客户端的client-start目录。

当前兼容启动器及业务入口只验收本机127.0.0.1:7001/10019，不将目录分离宣称为已支持远程联机。云端方案结构相同，但还需处理远程地址与频道通知并专项验收。

### 神器装扮城镇特效的配套配置

神兽套装的召唤／骑乘，以及神圣光翼天使套装的召唤／变身，已由合并请求#52接入。当前实现需要服务端`Gameplay:NativeTownProfile140=true`，并使用支持`client.nativeTownProfile140`的配套启动器；桥接选项、就绪回执和服务端必须一致。通过项目入口重新准备桥接后重开游戏，不能只改单端长度。具体入口见[启动器配套说明](../ClientTools/Launcher/README.md)。这不改变服务端可以脱离客户端安装目录独立启动的约定。

这里的限制来自旧启动器的场景兼容读取：原生客户端支持140字节角色头，Legacy71补丁只读取71字节，遗漏后段的动作和形态状态。已有兼容修复恢复这一个读取宽度，保留其他兼容入口，不修改DNF.exe或PVF文件。通用本地配置缺省仍为Legacy71模式，该模式拒绝动作请求；仅启用服务端功能无法使旧读取器获得后段字段。完整云服构建已包含支持此能力的配套启动器，因此生成的`game/config/local.json`默认设置`Gameplay.NativeTownProfile140=true`，由网关和启动会话传递同一能力。沿用旧云服配置时需要合并该字段，并使用配套启动器重新启动游戏；构建脚本不修改正在运行的服务器配置。复核过的服务端替代入口和证据边界见[协议调查](Protocol.md#神器装扮动作的服务端替代路径复核)。

## 可选研究工具

Tool/Commands/LAUNCH_CLIENT.bat、Host --prepare-client与PRECHECK_INPUTS.bat保留历史同机联调/固定原始样本验收能力。它们可能检查本机客户端和固定启动器，属于可选研究路径；普通START_SERVER不调用它们，不以它们的失败判定服务无法独立启动。

服务端PVF读取和联网验证客户端PVF是两项能力。当前实现前者与本机资源预检，不包含客户端上报整份PVF哈希并由服务端强制核对的通用登录机制。

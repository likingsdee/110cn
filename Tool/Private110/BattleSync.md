# 战斗法师演出校准

本地独立测试工具依赖[演出与护石更新](BattleStage.md)。输入是安装该版后的测试副本，PVF 为 `F27E9273`，化身图包为 `09BE0EB4`。短编号均取 SHA-256 前八位。只更新 `Script.pvf` 的动画和挂接记录，沿用测试副本原来的 EXE、图包、音频、技能表和护石数据。客户端和测试服要用相同的 PVF。工具不连接或重启服务器。

## 动画边界

- 煌龙天临在两条落刀路径的原命中帧绘制底部 8 层、后景 11 层和前景 9 层。使用相对施放者向前 176 的落点，去掉旧的脚下划痕和偏远冲击波。保留挥刀轨迹及落地后 720 毫秒的音效。晚期被动对象的攻击框不进入纯绘制层，旧版无法直接使用的着色效果以颜色乘算近似。
- 强袭流星打补偿发射位置的 102 高度。炫纹强压只抬升身体、武器与附加绘制层，保留蓄力等待帧和落地帧。化身站、走、跑的主体移回主动画，给客户端提供角色名定位所需的有效图像边界。步态周期和碰撞范围保持不变。
- 一骑当千碎霸在命中帧独立绘制弧光，补充叠加发光和闪光，覆盖备用与追加动作。攻击框仍由原对象负责。
- 太古星河陨灭保留四段状态、原有命中事件、28 帧特写与队友分支。取消重复绘制的四组本地角色层，收回的图位仅用于天临和空白占位。俯冲与脸部特写错开，前景石块向两侧移。末段按 1422 × 800 的逻辑画幅换算，角色、发光层、星云与终击背景一起缩放。带符号的图层倍率同时作用于坐标，位移需除以新的倍率。构建时逐帧核对终击背景覆盖和半身像下沿。

## 本地重建

从仓库根目录运行。复用上一版构建目录、`BattleMage-UTPro34/text` 的动作文本、`BattleMage-Sync/dragon` 的天临独立导出、`uses.json` 的原图位引用索引和 `allmeta.json` 的图帧边界。后两份索引分别以资源编号、统一小写的 IMG 路径为键。使用经过授权且已经可读的资源。所有资源和生成物均留在仓库外。以下命令用于新的构建目录，已有交付目录请保留。

~~~powershell
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path ../Lab).Path
$fx = Join-Path $lab BattleMage-Sync
$delivery = Join-Path $fx 交付
$csc = Join-Path $env:WINDIR Microsoft.NET/Framework64/v4.0.30319/csc.exe
$env:PYTHONPATH = "$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -B Tool/Private110/battle_sync.py final
if ($LASTEXITCODE) { throw '资源生成或校验失败' }
[void][IO.Directory]::CreateDirectory($delivery)
& $csc /nologo /target:winexe /main:BattleSync /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$delivery\BM-Sync.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$fx\final\pvf.delta,pvf" Tool\Private110\BattleSync.cs Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs "$fx\final\SyncData.cs"
if ($LASTEXITCODE) { throw '切换工具编译失败' }
& $csc /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$fx\CheckSync.exe" Tool\Private110\BattleSyncTest.cs
if ($LASTEXITCODE) { throw '测试编译失败' }
& "$fx\CheckSync.exe" $fx
if ($LASTEXITCODE) { throw '切换和还原验证失败' }
~~~

构建器要求输出子目录尚不存在，并在写盘前校验变更集合、挂接引用、动画事件与图片索引。交付前按 `final/records.json` 在 UTPro 和服务端读取器分别重读变化条目。使用服务端读取器时选 Client110 配置，在独立输入副本验证法师技能目录。

`BattleSyncTest.cs` 在新建的实验目录复制上一版测试样本，调用原安装器和本次嵌入差分，校验安装结果、备份损坏拒绝、回退及原还原链。工具按上版本机清单验证程序，避免依赖某一个测试者的 EXE 哈希。还原时先退回演出与护石更新，再用旧工具逐版回退。

静态校验不覆盖游戏镜头、角色名布局、方向镜像、技能加速后的图层寿命及组队视角。实际游戏需复核上述动作及伤害、消耗和冷却。护石沿用上版，需另做实机验收。

# 战斗法师三技能动画时序

本地差分以[演出校准](BattleSync.md) 的 `3A7956C9` 为唯一输入。图包、游戏程序和上一版还原清单沿用各自测试副本。仅切换 `Script.pvf`，客户端和测试服需要使用同一文件。工具没有远端操作。

## 动画与判定边界

- 112 通过两条旧落刀路径的原有帧触发 DragonSpearD 绘制对象，原版两条消散动画为 840、780 毫秒。原始收招可能早于刀身消退，因此通过独立绘制对象延长画面。原有 28 个落地绘制对象的顺序、坐标、时机和攻击框不变。
- 406 保留原准备、常规、化身及追加分支的命中时钟。按晚期图序重建冲击、弧光、底层和命中效果。NewSword04 主弧光共 12 个 60 毫秒帧，含尾部空帧。超过角色收招时间的纯绘制层从原挂接帧独立播放。620551、2476158 的攻击和事件数据不变。
- 398 按晚期 6600 毫秒的视觉时间线切片，保留旧四段 1900、1500、1400、1400 毫秒的动作。只拆分第二段最后一个无攻击框的 400 毫秒停留，前 240 毫秒保持原锁定事件，后 160 毫秒的起点触发原 28 帧特写。释放旧的第三段特写标记和重复的本地角色图像。其余原事件保留原始帧号、数值和绝对时间。特写在 3240 至 4640 毫秒，半身与星云从 4740 毫秒开始，终击背景从 5820 毫秒开始。最后的前后景动画各 1800 毫秒，队友独立动作不改。
- 末段画面比动作长 400 毫秒。静态检查不能确认客户端是否在收招时强制销毁屏幕对象。还要在游戏内核对镜头遮挡、人物混色、转向、技能速度及组队显示。

## 构建与验证

从仓库根目录运行。使用实验目录内既有的 Stage、Sync、UTPro34 和 Frames 导出及独立样本。构建器要求目标子目录尚不存在。不要覆盖已交付的文件。测试样本来自完成演出校准回退的独立 Stage 副本。编译标识 `BM_TIMING` 使用专属备份后缀 `.bm-before-Timing`，未设置时仍编译旧版校准工具。

~~~powershell
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path ../Lab).Path
$fx = Join-Path $lab BattleMage-Sync
$bt = Join-Path $lab BattleMage-Timing
$ev = Join-Path $lab BattleMage-Frames
$delivery = Join-Path $bt 交付
$csc = Join-Path $env:WINDIR Microsoft.NET/Framework64/v4.0.30319/csc.exe
$env:PYTHONPATH = "$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -B -u Tool/Private110/battle_timing.py pvf
if ($LASTEXITCODE) { throw '生成或结构验证失败' }
[void][IO.Directory]::CreateDirectory($delivery)
& $csc /nologo /target:winexe /main:BattleSync /define:BM_TIMING /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$delivery\BM-Timing.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$bt\pvf\pvf.delta,pvf" Tool\Private110\BattleSync.cs Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs "$bt\pvf\SyncData.cs"
if($LASTEXITCODE){throw 'compile'}
& $csc /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$bt\CheckTiming.exe" Tool\Private110\BattleTimingTest.cs "$bt\pvf\SyncData.cs"
if($LASTEXITCODE){throw 'compile test'}
& $csc /nologo /target:winexe /main:BattleSync /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$bt\CheckLegacy.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$fx\final\pvf.delta,pvf" Tool\Private110\BattleSync.cs Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs "$fx\final\SyncData.cs"
if($LASTEXITCODE){throw 'compile previous version'}
& "$bt\CheckTiming.exe" $bt 2>&1|Tee-Object -FilePath "$bt\switch.log"
if($LASTEXITCODE){throw 'test failed'}
~~~

独立验证采用已有的 Client110 资源读取器。核验清单、旧版读回文本和本地编译的读回工具均在 Frames 实验目录。按 `pvf/records.json` 的路径在 UTPro 另行执行磁盘回读。验证完成后，交付目录只放玩家切换工具与说明。完整 PVF 仅留给管理员。

~~~powershell
$ErrorActionPreference='Stop'
$c=Join-Path $bt read
$inputPath=Join-Path $bt client-check
[void][IO.Directory]::CreateDirectory($c)
[void][IO.Directory]::CreateDirectory($inputPath)
Copy-Item -LiteralPath "$fx\check-final\sk.dat" -Destination $inputPath
Copy-Item -LiteralPath "$bt\pvf\Script.pvf" -Destination $inputPath
dotnet "$ev\read\Read.dll" "$inputPath\Script.pvf" "Server/Data/Client110Profile.json" "$c" "$ev\verify.json" 2>&1|Tee-Object -FilePath "$bt\reader.log"
if($LASTEXITCODE){throw 'read failed'}
if((Get-FileHash "$inputPath\Script.pvf").Hash -ne ((Get-Content "$bt\pvf\records.json" -Raw|ConvertFrom-Json).pvf)){throw 'PVF mismatch'}
python -B Tool/Private110/test_battle_timing.py
if ($LASTEXITCODE) { throw '时序独立回读失败' }
~~~

构建检查逐帧比对图序、时长、混色和翻转参数，校验屏幕边界及挂接关系。独立检查从服务端读取器输出的文本再计算时间，不复用构建器的解析代码。比较基线与成品的事件序列，核对图层跨段拼接和特写时长，输出 `screen.csv` 和 `events.csv`。安装测试拒绝错误基线及已破坏的备份，执行实际差分安装和回退，并校验程序、图包、依赖、上版备份和清单。

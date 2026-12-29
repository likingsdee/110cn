# 战斗法师重做移植最终版

交付对象为已有 C13 或 C14 的独立 PvE 副本。最终版是在核验过的移植基线上一次性合入图标、专用动作、演出和普通炫纹计时兼容。以后保留内部中间构件，交付时只提供同一套完整成果。构建和验证不会部署服务器或操作真实角色。

| 资源 | 对应内容 |
|---|---|
| 参考程序 `2B4E1075` | 以 C14 `565EC97D` 为输入。程序备份链验证通过的其他 B 组副本可以有不同的校验值 |
| Script.pvf `7326ED30` | C14 `9D8E2A39` 上 124 条动作与图层记录、45 条技能记录。客户端和测试服须同版 |
| Exticion 图包 `C3985AC0` | C14 `D0961709` 上更新 6 个图像流，其他位置原样保留 |
| DragonSpearAdvent 图包 | 沿用既有 `30B8E366`，安装前检查 |

### 文件和兼容边界

- 使用用户提供的 34.3.5.6 本地素材及 UTPro 导出。202612191655.mp4 用作正确动作的抽样对照，录像没有包含全部动作。沿用原有读写器和前期生成文件。没有在分发包中放入完整程序、客户端配置、完整 PVF 或 NPK。
- 升级器先按原有 C6 前与 C10.1 前备份校验当前副本；从 C13 升级时在内存中顺序应用 C14 和最终程序变化。只在输入文件与来源一致时准备候选文件，校验输出再切换，失败时尝试按相反顺序恢复。支持还原到实际来源版本。C13 与 C14 的备份不会被此次还原删除。
- 三个成品文件必须配套。未更改服务器代码、协议、数据库、账号或原客户端。服务端数据仅需要同一份 Script.pvf。工具不自动上传、启动或重启。既有代码的进程检查和确认框适用于实际切换，固定 Lab 夹具只验证文件流程。
- 项目中其他任务同时有变更，修改仅涉及专用工具、战法离线模块和对应知识库流程。图标与觉醒脚本依赖同一张扩展效果图包，炫纹的程序与回放需配套合入。

### 改动

1. 53 个技能按表复核。45 个专用项目用原始 868 项图集。8 个项目需要换帧，其余 37 个沿用对应编号。技能 3、4、12、14、146、147、210、212 仍使用共用图表。大图包采用保留索引的固定位置写入，导入前检查来源摘要、目标长度和路径。占用旧高亮位置 1、未被 C14 脚本引用的 13、19、20、21、26。全档查出 Yuna01 至 Yuna03 仍有法师和剑士引用，三处均保留。技能页图标与新姿势图位已通过本地资源读取，运行中动态拼接路径仍需实机观察。
2. 使用 C14 的真实人形动作和 174 帧身体、武器、光层。太古神光保留父动作，复用 8 帧起手、13 帧转身、9 帧收招。第三觉醒后的第一觉醒使用晚期剑身与人物形态，化身状态下第 11 帧攻击和第二阶段交界保持一致。二觉两条路径分别使用新主体及两层光效。三觉以晚期 6600 毫秒演出为来源，按镜头和原四段时钟裁切并缩放延时，分开处理局部人物、队友和屏幕层。保留原攻击框、位移、音效、事件与场景切换回调。动画切片适配 110 旧端，不承诺新版独有着色器或全屏效果逐像素一致。保留未三觉的原分支和特殊模式。
3. 重新命中时普通发射仍锁住的模拟现象，在 C14 以 600 毫秒延迟写入可复现。最终版只在同一角色、房间、对象与同一轮超级计时内识别重复写入。最多观察 1500 毫秒，要求两者长计时相同、到期相差不超过 16 毫秒。恢复普通发射原计时一次，保留同次命中互斥、正常半秒冷却和独立长计时。实机传播路径未观测。
4. 技能树、技能 ID、旧等级、SP/TP 规则和赠送逻辑保持原样。36、39、40、67、128 继续保留旧技能入口，320 沿用旧成本与成长，321、396 继续展示引导连线且不强加晚期新前置。避免改变存量角色的退点金额和可编辑性。未迁移存档。

### 复现

在 server 目录，以之前 C13 和 C14 的完整私有 Lab 构件、BattleMage-UTPro34 导出、C9 图包索引、同一套 NASM、Python 和 .NET 环境构建。设置 `$images` 为 34.3.5.6 的 ImagePacks2。构建器只接受新的 Lab/BattleMage-Final 子目录，须保留原交付文件。

~~~powershell
$ErrorActionPreference="Stop"
$lab=(Resolve-Path ../Lab).Path
$out=Join-Path $lab BattleMage-Final
$env:PYTHONPATH="$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -B Tool/Private110/battle_final.py "$out/pvf" $images
if($LASTEXITCODE){throw 'Final build failed'}
python -B Tool/Private110/test_battle_final.py "$out/pvf"
if($LASTEXITCODE){throw 'Final animation verification failed'}
python -B Tool/Private110/test_battle_final_icons.py $images
if($LASTEXITCODE){throw 'Icon verification failed'}
$ErrorActionPreference="Stop";$src="$lab\BattleMage-C13\pvf\DNF.exe";$dst="$out\pvf\DNF.exe"; & {
python -B Tool/Private110/test_battle_fourteen_dash.py $src $dst
if($LASTEXITCODE){throw "dash"}
python -B Plugins/BattleMage110/test_battle_fourteen_shift.py $src --candidate $dst
if($LASTEXITCODE){throw "shift"}
python -B -c "from pathlib import Path;from test_battle_final_chaser import verify;verify(Path(r'$dst').read_bytes())"
if($LASTEXITCODE){throw "chaser"}
} *>&1|Tee-Object "$out/regression.log"
$ErrorActionPreference='Stop'
$pvf=Join-Path $out pvf
$delivery=Join-Path $out 交付
$tool=(Resolve-Path Tool/Private110).Path
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/platform:x64','/codepage:65001','/optimize+','/warnaserror+','/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll')
foreach($item in @('PrecenciaTrial','PrecenciaResources','PrecenciaSix','PrecenciaSeven','ChaserEight','ChaserEightOne','ChaserEightTwo','BattleTen','BattleTenOne')){$flags+=Join-Path $tool "$item.cs"}
$flags+=@("$lab\BattleMage-C10\BattleNineWindows.cs","$lab\BattleMage-C8.3\ChaserPress.cs","$lab\BattleMage-C8.3\ChaserWindows.cs","$lab\BattleMage-C8.3\ChaserRevision.cs")
$flags+=@("$tool\BattleFinal.cs","$lab\BattleMage-C13\pvf\C13Data.cs","$lab\BattleMage-C14\pvf\C14Data.cs","$pvf\FinalData.cs")
foreach ($name in 'pvf13','pvf14','art13','art14'){$flags+="/resource:$pvf\$name.delta,$name"}
[void][IO.Directory]::CreateDirectory($delivery)
& $csc /target:winexe /main:BattleFinal "/out:$delivery\BM-Final.exe" @flags
if($LASTEXITCODE){throw 'Final build failed'}

~~~

完整记录在 Lab/BattleMage-Final 内。实装回读另检验 85 个主动作、554 个直接特效绑定、160 条天临装扮和武器轨，以及 3 次觉醒和太古神光的交界时钟。tree/TreeCheck.ps1 使用离线技能目录和合成角色比较 C13 与最终文件，结果按完整 PVF 散列保存。TrialCheck.cs 只处理新建的 fixture13、fixture14 两个固定目录，加载交付程序实际类型执行校验、切换、损坏备份拒绝和恢复。客户端实际窗口、账号及联机验收未运行。

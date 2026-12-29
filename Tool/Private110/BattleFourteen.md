# 战斗法师 C14 独立 PvE 测试

本次以测试反馈的 EXE `43E48846`、PVF `8996535C` 标记 C13。实验室能重建的程序为 `CA7B5BF4`，没有拿到反馈方的完整程序。安装器用测试目录原有 C6、C10.1 前的程序备份逐步重建并比对整个 C13，允许备份链可验证的版本。出现差异即退出。C14 的参考程序为 `565EC97D`、PVF 为 `9D8E2A39`、化身图包为 `D0961709`。三个文件必须配套，客户端不能单独切换 PVF。服务端只需配套 PVF。本轮只操作 Lab，未部署。

## 动作和图层

- 以 202612191655.mp4 为正确动作参考。约 6 秒是人形天临，约 11 至 13 秒是化身站走，约 18 至 20 秒展示使徒之舞。该片未展示全技能。
- 从用户的 34.3.5.6 装备图包匹配三组 174 帧、500 像素画布的图像。依据包括外观、画布、帧号、武器姿势与外部装备登记。按完整 IMG 流散列固定来源。将三个流放进独立测试图包已停用的旧模型槽 0、2、3，剩余容量填零。目录、名称及其他图像保持原样。旧版加载器是否接受这些槽位中的新素材有待实机确认。
- 63 个动作按晚期人形导出或 C13 同名人形动作取姿势，组合动作按阶段拼接，保留原父动作及回调。站姿 14 至 17、行走 0 至 9、跑动 18 至 21。保留原始画布锚点、大小和转角。时间按 C13 的父动作拟合。全动作对照见 Lab/pvf/records.json。替换覆盖常规化身战斗动作，未重写单独的变身演出、觉醒专用镜头、特殊模式及全部残影。动作映射和穿插时机需实测。
- 天临人形起手回到 57 号位原有外观目录，起手和收招各同步 64 条装扮轨和 16 条武器轨。C13 起手绑定在化身目录，普通目录缺少同名的 ALS。改为由装备层显示刀光，武器种类、空手、附加扫光和握点需复核。化身按原 400 毫秒起手及其后 350 毫秒预挥划分 6+5 个人形姿势，沿用命中帧 7，接入人形冲击波和下劈。保留控制器和判定。没有改 C13 的 SP、TP、技能等级、图标及技能消耗表。
- 364 条记录的归档回读包括父动作、技能表保护项、图层、攻击框、时长、站走和握点所用图位。不得据此宣称实际外观、SP 存量或服务端结算已验收。

## 程序兼容

- 草人 3 在战法常规等级表读取 416 被动，基础冷却减 5 秒后才走原倍率，不追改已有计时。模拟引用列不足时可以复现 C13 现象，尚未采集反馈方运行时数据。
- 煌龙天临 112 在起手阶段接受前向补按。锁定一次启动，保留原有命中、收招、碰墙和打断清理。连按与变身不应造成第二次位移。
- 新命中后普通发射被锁的反馈与同一命中机会互斥分开验证。仅在超级实际发射后的首次普通刷新发现 39 原本不超过 500 毫秒的计时被同步成 123 的长冷却、两者到期相差不超过 16 毫秒时，恢复 39 自己的计时。保留原先未到期的冷却。后续帧再写入或只有图标变灰等情形有待实机核验。保留 395 索敌与 397 减冷。
- 代码和文件差分仅适配隔离测试分支，需配套合入。无服务端、协议、存档、数据库或启动器发布依赖。回退由同一工具同时恢复三份文件。

## 构建

从 server 目录运行，需现有 C13 实验构件、34.3.5.6 本地素材、BattleMage-UTPro34 导出、NASM 和同一套离线 Python 依赖。使用新输出目录。例中 `$images` 指向 34.3.5.6 的 ImagePacks2。

~~~powershell
$lab=(Resolve-Path ../Lab).Path
$out=Join-Path $lab BattleMage-C14
$env:PYTHONPATH="$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -B Tool/Private110/battle_fourteen.py "$out/pvf" $images
if($LASTEXITCODE){throw 'C14 build'}
$ErrorActionPreference="Stop";$src="$lab\BattleMage-C13\pvf\DNF.exe";$dst="$out\pvf\DNF.exe"; & {
python -B Tool/Private110/test_battle_fourteen_dash.py $src $dst
if($LASTEXITCODE){throw "dash"}
python -B Plugins/BattleMage110/test_battle_fourteen_shift.py $src --candidate $dst
if($LASTEXITCODE){throw "shift"}
python -B -c "from pathlib import Path;from test_battle_fourteen_chaser import verify;verify(Path(r'$dst').read_bytes())"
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
$flags+=@("$tool\BattleFourteen.cs","$lab\BattleMage-C13\pvf\C13Data.cs","$pvf\C14Data.cs","/resource:$pvf\from13.delta,from13","/resource:$pvf\art13.delta,art13")
[void][IO.Directory]::CreateDirectory($delivery)
& $csc /target:winexe /main:BattleFourteen "/out:$delivery\BM-C14.exe" @flags
if($LASTEXITCODE){throw 'C14 build failed'}

~~~

分发仅含已编译的差分工具、说明和测试表。工具不含完整版客户端、图包或 PVF。Lab 独立验证入口使用同一切换器，仅对固定的合成副本进行安装、备份损坏拒绝及回退核验。发布版保留进程检查和确认框。

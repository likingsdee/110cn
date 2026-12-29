# 战斗法师 C13 测试副本

C12 遗留的四项 PvE 行为与战法 SP、TP 兼容。只改变离线测试副本的 DNF.exe 和 Script.pvf。安装工具不启动游戏，不连接服务器。用户自行安排客户端与测试服同版后验证。未修改服务端代码、数据库和角色存档。

## 工作范围

- 112 煌龙天临只在地面起手采样一次前方向。借用落花掌的 X 速度 500、制动 800 和 625 ms 上限。第三阶段命中或提前退出时清理本次速度组合。保留 C12 单次终结、刀光与形态切换。真实前移距离、地形和联机位移待测。
- 395 太古之力保留原有效命中目标和普通炫纹已用窗口。没有有效命中时，由玩家所在场景筛选 800 像素内的存活敌对怪物。按最大生命值、距离、场景顺序选取。施放授权后再次取目标。若目标恰在授权后全部消失，会停止发射。已授权的消耗和冷却需实测。距离和排序为本次适配值。
- 397 太古化身按 39 和 123 的投射物登记，命中后按本人及投射物地址消费一次。只接受原本的本地命中分支。根据晚期静态表末两项，每次减 1000 ms，每轮上限 40000 ms，最多减至当前剩余为零。保留副计时和已有主计时修正。32 个待命中记录只保存地址用于比对。对象重建时清理，换轮按原技能主计时重启识别。多目标按每颗有效投射物一次处理。
- 416 实战型替身草人使用未列入任何技能表的旧取消技能记录。15 级，0 SP，上限 1 级，要求替身草人 1 级。学会后站立可用主动快捷键，保留原受击和倒地入口。使用后不留草人，直接获得 5 秒双速，跳过原无敌计时并清空瞬移后的僵直。通过 3 号原生引用技能配置缩短 5 秒基础冷却。没有开放任意攻击中强制中断。未学、缺槽、非战法均走原流程。复用技能 3 图标。
- 34.3.5.6 的 SP 44 项、TP 18 项按实际导出布局映射。旧树额外保留 15 个 SP 和 7 个 TP 入口，确保旧角色可查可退。仅允许原三觉占位对共享格子。321 和 396 沿用 C12 的学习校验，树上绘制 10 到 321 到 396 的引导线。服务端会复核整个存档的前置，直接加必修条件会锁住旧配点。其他分支、职业初始赠送、35 和 36 取高、39 和 40 的旧入口及 320 成长不变。
- 沿用 C12 的 398 按旧分段折算和 406 斩击单列，保留原控制与动作。未验证晚期原版的精确分段、图层握点、护石和攻速边界。仅限独立 PvE 试验，不主张决斗场等价。

## 构建与验证

在 server 目录中运行。需要原有 .NET Framework x64、.NET 10 测试程序集、Python 3.11、NASM、Unicorn 及本地 C12、C11、C10.1 参考数据。Lab 中的两份 mage 树文本来自已打开的 34.3.5.6 文档，按 SHA-256 锁定。参考程序为本地复现的 C10.1 测试程序。请使用新输出目录。构建会核验基线、读回全部归档差分、核对角色树、回放两条超级炫纹路径及历史关键分支。

~~~powershell
$ErrorActionPreference="Stop"
$lab=(Resolve-Path ../Lab).Path
$out=Join-Path $lab BattleMage-C13
$env:PYTHONPATH="$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -u -B Tool/Private110/battle_thirteen.py --output "$out\pvf"
if($LASTEXITCODE){throw 'C13 build'}

$ErrorActionPreference='Stop'
$ref="$out\ref\DNF.exe"
$next="$out\pvf\DNF.exe"
python -B Tool/Private110/test_battle_thirteen_dash.py $ref $next
if($LASTEXITCODE){throw "dash"}
python -B Plugins/BattleMage110/test_battle_thirteen_shift.py $ref --candidate $next
if($LASTEXITCODE){throw "shift"}
python -B Plugins/BattleMage110/test_battle_thirteen_target.py $ref --candidate $next
if($LASTEXITCODE){throw "target"}
python -B Plugins/BattleMage110/test_battle_thirteen_timer.py $next
if($LASTEXITCODE){throw 'timer'}
& .\Tool\Private110\TestBattleThirteenCatalog.ps1
$ErrorActionPreference="Stop"
$lab=(Resolve-Path ../Lab).Path
$out=Join-Path $lab BattleMage-C13
$pvf=Join-Path $out pvf
$delivery=Join-Path $out 交付
[void][IO.Directory]::CreateDirectory($out)
$tool=(Resolve-Path Tool/Private110).Path
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/platform:x64','/codepage:65001','/optimize+','/warnaserror+','/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll')
foreach($item in @('PrecenciaTrial','PrecenciaResources','PrecenciaSix','PrecenciaSeven','ChaserEight','ChaserEightOne','ChaserEightTwo','BattleTen','BattleTenOne')){$flags+=Join-Path $tool "$item.cs"}
$flags+=@("$lab\BattleMage-C10\BattleNineWindows.cs","$lab\BattleMage-C8.3\ChaserPress.cs","$lab\BattleMage-C8.3\ChaserWindows.cs","$lab\BattleMage-C8.3\ChaserRevision.cs")


$flags+=@("$tool\BattleThirteen.cs","$pvf\C13Data.cs","/resource:$pvf\from12.delta,from12","/resource:$pvf\from11.delta,from11","/resource:$pvf\from101.delta,from101")

[void][IO.Directory]::CreateDirectory($delivery)
& $csc /target:winexe /main:BattleThirteen "/out:$delivery\BM-C13.exe" @flags
if($LASTEXITCODE){throw 'C13 build failed'}
~~~

安装器从 C6 和 C10.1 安装过程中保留的两份程序备份重建本机基线，逐段核对切换位置，同时生成两份 .bm-before-C13 回退文件。测试覆盖 C12、C11、C10.1 各自安装和还原，拒绝损坏备份。专用回放入口仅处理 Lab 下的测试样本，正式工具保留进程检查。发布内容只含测试差分、说明和验收表。没有分发完整程序、PVF、NPK 或配置。

知识库依据为同一 C12 参考 SHA-256、静态指令和测试回放。原 REA 目录在本机不可用，定向核对使用 Capstone。未实机启动，界面未观察。实际按键、同步、计时和伤害须由测试组确认。

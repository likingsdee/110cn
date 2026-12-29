# 战斗法师 C12 内部候选

独立的 PvE 测试副本从 C10.1 或 C11 直接切换。工具只更新 Script.pvf，配套程序和两份图包保持原样。基线为 C10.1，同一份候选分别对两个输入生成差分。只读打开已安装的测试程序及 C10.1 安装时留下的程序备份，按原升级逻辑在内存比对完整程序。回退使用本轮实际来源的 PVF 备份。

## 功能边界

- 保留 C7 变身输入和使徒之舞、C8.3 产球与判定、C10.1 武器精通和煌龙天临单段结算。只读引用用户提供的晚期动作文本和测试图包。
- 普通化身动作把实体身体交给附加层绘制，角色主轨保留事件与碰撞。太古神光按晚期 13 个有图帧重建三层，末帧另保持 62 ms 适应旧召唤时长。其他姿态按低版本时序适配。
- 煌龙天临人形准备使用原 EX 已跳过的连刺 C 主轨和 ALS 槽位。仅修改动作表中技能 112 的准备项，保留旧终结帧和判定。刀身两层并行，15 条 EX 旧轨道不再出图。化身刀柄坐标仍为估算。
- 123 的常规攻击列按晚期 70 级数据映射，保留原七列读法、命中机会和多球系数，移除 40 号前置。10 和 395 分别同步一项常规静态参数。原 3 号草人仅给转职 3 添加冷却覆盖。69、398、406 的处理和折算依据见数值模块及独立验证器。
- 保留 36、39、40、320 的旧存档和联动，未强加 321、396 的新增前置。服务端在加点时会复核已学技能的全部前置，直接添加条件可能使旧角色无法加点。未提供存档迁移。406 的旧控制和旧分段动画仍在，第二伤害列为零。398 按推定的晚期总倍率重分给旧段数。
- 仍缺 416 独立被动及其完整行为、395 无命中索敌、397 命中减冷却、112 前方向移动。现有离线规则计算和表格不能代替游戏中的目标查询、命中回调或移动处理。未通过全逻辑验收。

## 离线构建

工作目录为 server，要求 Python 3.11、.NET Framework x64、原有差分生成物和相邻 Lab 中两份基线及已核验的 UTPro 文本。输出目录必须是新的独立 Lab 子目录。不要启用 Python 优化标志，回读验证使用断言。

```powershell
$lab = (Resolve-Path ../Lab).Path
$out = Join-Path $lab BattleMage-C12
$env:PYTHONPATH = "$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
python -B Tool/Private110/battle_twelve.py --output "$out\pvf"
if ($LASTEXITCODE) { throw 'C12 resources' }
python -B Tool/Private110/test_battle_twelve_levels.py --candidate "$out\pvf\Script.pvf" --output "$out\levels"
if ($LASTEXITCODE) { throw 'C12 tables' }
$ErrorActionPreference="Stop"
$lab=(Resolve-Path ../Lab).Path
$out=Join-Path $lab BattleMage-C12
$pvf=Join-Path $out pvf
$delivery=Join-Path $out 交付
[void][IO.Directory]::CreateDirectory($delivery)
$tool=(Resolve-Path Tool/Private110).Path
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags=@('/nologo','/platform:x64','/codepage:65001','/optimize+','/warnaserror+','/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll')
foreach($item in @('PrecenciaTrial','PrecenciaResources','PrecenciaSix','PrecenciaSeven','ChaserEight','ChaserEightOne','ChaserEightTwo','BattleTen','BattleTenOne','BattleTwelve')){$flags+=Join-Path $tool "$item.cs"}
$flags+=@("$lab\BattleMage-C10\BattleNineWindows.cs","$lab\BattleMage-C8.3\ChaserPress.cs","$lab\BattleMage-C8.3\ChaserWindows.cs","$lab\BattleMage-C8.3\ChaserRevision.cs","/resource:$pvf\from11.delta,from11","/resource:$pvf\from101.delta,from101","$pvf\C12Data.cs")
& $csc /target:winexe /main:BattleTwelve "/out:$delivery\BM-C12.exe" @flags
if($LASTEXITCODE){throw 'C12 build failed'}
Get-FileHash -LiteralPath "$delivery\BM-C12.exe" | Select-Object -ExpandProperty Hash
```

## 验证

保留有参考版 C10.1 测试副本时，可在上述相同环境运行以下回放。技能读取由候选表提供数据，游戏内的最终伤害计算仍用测试替身。输出中 OPEN 表示已重现的功能缺口。

```powershell
python -B Tool/Private110/test_battle_twelve_replay.py --fixture "$out\fixture\DNF.exe" --candidate "$out\pvf\Script.pvf"
```

- 组装后用实际读取器回读归档和变更清单，检查受保护记录、图层引用、原动作事件、常规等级与决斗场覆盖。另以服务端 LocalSkillCatalog 对比职业 3 的技能登记和前置。
- 两条升级路径分别在独立副本上测试安装、备份、还原和 EXE 不变，验证损坏备份时拒绝。把进程检查与副本切换分开测试时，只允许专用测试入口访问测试目录。交付版始终调用原进程检查。
- 服务器与测试客户端必须同版。该候选不自动发布、同步或启动游戏。游戏内的形态显示、伤害、控制、护石、攻速与联机表现需要另行确认。

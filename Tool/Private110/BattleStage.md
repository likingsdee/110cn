# 战斗法师最终版的演出与护石更新

本地构建以最终版 PVF `7326ED30`、化身图包 `C3985AC0` 和对应的测试程序为输入。测试工具相互依赖，程序、PVF 和图包必须配套。升级工具也核对音频清单和两个声音包。测试服运行时只需与测试端相同的 PVF。没有服务端逻辑、物品编号、协议或存档迁移。

## 模块

- `battle_stage.py` 生成差分。检查每个模块的写入集合，只允许音频最后叠加到 620004、620551、632675。旧客户端和原始资源不作为输出目标。
- `battle_stage_motion.py` 负责地裂和常规化身动作。蓄力和位移以已有主动作的帧为准，保留跳帧、碰撞框及特殊回调。
- `battle_stage_second.py` 对应一骑当千的 AvatarFinish。人形命中由 2476158 的攻击框承接，化身由 620551 承接。保留两个原时钟，允许减弱原闪光。
- `battle_stage_cinema.py` 在实际的四个状态时钟上切分三觉演出，单独适配 1526022 的 28 帧过场。独立的前景、背景和队友分支不重复触发技能命中。使用配套图包的保留图位和 15 项额外素材。完整结果用 UTPro 校验。改动图包目录必须重新用 UTPro 的 NpkSafePatchEngine.ComputeStandardHeaderHash 生成目录摘要，重做完整包校验和回读。
- `battle_stage_chaser.py` 和同名汇编在原动作表末尾增加飞行、碰撞两项。直接复用 123 旧蓄力已退役的右侧视觉记录。五种人形炫纹和化身炫纹分别保留原攻击框、计时与末帧。正值发射参数标记一次本地显示。只记录对象身份，重用、普通发射或命中时撤销。未改发射判定、技能数据或冷却链。非标准演出分支、远端视角需要单独检查。
- `battle_stage_talisman.py` 与同名汇编只为两件指定护石使用 112 历史全零的辅助列，复用原计时，默认路径保持不变。基础储存二次，回充时间按原计时的一半计算。冷却开始、命中或中断与已有角色实例关联。没有新增图标层数计数器。
- `battle_stage_voice.py` 生成单独的语音事件与映射。VoiceStage 采用原始清单编码，保留非目标配置，仅在缺项时按完整目录兼容条件替换音频包。BattleStage 按备份链核对程序，通过本地清单进行切换和恢复。
- `Plugins/BattleMage110/test_battle_thirteen_timer.py` 对带新显示入口的程序多映射一个测试页，继续使用原接触和计时断言。项目约定的 REA 运行目录在当前环境缺失，定点证据来自已知版本代码、Capstone 和离线 Unicorn，见 110CN 知识库。

## 复现与检查

在 server 目录运行。需要同一私有 Lab 的 Final 成果、晚期只读导出和已验证的图像与声音资源。将 `$images` 指向用户提供的晚期 ImagePacks2。输出目录须为新的目录。保留已经交付的目录和回滚文件。

~~~powershell
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path ../Lab).Path
$out = Join-Path $lab BattleMage-Stage
$env:PYTHONPATH = "$lab\BattleMage-C6\deps;$lab\BattleMage-C8.1;$(Get-Location)\Tool\Private110;$(Get-Location)\Plugins\BattleMage110"
$dest = Join-Path $out pvf
python -B -u Tool/Private110/battle_stage.py $dest $images
if ($LASTEXITCODE) { throw '资源组装失败' }
python -B -u Tool/Private110/test_battle_stage.py "$dest/DNF.exe"
if ($LASTEXITCODE) { throw '回放失败' }
python -B Tool/Private110/test_battle_fourteen_dash.py "$lab/BattleMage-C13/pvf/DNF.exe" "$dest/DNF.exe"
if ($LASTEXITCODE) { throw '位移回归失败' }
python -B Plugins/BattleMage110/test_battle_fourteen_shift.py "$lab/BattleMage-C13/pvf/DNF.exe" --candidate "$dest/DNF.exe"
if ($LASTEXITCODE) { throw '替身回归失败' }
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$out/Compile.ps1" -Test
if ($LASTEXITCODE) { throw '安装和还原失败' }
~~~

同目录的 `TrialCheck.cs` 只在新建的 Lab 夹具中调用实际交付程序，使用模拟缺项的音频输入。实际用户程序、装备修正后的数值、客户端渲染与混音不能由这些断言证明。

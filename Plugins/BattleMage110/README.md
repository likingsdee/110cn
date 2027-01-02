# 110CN 战法兼容验证

## 从 C8.2 耗蓝对照版升级到 C8.3

[C8.3 离线工具](../../Tool/Private110/ChaserEightThree.cs)只切换独立测试副本的程序。资源沿用 `642B7941` 或 `4450E894`，测试服保持相同版本。先退出游戏和登录器，保留历代程序备份，选择测试副本的 `DNF.exe` 并核对目录。再次运行恢复 C8.2。新增的 `.bm-before-C83` 只备份本次切换前的程序。

强压首次通过施放检查且缺球时沿用原有补球。若生成后缓存已增加，本人可用球数仍为零，[测试差分](chaser_eight_three.asm)短暂记录这一次输入。等下一次技能更新，核对角色、场景、动作、施放资格和实际球数。球已可用时清除记录，重新进入原判定，最多尝试一次。资格被拒、超时或动作变化时取消。重复按键不会延长等待或反复补球。超级炫纹继续原流程。

等待上限取 250 毫秒和 32 次检查中先到的一项。记录只服务本地受控角色，保存的地址仅用于比较。实际按本人当前可用的炫纹计数，无法区分同一时间由自动炫纹生成的球。见[数量缓存和施放顺序](../../Docs/110CN/protocol-db/overrides/zz_20261218_battlemage_c83.json)。程序差分使用原有代码段和数据段末页中已核验的空白，增加两个段的虚拟长度，文件大小和段访问权限保持原样。版本、备份或预期内容不符时停止。

### C8.3 构建与回放

依赖 C8.2 程序和此前的完整构建链。在独立输出目录生成 C8.1 构建步骤中的 `ChaserWindows.cs` 和 `ChaserRevision.cs`。以下 `$c82Exe` 为参考程序 467D5DC9。无需重新生成资源。

```powershell
python Tool/Private110/build_chaser_eight.py --press $c82Exe "$out\ChaserPress.cs"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:ChaserEightThree "/out:$out\BM-C83.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs Tool\Private110\PrecenciaSeven.cs Tool\Private110\ChaserEight.cs Tool\Private110\ChaserEightOne.cs Tool\Private110\ChaserEightTwo.cs Tool\Private110\ChaserEightThree.cs "$out\ChaserPress.cs" "$out\ChaserWindows.cs" "$out\ChaserRevision.cs"
python Plugins/BattleMage110/test_chaser_eight_three.py $c82Exe
```

可加 `--installed` 和已安装的参考程序路径逐字节对照。跨次更新回放使用模拟时间、生成结果、场景和许可，覆盖补球晚到、一直未到、失去资格、切换动作、重按和球被消耗。进图后仍需确认按一次能否完成一次强压、实际蓝耗和冷却。

## 从 C8.1 说明版升级到 C8.2

[离线工具](../../Tool/Private110/ChaserEightTwo.cs)只处理独立测试副本。退出游戏和登录器，保留历代备份，选择副本的 `DNF.exe`。第一问默认“否”，只换程序。仅当测试服已配套右列资源时选“是”。工具不会连接服务器。再次运行还原 C8.1 说明版，改选另一种安装方式前先还原。

| C8.1 说明版 | C8.2 只换程序 | C8.2 普通炫纹耗蓝对照 |
| --- | --- | --- |
| `6AFCC8D9` | `6AFCC8D9` | `642B7941` |
| `DB8A22AD` | `DB8A22AD` | `4450E894` |

- [按职业检查球数](../../Docs/110CN/protocol-db/overrides/zz_20261218_battlemage_c82.json)时，允许强压和超级炫纹在球数非负时继续检查。查询本身不产球。后续补球、耗球、命中窗口、倍率和 C7 变身沿用原流程。是否每种玩家输入都经过这道检查仍待实测。
- [可选资源](../../Tool/Private110/chaser_eight_text.py)仅把主动炫纹本体 320 的两个耗蓝参数从 12、140 改成与原发射 39 一样的 0、0。分别测同等时长的普攻、普攻加原发射、普攻加炫纹本体，排除自动炫纹和自然回复的影响。实扣来源尚未确认。
- 依赖 C8.1 的构建链和备份。安装工具从已校验的 C5 程序顺序推导后续版本，核对 C8.1 安装前的 `.bm-before-C81` 及现有程序。新备份后缀为 `.bm-before-C82`。程序和资源按完整 SHA-256 比对。旧工具的可选构建参数保持默认。

### C8.2 构建与回放

沿用 C8.1 的工具链，在独立输出目录重新生成下文的 `ChaserWindows.cs` 和 `ChaserRevision.cs`。以下 `$text6`、`$text7` 分别指向 DB8A22AD、6AFCC8D9 的说明资源，`$textExe` 指向对应参考程序 E39D54EA。

```powershell
python Tool/Private110/chaser_eight_text.py --mana --source $text6 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\PVF-DB8A22AD"
python Tool/Private110/chaser_eight_text.py --mana --source $text7 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\PVF-6AFCC8D9"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:ChaserEightTwo "/out:$out\BM-C82.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\PVF-DB8A22AD\mana.delta,c6" "/resource:$out\PVF-6AFCC8D9\mana.delta,c7" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs Tool\Private110\PrecenciaSeven.cs Tool\Private110\ChaserEight.cs Tool\Private110\ChaserEightOne.cs Tool\Private110\ChaserEightTwo.cs "$out\ChaserWindows.cs" "$out\ChaserRevision.cs"
python Plugins/BattleMage110/test_chaser_eight_two.py $textExe
```

可加 `--installed` 和装好 C8.2 的参考程序路径逐字节比较。测试执行职业分派和数量条件的原指令，模拟计数返回值，另行回放 C8.1 的施放路径。不覆盖完整游戏循环及服务端。

## 从 C8 配套版升级到 C8.1

[离线切换工具](../../Tool/Private110/ChaserEightOne.cs)接受 C8 配套版的独立副本。保留历代备份，退出游戏与登录器，选择测试目录的 `DNF.exe`。第一问默认选“否”，只换程序。选“是”会另行更新本地中文说明，仅适用于测试服已同步对应说明资源的情况。再次运行恢复原 C8 组合。

| C8 配套资源 | 只换程序 | 同时换说明 |
| --- | --- | --- |
| `6DC9D242` | `6DC9D242` | `6AFCC8D9` |
| `009A5E5B` | `009A5E5B` | `DB8A22AD` |

- [程序差分](chaser_eight_one.asm)建立在 C8 上。清空待发列表也写回零，命中产球前复核本人待发数。保留原定时产球及动作排除条件。技能列表刷新时解除强压的球数限制。超级炫纹同时更新首颗弹体的攻击模板与已复制的攻击字段，沿用 C8 测试倍率。
- 共用施放路径只改原 BL 检查之后的 6 字节。对已允许的请求，逐层匹配返回位置和技能号，仅两个输入点可进入补球。按实际缺口逐次请求。数量没有增加时走原拒绝分支，不排队、不自动重按。其余技能和不同来源的同号请求延续原判断。依据见[数量刷新与攻击记录复制](../../Docs/110CN/protocol-db/overrides/zz_20261218_battlemage_c81.json)。安装前依次核对程序、原指令与相关栈帧，版本变化后需重新验证。
- [可选文本差分](../../Tool/Private110/chaser_eight_text.py)更新中文技能表中 6 个词条，移除旧旋转攻击和爆炸范围的两个面板占位绑定。保留伤害表、学习数据和 C7 变身资源。

### C8.1 构建与回放

使用下文 C8 的工具链和参考副本。另备 C8 参考程序 `$pairedExe`（ED3F64AF）、对应 009A5E5B 和 6DC9D242 两份原资源 `$pvf6` 与 `$pvf7`。在客户端外的空目录构建。

```powershell
python Tool/Private110/build_chaser_eight.py $refExe "$out\ChaserWindows.cs"
python Tool/Private110/build_chaser_eight.py --revision $pairedExe "$out\ChaserRevision.cs"
python Tool/Private110/chaser_eight_text.py --source $pvf6 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\PVF-009A5E5B"
python Tool/Private110/chaser_eight_text.py --source $pvf7 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\PVF-6DC9D242"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:ChaserEightOne "/out:$out\BM-C81.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\PVF-009A5E5B\tooltip.delta,c6" "/resource:$out\PVF-6DC9D242\tooltip.delta,c7" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs Tool\Private110\PrecenciaSeven.cs Tool\Private110\ChaserEight.cs Tool\Private110\ChaserEightOne.cs "$out\ChaserWindows.cs" "$out\ChaserRevision.cs"
python Plugins/BattleMage110/test_chaser_eight_one.py $pairedExe
```

可追加 `--installed "$client\DNF.exe"` 核对已安装的参考副本。回放执行局部指令，模拟资格检查结果、场景和生成服务。实际收费、出球时序、伤害、跨职业施放、说明显示与联机仍需实测。

## 从 C7 升级到 C8

[C8 切换工具](../../Tool/Private110/ChaserEight.cs)只处理有完整程序备份的独立 C7 测试副本。关闭游戏和登录器，选择测试目录中的 `DNF.exe`。保留从 C5 至 C7 的所有备份。工具从 B 组原始备份识别版本，经 C5、C6 和 C7 推算程序全文件摘要，逐段核验旧指令。再次启动工具可恢复原 C7 组合。切换期间不要修改目录或启动游戏。

| 原有 C7 资源 | 第一问选“否” | 第一问选“是”所需测试服资源 |
| --- | --- | --- |
| C6 光效 `42ED264E` | 仅换程序，PVF 不变 | `009A5E5B` |
| C7 去重影 `78D20C5A` | 仅换程序，PVF 不变 | `6DC9D242` |

两种模式使用相同的[客户端指令差分](chaser_eight.asm)。只在配套的隔离地下城测试。工具不会同步服务端。

- 已学习 320 的有效命中请求一次原生生成检查。已学 39 时记录目标，普通发射和超级炫纹共用这次命中机会。排除的动作号见汇编命中分支。不同来源的命中事件和多目标回调需实机验证。
- 123 沿用炫纹融合键位，需在命中有效期内按键。通过原施放检查后，少于两颗时按缺口请求补球，重数至少两颗才发射。每次取本人待发炫纹最多九颗，首颗走发射，其余走消耗。以 123 旧表第 0 列乘 `(18 + 颗数) / 20` 传给原攻击参数函数，首颗缩放候选为 1.5 倍。倍率仅供试验。10 炫纹强压在空球时请求补一颗，随后走原动作。若生成延迟，批准后可能只进冷却。
- [可选资源](../../Tool/Private110/chaser_eight.py)调整 123 的三处文本、320 的主动类型和 39 的地下城基础冷却。320 作为 39 的备用输入，共用 39 的校验和冷却。保留 39、40、123 和 320 的原技能序号、前置及学习数据，不增加存档字段。原 40 的定时逻辑保留。未实现太古之力无命中选强敌、全套图标及专属动画。
- 仍使用 C7 的变身程序与对应光效。独立规则库不随工具加载。详见[原生分组与回放依据](../../Docs/110CN/protocol-db/overrides/zz_20261218_battlemage_c8.json)。外部调用和对象由回放模拟，实际出球、命中、伤害、冷却、快捷栏与联机均需游戏内确认。

### C8 构建与回放

从仓库根运行。使用 x64 Python、NASM 2.16、Unicorn 2.1 和 .NET Framework 4。准备程序摘要以 `9AC4A648` 开头的 C7 参考副本 `$refExe`，两套原 PVF `$c6`、`$c7`，配套 `$sidecar` 和客户端外的空输出目录 `$out`。生成器用完整摘要限定构建来源。切换工具另按所选 B 组备份推算摘要。

```powershell
python Tool/Private110/build_chaser_eight.py $refExe "$out\ChaserWindows.cs"
python Tool/Private110/chaser_eight.py --source $c6 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\C8-42ED264E"
python Tool/Private110/chaser_eight.py --source $c7 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output "$out\C8-78D20C5A"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:ChaserEight "/out:$out\BM-C8.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\C8-42ED264E\chaser.delta,c6" "/resource:$out\C8-78D20C5A\chaser.delta,c7" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs Tool\Private110\PrecenciaSeven.cs Tool\Private110\ChaserEight.cs "$out\ChaserWindows.cs"
python Plugins/BattleMage110/test_chaser_eight.py $refExe
```

在参考副本上安装后，可用 `python Plugins/BattleMage110/test_chaser_eight.py "$client\DNF.exe.bm-before-C8" --installed "$client\DNF.exe"` 逐字节对照并回放。

## 从 C6 光效版升级到 C7

[C7 切换工具](../../Tool/Private110/PrecenciaSeven.cs)仅面向有完整备份的 C6 光效版独立测试副本。关闭游戏和登录器，选择测试目录中的 `DNF.exe`。保留 `DNF.exe.bm112-before-C1`、`.bm-before-C5`、`.bm-before-C6` 以及安装后生成的 `.bm-before-C7` 备份。工具从原版与配套的 C5 备份计算 C6、C7 全文件摘要。短编号只用于展示。

| 测试服资源 | 第一问 | 切换内容 |
| --- | --- | --- |
| C6 光效版 `42ED264E` | 否 | 仅更换程序，保留 C6 画面 |
| C7 光效候选 `78D20C5A` | 是 | 同时更换程序和 PVF |

再次选择已安装的 C7 将回到 C6 光效版。切换 C7 模式也先恢复。测试服须另行同步相同 PVF，工具不联网。中断时保留整个目录，先核对备份和当前文件再运行游戏。

- 使徒之舞在状态 103 收到 397 零事件时保留表中原阶段。使用已校验的读缓冲设置函数对 RCX 的保留行为，仅改 C6 的一个 49 字节区间。原有 61、174、181 的阶段保护和非零事件处理不变。保留原动作、判定和收招路径，不主动切模型。详见[阶段依据](../../Docs/110CN/protocol-db/overrides/zz_20261218_battlemage_c7.json)。
- [可选去重影候选](../../Tool/Private110/precencia_shadow.py)只改站立起手主动画 620620。以已有空图写法替换主轨的 26 次绘制并关闭该轨投影。主轨仍负责时序、声音、闪光和震屏。沿用 C6 的原色、发光与武器图层。需实机核对角色是否全程可见、黑影是否消失、武器是否对位。
- [离线回放](test_precencia_seven.py)在 C6 `E8D8EE12` 与 C7 `9AC4A648` 对照两个分派表的 13 个索引和重复事件。仅验证动作选择片段，不能推导命中数、伤害或队友画面。C7 不改攻击表、图包、技能树或炫纹规则库接入状态。

### C7 构建与回放

从仓库根目录执行。`$c6` 指向 C6 光效版 PVF，`$sidecar` 指向配套 sk.dat，`$out` 为客户端外的全新目录，`$client` 为已安装 C7 且保留 C6 程序备份的关闭副本。

```powershell
python Tool/Private110/precencia_shadow.py --source $c6 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output $out
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:PrecenciaSeven "/out:$out\BM-C7.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\body.delta,body" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs Tool\Private110\PrecenciaSeven.cs
python Plugins/BattleMage110/test_precencia_seven.py $client
```

## 从 C5 升级到 C6

[C6 切换工具](../../Tool/Private110/PrecenciaSix.cs)只对已安装 C5 的独立 B 组副本生效。保留原 B 程序备份、C5 图包和原有资源备份。选择 C5 测试服时只更新程序。选择已同步光效资源的测试服时，同时更新程序和 PVF。两种模式都保留 C5 的技能数值和图包。再次选择已安装的 C6 将恢复 C5，随后才可用旧工具回到 B 组。

| 测试服 | 客户端 | Script.pvf SHA-256 |
| --- | --- | --- |
| C5 | C5 或 C6 动作版 | `F30404FA38654F02641DC60A7EC83C015C1BE5499805C81AD00475410817D8CE` |
| C6 光效版 | C6 动作和光效 | `42ED264E1BB7CA30C56827AD24A0E976689CF877815A521AB18ABC882056AD24` |

切换时校验 C5 程序与其 B 版备份的完整摘要、配套文件和修改位置。C6 程序身份从配套的 C5 重新计算。C6 的回退文件后缀为 `.bm-before-C6`。程序或系统异常退出时先保留备份并核对文件，避免启动混合版本。

### 改动和验证边界

- 强袭流星打除 174 外也使用 35、99。后两种状态仅在来源技能为 68 时走变身事件。保留状态 35 的技能 14 等其他来源的原路径。成功施放前后独立取当前状态。
- 炫纹融合与强袭流星打期间，397 仍进行输入、形态及施放检查。将按键检查的可选输出置空，以免覆盖原技能用来判断长按的输入序列。普通施放仍使用原输出。整数序列由客户端现有的元素释放函数及原代理回收路径清理。
- 397 零值事件在状态 61、174、181 保留原动作阶段，避免双重锤击、强袭流星打和太古神光退回首段。非零事件仍走原有写入与解除判断。使徒之舞起手时已有形态选参，本轮保留其连段和收招时机，未强制在中途切换模型。见[按键与阶段依据](../../Docs/110CN/protocol-db/overrides/zz_20261217_battlemage_c6.json)。
- [可选光效](../../Tool/Private110/precencia_body.py)复用原 Body_00 与 Body_02 动画位置，在武器下方按身体的图像、位置和时序各绘制一次原色与低透明度线性减淡层。主动作、武器、音效、闪屏、攻击表和字符串池不变。效果强度为试验值。确认黑身、重影与遮挡需要在游戏中观察。
- [C6 离线回放](test_precencia_six.py)对照 C5 及 C6 的六处程序差分、三类按键输出、重复事件和下一阶段选择，再跑连刺与炫纹簇。仅实测本地 B 程序 `1027C97E` 对应的 C5 `E5759FD8` 和 C6 `E8D8EE12`。其他登记构建未回放。模拟输入、动作及回调不验证实机蓄力时长、位移、命中次数、伤害、画面或联网。

### 构建

从仓库根目录执行。`$c5` 为 C5 的 Script.pvf，`$sidecar` 是配套的 sk.dat，`$out` 为客户端外尚不存在的目录。将生成的 Script.pvf 仅用于光效版测试服。`$client` 指向关闭游戏后的 C6 副本。构建与回放都不连接服务器。

```powershell
python Tool/Private110/precencia_body.py --source $c5 --sidecar $sidecar --profile Server/Data/Client110Profile.json --output $out
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /target:winexe /main:PrecenciaSix "/out:$out\BM-C6.exe" /nologo /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\body.delta,body" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs Tool\Private110\PrecenciaSix.cs
python Plugins/BattleMage110/test_precencia_six.py $client
```

## 仅供 B 组测试副本的 C5

**停用 C1。** 普通变身给空序列追加参数时，C1 漏传了插入位置。C2 恢复了分配调用之后读取尾指针的步骤。见[原生参数与存储边界](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_input_vector.json)。

[切换工具](../../Tool/Private110/PrecenciaTrial.cs)和[资源切换](../../Tool/Private110/PrecenciaResources.cs)配套。测试服同步使用 C5 的 `Script.pvf`。原版 B 和 C1 至 C4 都使用 B 版 PVF，恢复后需要同步切回对应的测试服资源。服务端程序、游戏版本、玩家存档格式和登录器不变。

关闭游戏和登录器后选择独立测试副本的 `DNF.exe`。工具离线校验文件并在相同目录准备候选，依次替换资源与程序。替换失败时逆序恢复已替换的文件。若进程或系统异常退出，保留备份并核对三个文件的完整摘要，避免直接启动混合版本。原程序备份沿用 `DNF.exe.bm112-before-C1`，资源备份后缀为 `.bm-before-C5`。

| 选中的程序 | 操作 |
| --- | --- |
| B 组原程序 | 校验并备份原程序、B 版 PVF 和 Exticion 图包，安装 C5 |
| C1 至 C4 | 选“是”从原备份升级，选“否”只恢复原程序，选“取消”不改文件 |
| C5 | 确认后从三份匹配的备份还原 B 组 |

[资源构建](../../Tool/Private110/precencia_bundle.py)使用 B 组 PVF、客户端配置、已复核的本地动作导出和攻击列清单。客户端程序、资源和差分均保存在仓库外。使用 Windows .NET Framework 4.x 编译，`$dir` 指向存有两个配套差分的隔离目录，`$client` 指向已安装 C5 且有备份的副本。

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tool = Join-Path $dir 'BM-C5.exe'
& $csc /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$dir\pvf.delta,pvf" "/resource:$dir\npk.delta,npk" "/out:$tool" Tool\Private110\PrecenciaTrial.cs Tool\Private110\PrecenciaResources.cs
python Plugins/BattleMage110/test_pierce_loop.py $client
```

### 行为边界

- 保留 397 的输入、形态检查和施放调用。扩大 PVF 中的技能列表，客户端在原检查通过后按完整状态值分支。按技能号与状态号列出的配对为 112/57、321/140、117/105、123/60、125/61、127/62、304/103、68/174、396/181。详见[动作请求与登记](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_form_states.json)。普通施放仍向空序列追加 0 并请求动作 182。
- 沿用本服动作槽 331，普通变身接入新版站立起手和五个附属动画。主动作与两层武器共用 26 帧时序，三个效果各 23 帧。累计时间缩放到 540 毫秒。保留本服音效，去掉缺少对应处理的新事件。技能中变身不强制播放起手。未替换煌龙天临的单击判定。
- 合入已核对的 13 个技能 PvE 攻击列和自动炫纹的两个额外生成率下限。旧版触发条件、发射入口与独立 PvP 数值表不变。变身技能列表和动作属于共用资源，其他模式仍需实测。
- 仅在该分支中，使用技能对象本身作为内部标记，经原更新入口建立栈帧，转入原有事件末段。原更新携带独立参数序列，仍按原分支执行。保留原释放路径。选择这一分支后不会补发 182。若事件条件不成立，可能出现按键已接受但没有变身，需确认消耗与冷却。
- 112 起手时，人形和变身形态均清除本次循环的创建标志与动作索引。阶段 1 仍按当前形态判断能否继续。形态生效后，如果尚未创建循环效果，沿用 C3 的处理，通过 112 更新入口建立原有栈帧，再进入原版的形态选动作、绑定、计时及创建效果流程。内部调用传入两次角色指针，普通更新仍传入独立参数序列。绑定当次返回假，不发送额外的 112 事件，不重置已完成次数。后续轮询仍使用原角色时钟和计时器。已进入阶段 2 或 3 时不会重新进入这条循环路径。原生依据见[连刺动作与计时](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_pierce_timer.json)。
- 321 保留当前 190 或 191 动作，形态已生效时由下一次原生选动作决定是否使用 381 或 382。两个阶段都使用当前动画的结束标志。变身时没有主动重入 321、换算帧号或补发对象。对象分支与结束条件见[炫纹簇时序](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_cluster_timing.json)。
- C5 在施放检查通过后、代理分配前读取状态。普通输入的序列仍为空，用非易失寄存器中已知的零传入空尾位置。待追加的整数零取自新代理已初始化的第二个字段，扩容时先复制元素再更新序列。代理与分配的元素仍按原路径释放。
- [输入对照](test_precencia_input.py)核实八个修改范围、其余字节和完整文件摘要。回放输入直至返回，核对易失寄存器被覆盖后的插入位置、写入范围与释放。分配和零长度复制使用模拟返回。[通用冷却计时](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_cast_timer.json)的边界测试独立于动作计时。
- [连刺回放](test_pierce_loop.py)对照未初始化的形态计时、已有事件在形态生效后到达、形态在收招时才生效等顺序。使用模拟动画缓存和速率执行客户端的时长换算，检查绑定次数、到期边界、计数和收招选择。对象分配、动画调用、时钟输入和事件交付使用夹具，计数上限仅为用例参数。不能由此认定实机一定在按键当帧切换，也不能用循环计数代替命中数。
- [炫纹簇回放](test_cluster.py)由同一入口运行。在主体提交前、提交后和第二阶段分别验证形态事件、动画结束判断和内部事件 321 的标志写入。普通版和护石版使用独立的模拟参数。测试在对象提交调用处记录编号，未运行场景、对象管理器或命中结算。
- 实机验收时先站立单放，然后对每招分别做不变身、起手变身、攻击中变身三组对照。记录按键和实际切换时点、特效、伤害段数、收招、冷却和消耗。护石、主动引爆和组队同步另测。离线回放只覆盖九个入口的状态分流及 112、321 的部分后续逻辑。

## 可编译的动作判断

[motion_model.hpp](motion_model.hpp) 用 C++17 重写了 110CN 的部分判断。可以单独引用这个头文件。命名由本项目给出，结构只表达输入和输出，不表示客户端内存布局。没有原始 C++ 工程、客户端调用入口或热加载功能。

| 函数 | 已对照的范围 |
| --- | --- |
| `FormEffect::active`、`useFormMotion` | 关联是否有效、对象标志、技能查找与正数返回值 |
| `precenciaRequest`、`precenciaMotion` | 397 输入分支及动作选择，含解除参数缺失、零值及负值 |
| `pierceMotion`、`pierceFinishArgument` | 112 起手、循环索引及其下一值、蓄力、收招及两处参数选择 |
| `clusterMotion` | 321 两个阶段的动作及两个相邻标志的保留规则 |
| `twinkleSmashRequest`、`twinkleSmashMotion` | 117 自身施放检查与自身动作选择，未判断 117 期间 397 是否可用 |

[对照程序](test_motion_model.py) 使用下节的本地 x64 回放环境，要求 Zig 的 C++ 编译器。每份输入单独取原指令的结果，生成临时 C++ 编译期断言，编译失败时终止。示例从仓库根目录运行，`$client` 指向本地客户端目录。

```powershell
python Plugins/BattleMage110/test_motion_model.py --zig zig (Join-Path $client 'DNF.exe')
```

动作索引和下一循环值依赖当前形态、原技能阶段及上次索引。回放假设宿主已提供输入判定、技能查找、对象关联和阶段，部分中间处理只模拟返回值。缺参和未选动作是两种不同结果，负数是模型对分支的本地标注。完整资源消耗、状态切换、同步与伤害不在对照范围内。详见[类型关系与闪击碎霸分支](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_motion_model.json)。

## 太古化身与原技能动作

[太古化身回放](precencia_lab.py)使用 Unicorn 在独立内存中运行本地 110CN 客户端的部分 x64 指令。它只读取已核对过完整 SHA-256 的文件，不启动、修改或加载游戏。输出为 JSON。需要 Python 3、pefile 和 unicorn，已使用 pefile 2024.8.26、Unicorn 2.1.4 验证。

```powershell
python Plugins/BattleMage110/precencia_lab.py (Join-Path $client 'DNF.exe')
```

每个来源技能各回放五组条件。每组从独立的角色和技能对象开始。另查无输入、不可执行、资格未通过和事件前置条件不成立四条拒绝路径。

| 分支 | 观察点 |
| --- | --- |
| normal | 原动作参数和 397 更新分别写入同一对角色字段，397 另选 331 起手。 |
| event | 已有未激活的形态对象，只回放更新末段和事件消费片段，核对原参数与后续动作。 |
| factory | 初始无形态对象，模拟工厂返回，核对原指令写入的角色、182 和 397。 |
| decline | 效果关联前置检查拒绝，后续选人形动作。 |
| late_clear | 一度设置的标志被后续分支清除，后续仍选人形动作。 |

输入许可、对象分配、部分回调返回值及事件交付由测试提供。回放器按指定顺序连接片段，不运行完整动作分派、对象管理器和网络。只向模拟的消费者提供 397 的数据，不推定伴随编号 84 的副作用。测试分别调用后续动作选择，不能证明游戏下一帧会进入这些分支。尤其 321 的两次独立选择不能视为原来已生成的炫纹继续存在。

回放保留的两个参数不能代表全部角色状态。即使对象未能维持形态，事件处理仍可改写另一处角色字段。不能据此上线或推断可以直接调用事件代替正常施放。完整冷却、消耗、原动作剩余判定、模型和队友画面均待验证。参见[动作分支证据](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_motion_lab.json)。

### 起手清理、倍率与重复输入

[分支对照](test_transition_paths.py)复用上述环境。一次可以给出多份已登记的本地文件。

```powershell
python Plugins/BattleMage110/test_transition_paths.py (Join-Path $client 'DNF.exe')
```

| 回放范围 | 验证结果 |
| --- | --- |
| 321 与 397 的准备调用 | 两者都会将六处角色测试值写零。397 还会清掉 `+0x4270`。单独回放形态事件的选定片段，七个测试值均保留。 |
| 112 和 321 的两项倍率来源 | 来源为 2 时，模拟输入可使两项从 1000 重算到 1250。常规 397 更新选择起手 331，两项来源变成 0，初始化仍取 1000，后续重算片段跳过两项。 |
| 397 的事件参数 | 参数 0 进入形态处理。参数 2 在两次检查都通过时可请求角色动作 0。两种零值属于不同调用。 |
| 再按一次变身 | 固定其他资格检查通过，形态有效时拦住重复输入。手动清除模拟对象的有效标志后又得到动作请求 182。未模拟冷却。 |

清理试验先人工写入可辨认的值。角色组件、部分回调和倍率应用只观察调用边界。事件参数试验不执行嵌套效果，另一次形态试验只回放指定片段。以上结果不能确定哪个写入会中断技能，也不能保证下一帧继续命中。详见[原指令和调用链](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_motion_update.json)。

## 炫纹离线规则库

[规则库](chaser.c)只对传入的数据计算一次施放结果。[回放程序](test_chaser.py)在独立进程内加载本地构建的库，用内存中的人物和对象执行一段操作。它不读写游戏进程、账号、网络或存档。当前没有客户端调用方。将 DLL 放入游戏目录不能启用这些功能。[供球资源候选](../../Tool/Private110/README.md)单独生效。

## 构建与验证

从仓库根目录使用 C11 编译器和同架构的 Python 3 执行。以下示例使用 Zig 0.13 的 C 编译器和一个新的本地输出目录。

```powershell
$out = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
zig cc -std=c11 -DBM110_BUILD -Wall -Wextra -Werror -O2 -shared Plugins/BattleMage110/chaser.c -o "$out\Bm110Rules.dll" -s
python Plugins/BattleMage110/test_chaser.py "$out\Bm110Rules.dll" -v
```

## 规则与依据

[官方职业改版说明](https://www.dfoneople.com/news/updates/3990/Character-Changes/Character-Renewal/Battle-Mage)提供普通发射基础冷却、超级炫纹消耗范围和补球、强压无球补足、太古之力的目标选择等依据。旧版角色和对象依赖见[女法师登记与分派](../../Docs/110CN/protocol-db/overrides/zz_20261216_battlemage_dispatch.json)。本库没有把外服说明当成本服已验证的施放时序。

| 事件 | 处理 |
| --- | --- |
| 有效攻击命中 | 记录最后一个有效目标。有空位时生成一颗，上限九颗。已由原系统额外生成时不重复生成。消耗炫纹的技能、觉醒和炫纹自身命中不递归产球，并清空旧目标。 |
| 生成 | 接收 40 或 320 的单次生成事件，计时归宿主。 |
| 39 或 320 | 共享一次发射的 500 毫秒基础冷却。无球、目标失效或到期时拒绝。旧快捷栏和学习记录都不改。 |
| 123 | 用本人有效球，少于两颗即时补至两颗，至多九颗。`bonus_count` 返回超过两颗的数量。没有当前目标且有太古之力时可采用宿主提供的范围内最强目标。 |
| 10 | 消耗本人全部有效球，无球时补一颗。 |
| 目标丢失 | 仅清除匹配的目标，旧目标离场不影响新目标。 |

沿用旧表的 1500 毫秒目标窗、8000 毫秒融合和 17000 毫秒强压基础冷却，回放采用 30 秒存活期。先消耗最早过期的球，同期限按 ID 选择，发射后清空目标。这些均是兼容方案的选择。未实现装备修正、技能冷却缩减、真实倍率和增益、命中结算、特效与联机同步。九颗以上的个人对象快照会拒绝，额外上限装备不在适用范围。

## 调用边界

- [接口](chaser.h) 的事件号和标志只在本库使用。宿主先确认角色、模式、技能学习、技能可用性、目标存活与距离。`BM_CAST_ALLOWED` 仅代表本次请求已通过原有施放资格。`BM_CAN_TARGET` 仅代表存储的命中目标仍有效。普攻的技能号为 0。
- 单一宿主负责角色、时间和对象快照。对象列表只包含已识别的炫纹实例及其所属角色和过期时间。对象实例编号与资源编号分离。调用时保持数组不变，不向库传客户端内存结构。
- 对一次命中只提交一个事件。同一命中的额外供球已由旧 40 处理时传 `BM_ALREADY_GENERATED`。每次生成与输入走同一串行顺序。命中和丢失事件更新目标，生成事件保留目标，施放成功后消耗发射机会。
- 返回非零时没有动作。成功也只返回计划，宿主须在同一时刻及场景复核 owner、epoch、revision、目标和对象后一次应用。放弃计划不扣球。`supplemental` 只供本次消耗，不留库存。对端真实效果、技能伤害与施放后状态必须由配套客户端实现，不能把回放结果作为结算依据。

## 炫纹强压动画同步与柔化待修复

仅针对战法客户端基线 52041B26。使用 PowerShell 7.2+、本地 Pvf110.Cli 和自备的 110US 动画文本。输入目录需包含原客户端的 Script.pvf、sk.dat 和 DNF.exe。动画应从 character/mage/animation/precencia/chasersexplosion.ani 导出，保留原始编码和换行。在本目录运行下面的命令，参数依次为 CLI 路径、客户端副本目录、动画文本及新输出目录。

~~~powershell
./Sync-ChasersExplosion.ps1 ./Pvf110.Cli.dll ./baseline ./chasersexplosion.ani ./candidate
~~~

脚本校验输入和输出的完整 SHA256，仅生成独立候选包。预期输出 78735115，sk.dat 不变。只同步 Precencia 的 21 帧人物动画，保留第 006 帧等待值，未改 ALS、技能数值或取消表。命令失败时不要部署输出。回退使用原始基线。

联合基线已有强袭流星打和一骑当千碎霸的配套资源。验证时保留原文件名，分别检查蓄力突进与旋转跟手。

- sprite_character_mage_effect_bm68meteor.NPK（SHA256 前八位 839FFB1A）
- sprite_character_mage_effect_bm406r4.NPK（SHA256 前八位 7A3F21FA）

强压实际速度待在相同攻速下对照普通和变身形态，记录按键至命中、命中至可行动的时间。技能柔化待修复。请分别记录碎霸命中与落空后能否衔接下一技能，以及其他技能最后一击后能否接闪击碎霸。尚未确定取消窗口与被动技能列表的作用，暂不扩展白名单。

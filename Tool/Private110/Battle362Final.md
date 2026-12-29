# 战斗法师 34.3.6.2 独立测试版 FC955186

## 构建与复核

从 Tool/Private110 执行。只处理 Lab 中 0D0DF6E9 与 Stage 副本。工具使用归档读取器既有配置、BattleMage-Native362 下的动作与数值导出，以及 audit/inputs.json 指向的 34.3.6.2 只读样本。不要在同一目录覆盖旧版产物。

1. 确认 Python 可加载 pefile、Unicorn 和音频解码依赖，PATH 中有 NASM。执行 `python -B -X utf8 -u battle_362_final.py`。成功后检查 `Lab/BattleMage-Final362/pvf/records.json` 和 `proof.json`。构建器拒绝重用已有的 pvf 输出目录。
2. 执行 `python -B -X utf8 -u test_battle_362_final.py`。它按实际 changes.bin 重组测试程序，复验补丁前像和输出摘要，再运行 112 以外的联合代码回放。112 使用存档对象和装备规则，在第一步的 prove 中回放。
3. 用匹配当前 Serve100 的 .NET 引用编译 Battle362Reader.cs，依次传入本地校验副本 Script.pvf、Client110Profile.json 路径和 records.json。读取器要求本地校验目录有匹配的配套文件。配套文件只用于校验，禁止放到测试分发包。
4. 设置 $out 为 Lab/BattleMage-Final362 的绝对路径。以下操作只生成本地工具。

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /define:BM_FINAL362 /target:winexe /main:Battle362 "/out:$out\BM-362.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$out\pvf\effect362.delta,effect362" "/resource:$out\pvf\pvf.delta,pvf" "/resource:$out\pvf\changes.bin,edits" Battle362.cs Battle362Sound.cs PrecenciaTrial.cs PrecenciaResources.cs "$out\pvf\SyncData.cs"
& $csc /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /define:BM_FINAL362 /target:exe "/out:$out\Check362.exe" Battle362Test.cs "$out\pvf\SyncData.cs"
```

5. 执行 `& "$out\Check362.exe" $out $oldFixture $audioFixture`。后两个参数取已还原的 0D0DF6E9 测试目录和配套 Stage 音效测试目录。检查异常回滚和还原后的九个文件。夹具只通过反射调用安装方法，游戏进程与网络交互均不在自动验收范围。

## 本轮边界

- 太古星河·殒灭沿用旧端地图、角色与所属对象管理。复制目标的选择、相对旋转、下移、镜头和事件释放按 362 的动作时钟实现。两端同输入比对使用真实插值代码，外部渲染和音频设备由测试夹具替代。额外的对象可见性、屏幕裁切和混音要进图检查。
- 地下城战法共用技能差值只在战法读等级列时生效。保留旧端精通、普通发射、自动炫纹及旧页退点接口。全女法共用的基础防具精通 511 保留原引擎规则。不得把新版共用表覆盖给其他转职。
- 程序补丁须与 PVF 配对。Lab 基准程序安装结果为 24B89FED，Script.pvf 为 FC955186，音效为 C66E1274，图包为 09BE0EB4。均取 SHA-256 前八位。此版不包含角色存档或 SP 迁移。

## FC955186 煌龙再临回城修正

适用于已经用 BM-362 安装 FC955186 并保留 Stage 清单和 Final362 还原文件的独立测试副本。原始安装包及其程序摘要不变。补丁只替换独立副本中的 DNF.exe，标准样本从 `24B89FED` 变为 `D3AD9C5C`。如需整包还原，先用 BM-Stock112 撤销本次修正，再用 BM-362 还原。两者共用目录互斥锁。

### 实现范围

旧端批量重置会清空原生主计时器。角色与技能实例复用时，112 护石的回充记录可跨越这次清零继续参与结算。两层耗尽后，旧记录的剩余时间超过一个周期，原先的保护分支会保留新施放的全额冷却。仅用一层时，也可能把新局第一次施放当成上一局的第二次。

现在由独立测试程序既有的主计时器入口在写入新时长前检查原生时长。仅当对象匹配已记录的技能、编号为 112、职业表为 3 且上次时长为零时才丢弃旧记录。保留当前动作的扣层标记，继续执行原来的计时器写入和 397 回调。自然倒计时结束、首发可再放、次计时器更新均不构成清零。未调整伤害、消耗、护石参数或服务器数据。

### 复核

在与上方相同的构建环境执行。将 `$base` 设为 BattleMage-Final362 目录，将 `$out` 设为相邻的 BattleMage-Stock112 目录。沿用前述编译器和两份还原状态的测试夹具。只分发 BM-Stock112.exe 与说明。

```powershell
python -B -X utf8 -u battle_362_stock.py
python -B -X utf8 -u test_battle_362_stock.py
& $csc /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /define:BM_FINAL362 /target:winexe /main:Battle362Stock "/out:$out\BM-Stock112.exe" /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/resource:$base\pvf\changes.bin,edits" "/resource:$out\stock.bin,stock" Battle362Stock.cs Battle362.cs Battle362Sound.cs PrecenciaTrial.cs PrecenciaResources.cs "$base\pvf\SyncData.cs"
& $csc /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /define:BM_FINAL362 /target:exe "/out:$out\CheckStock.exe" Battle362Test.cs "$base\pvf\SyncData.cs"
& "$out\CheckStock.exe" $base $oldFixture $audioFixture "$out\BM-Stock112.exe"
```

回放执行原生普通技能槽重置循环、主计时器建立、使用限制、护石判断和扣层。角色、装备容器和时间由夹具提供，未调用实际切图流程。进图验收需区分普通地下城、修炼场和同一地下城换房。分别在上一局消耗零、一、两次后回城并立即重进，确认新局可放两次，第三次先被阻止。换房时如原生未重置冷却，应保留实际剩余次数和回充进度。
